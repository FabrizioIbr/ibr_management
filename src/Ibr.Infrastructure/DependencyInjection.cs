using Ibr.Application.Auth;
using Ibr.Application.Buk;
using Ibr.Application.External;
using Ibr.Application.Integrations;
using Ibr.Infrastructure.Integrations;
using Ibr.Application.Maestros;
using Ibr.Application.Mail;
using Ibr.Application.MasterData;
using Ibr.Application.Portals;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Users;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Communication;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Mpav;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Portals;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Users;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Alerts;
using Ibr.Infrastructure.Vacations.Indicators;
using Ibr.Infrastructure.Vacations.Mpav;
using Ibr.Infrastructure.Maestros;
using Ibr.Infrastructure.Mail;
using Ibr.Infrastructure.MasterData;
using Ibr.Infrastructure.Zoho;
using Ibr.Infrastructure.Ceses;
using Ibr.Infrastructure.External.Ceses;
using Ibr.Application.External.Ceses;
using Ibr.Application.Ceses;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using System.Threading.RateLimiting;

namespace Ibr.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string? contentRootPath = null,
        bool useAzureCliAccessToken = false)
    {
        // La cadena de conexi?n real (servidor, base y credenciales) vive en User Secrets o Key Vault.
        // Aqu? solo se aplican encima los par?metros de resiliencia declarados en appsettings:
        // MARS, tope del pool y timeout de comando. Editar la cadena a mano en appsettings
        // expondr?a credenciales en el repositorio.
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Falta la cadena de conexi?n \"ConnectionStrings:Default\". " +
                "Config?rala con User Secrets o Key Vault (ver README).");
        }

        var database = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>()
            ?? new DatabaseOptions();
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));
        // PortalService y Maestros comparten la misma cach? en memoria del proceso.
        services.AddMemoryCache();
        // Cat?logo peque?o y estable: se cachea con invalidaci?n expl?cita tras el sync de Buk.
        services.AddSingleton<IVacationDefinitionCache, VacationDefinitionCache>();
        services.AddSingleton<FunctionalCacheRefreshSignal>();
        var sqlConnection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString)
        {
            MultipleActiveResultSets = database.MultipleActiveResultSets,
            MaxPoolSize = Math.Max(1, database.MaxPoolSize),
            MinPoolSize = Math.Max(0, database.MinPoolSize)
        };

        var useAzureCli = useAzureCliAccessToken
            && sqlConnection.Authentication == Microsoft.Data.SqlClient.SqlAuthenticationMethod.ActiveDirectoryDefault
            && sqlConnection.DataSource.Contains(".database.windows.net", StringComparison.OrdinalIgnoreCase);

        if (useAzureCli)
        {
            // AccessTokenCallback es incompatible con Authentication e Integrated Security.
            // Se conserva el resto de la cadena (servidor, base, cifrado, pool y timeouts).
            sqlConnection.Remove("Authentication");
            sqlConnection.Remove("User ID");
            sqlConnection.Remove("Password");
            sqlConnection.Remove("Integrated Security");
            services.AddSingleton<AzureCliSqlAccessTokenProvider>();
            services.AddSingleton<AzureCliSqlAccessTokenInterceptor>();
        }

        // La fobrica da DbContexts independientes (PortalService y los servicios de UI, que crean
        // un contexto por operaci??n para que dos esperas de Blazor Server nunca compartan instancia);
        // el DbContext scoped sigue disponible para los controladores HTTP (un contexto por request).
        // EnableRetryOnFailure cubre los fallos transitorios de SQL Server; las transacciones
        // expl??citas del dominio se ejecutan dentro de Database.CreateExecutionStrategy().
        services.AddDbContextFactory<IbrDbContext>((provider, options) =>
        {
            options.UseSqlServer(sqlConnection.ConnectionString, sql =>
            {
                sql.CommandTimeout(Math.Max(1, database.CommandTimeoutSeconds));
                sql.EnableRetryOnFailure(maxRetryCount: 3);
            });
            if (useAzureCli)
            {
                options.AddInterceptors(provider.GetRequiredService<AzureCliSqlAccessTokenInterceptor>());
            }
        });
        services.AddScoped(provider => provider.GetRequiredService<IDbContextFactory<IbrDbContext>>().CreateDbContext());

        // Reloj ?nico: "hoy" de negocio en Lima y marcas de auditor?a en UTC (ver PeruTime).
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IExpiredDaysPolicyService, ExpiredDaysPolicyService>();
        services.AddScoped<VacationLedgerReprojectionDryRunService>();

        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));

        // Argon2id para todo hash nuevo y migraci?n transparente de los PBKDF2 anteriores al iniciar sesi?n.
        services.AddSingleton<IPasswordHasher<User>, Argon2PasswordHasher>();
        services.AddSingleton<IPasswordPolicy, PasswordPolicy>();
        services.AddSingleton<ILoginAttemptGuard, LoginAttemptGuard>();
        services.AddScoped<IUserSessionValidator, UserSessionValidator>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IAppUserDirectory, AppUserDirectory>();
        services.AddScoped<ICurrentUserAccessor, CurrentUserAccessor>();
        services.AddScoped<IImpersonationService, ImpersonationService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IMaestrosService, MaestrosService>();
        services.AddScoped<IPortalService, PortalService>();
        services.AddScoped<IPortalAccessService, PortalAccessService>();

        // ---- Integraciones (gen?rico: la conexi?n de la BD manda, no hay token global) ----
        services.AddSingleton<ISensitiveHeaders, SensitiveHeadersProvider>();
        services.AddSingleton<IOAuthTokenCache, OAuthTokenCache>();

        var integrationClient = services.AddHttpClient(IntegrationClientFactory.ClientName, client =>
        {
            // Tope absoluto del cliente: el intento individual y el total los acota el pipeline.
            client.Timeout = TimeSpan.FromMinutes(5);
        });

        // Resiliencia est?ndar (Polly): retry exponencial para 429/5xx/timeouts, circuit breaker
        // y timeout por intento. Se registra ANTES que el limitador: queda m?s afuera en la cadena
        // de handlers y cada reintento vuelve a pasar por el token bucket.
        integrationClient.AddStandardResilienceHandler(options =>
        {
            // Buk puede tardar m?s de un minuto en listings voluminosos: el timeout por intento es
            // generoso pero muy por debajo de los 5 min del cliente, para no bloquear workers enteros.
            options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(90);
            options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(4);
            options.Retry.MaxRetryAttempts = 4;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;
            options.Retry.Delay = TimeSpan.FromMilliseconds(500);
            // Validaci?n de la pipeline: el muestreo del breaker debe ser = 2? el timeout de intento.
            options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(3);
        });

        // ?nica fuente de pausa entre llamadas: un token bucket por proceso, sin Sleep fijo.
        integrationClient.AddHttpMessageHandler(provider => new RateLimitedHandler(provider.GetRequiredService<RateLimiter>()));

        // El l?mite lo marca Buk (o el proveedor de la conexi?n); los n?meros se ajustan en BukOptions.
        services.AddSingleton<RateLimiter>(provider =>
        {
            var perSecond = Math.Max(1, provider.GetRequiredService<IOptions<BukOptions>>().Value.RequestsPerSecond);
            return new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = perSecond,
                TokensPerPeriod = perSecond,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                QueueLimit = 1000,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true,
            });
        });

        // Sin esto, el pipeline de IHttpClientFactory escribe TODOS los headers en nivel Trace sin
        // redactar: el auth_token de Buk y el Authorization: Bearer acabar?an en el log.
        services.AddOptions<HttpClientFactoryOptions>(IntegrationClientFactory.ClientName)
            .Configure<ISensitiveHeaders>((options, headers) => options.ShouldRedactHeaderValue = headers.IsSensitive);

        // ---- Correo (Microsoft Graph, client credentials) ----
        services.AddMailInfrastructure(configuration);

        // ---- Zoho CRM (OAuth refresh token, solo lectura por ahora) ----
        services.AddZohoInfrastructure(configuration);

        // ---- Ceses y liquidaciones (backend Fase 3) ----
        services.AddScoped<IZohoKardexReader, ZohoKardexReader>();
        services.AddScoped<IZohoKardexSyncService, ZohoKardexSyncService>();
        services.AddScoped<IZohoTrasladoSyncService, ZohoTrasladoSyncService>();
        services.AddScoped<IActivoVerificacionService, ActivoVerificacionService>();
        services.AddScoped<ILiberacionService, LiberacionService>();
        services.AddScoped<ICesadoService, CesadoService>();
        services.AddScoped<ICesesDiagnosticoService, CesesDiagnosticoService>();
        services.AddScoped<IBukEmployeeIndividualService, BukEmployeeIndividualService>();
        services.Configure<CesesAutoSyncOptions>(configuration.GetSection(CesesAutoSyncOptions.SectionName));
        services.Configure<CesesNotificacionesOptions>(configuration.GetSection(CesesNotificacionesOptions.SectionName));
        services.AddScoped<ICesesAutoSyncService, CesesAutoSyncService>();
        services.AddScoped<ICesesConfiguracionService, CesesConfiguracionService>();
        services.Configure<ExternalCesesOptions>(configuration.GetSection(ExternalCesesOptions.SectionName));
        services.Configure<PublicPortalOptions>(options =>
            options.BaseUrl = configuration["PublicBaseUrl"] ?? string.Empty);
        services.AddScoped<IExternalCesesAccessService, ExternalCesesAccessService>();

        services.AddScoped<IConnectionSecretResolver, ConnectionSecretResolver>();
        services.AddScoped<IIntegrationConnectionHooks, IntegrationConnectionHooks>();
        services.AddScoped<IIntegrationClientFactory, IntegrationClientFactory>();
        services.AddScoped<IIntegrationConnectionTester, IntegrationConnectionTester>();
        services.AddScoped<IIntegrationRunner, IntegrationRunner>();
        services.AddScoped<IIntegrationFlowRunner, IntegrationFlowRunner>();
        services.AddScoped<IIntegrationAuthenticator, ApiKeyHeaderAuthenticator>();
        services.AddScoped<IIntegrationAuthenticator, OAuth2RefreshTokenAuthenticator>();
        services.AddScoped<IIntegrationAuthenticator, NoAuthenticator>();

        // ---- Proveedores: cada job se registra por Provider + Code ----
        services.Configure<BukOptions>(configuration.GetSection(BukOptions.SectionName));
        services.AddScoped<IBukApiClient, BukApiClient>();
        services.AddScoped<IVacationBukFeedCoordinator, VacationBukFeedCoordinator>();
        services.AddScoped<VacationConsolidationStateService>();
        services.Configure<VacationConsolidationOptions>(configuration.GetSection(VacationConsolidationOptions.SectionName));
        services.AddScoped<IVacationConsolidationOrchestrator, VacationConsolidationOrchestrator>();
        services.AddScoped<IBukSyncService, BukSyncService>();
        services.AddScoped<ICompanySyncService, CompanySyncService>();
    services.AddScoped<IIntegrationJob, BukEmployeesJob>();
    services.AddScoped<IIntegrationJob, BukEmployeesHistoryJob>();
    services.AddScoped<IIntegrationJob, BukVacationsJob>();
        services.AddScoped<IIntegrationJob, BukCompaniesJob>();
        services.AddScoped<IIntegrationJob, BukVacationDefinitionsJob>();
        services.AddScoped<IIntegrationJob, BukVacationEmployeeJob>();
        services.AddScoped<IIntegrationJob, BukVacationLedgerJob>();
        services.AddScoped<IIntegrationJob, BukVacationConsolidationJob>();
        services.AddScoped<VacationSyncService>();
        services.AddScoped<IVacationSyncService>(provider => provider.GetRequiredService<VacationSyncService>());
        services.AddScoped<IVacationAdminService, VacationAdminService>();
        services.AddScoped<IVacationHistoricalConciliationService>(provider =>
            new VacationHistoricalConciliationService(
                provider.GetRequiredService<IDbContextFactory<IbrDbContext>>(),
                provider.GetRequiredService<TimeProvider>(),
                contentRootPath,
                provider.GetService<IImpersonationWriteGuard>()));
        services.AddScoped<IRemuneracionesService, RemuneracionesService>();
        services.AddScoped<IRemuneracionesWorkbenchService, RemuneracionesWorkbenchService>();
        services.Configure<VacationDiagnosticsOptions>(configuration.GetSection(VacationDiagnosticsOptions.SectionName));
        services.AddScoped<IVacationManagementService, VacationManagementService>();
        services.AddScoped<IVacationMovementService, VacationMovementService>();
        services.AddScoped<VacationMovementService>();
        services.AddScoped<VacationPeriodRecoveryService>();
        services.AddScoped<VacationLedgerRegularizationSimulationService>();
        services.AddScoped<VacationLedgerRegularizationApplyService>();
        services.AddScoped(provider => new VacationLedgerRegularizationService(
            provider.GetRequiredService<IDbContextFactory<IbrDbContext>>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<IImpersonationWriteGuard>()));
        services.AddScoped<VacationFractionationPolicyService>();
        services.AddScoped<VacationFractionationAttributionReader>();
        services.AddScoped<VacationFractionationAttributionService>();
        services.AddScoped<VacationFractionationService>();
        services.AddScoped<VacationPlanningAvailabilityService>();
        services.AddScoped<IVacationFifoProposalService, VacationFifoProposalService>();
        services.Configure<VacationBukLedgerOptions>(configuration.GetSection("Vacations:BukLedger"));
        services.AddScoped<IVacationBukLedgerPostingService, BukVacationLedgerPostingService>();
        services.AddScoped<IVacationOpeningSimulationService, VacationOpeningSimulationService>();
        services.AddScoped<IVacationOpeningScenarioBImporter, VacationOpeningScenarioBImporter>();
        services.AddScoped<IVacationOpeningStagingWriter, VacationOpeningStagingWriter>();
        services.AddScoped<IVacationOpeningPromotionService, VacationOpeningPromotionService>();
        services.AddScoped<IVacationMatrixService, VacationMatrixService>();
        services.AddScoped<IVacationDraftService, VacationDraftService>();
        services.AddScoped<IVacationPreviewService, VacationPreviewService>();
        services.AddScoped<IVacationActionService, VacationActionService>();
        services.AddScoped<IVacationQueueService, VacationQueueService>();
        services.AddScoped<IVacationHistoryService, VacationHistoryService>();
        services.AddScoped<IVacationLedgerReferenceService, VacationLedgerReferenceService>();
        services.AddScoped<IVacationPlanningGate, VacationPlanningGate>();
        services.AddScoped<IVacationC4RecoveryService, VacationC4RecoveryService>();
        services.AddScoped<IVacationLedgerConsolidator, VacationLedgerConsolidatorService>();
        // Capa 1 (reset 4 capas): guarda el Excel crudo en Vacaciones_ReporteExcel, sin transformar.
        services.AddScoped<IReporteExcelImportService>(provider => new ReporteExcelImportService(
            provider.GetRequiredService<IDbContextFactory<IbrDbContext>>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IConfiguration>(),
            provider.GetService<IImpersonationWriteGuard>(),
            contentRootPath));
        // Snapshot mensual del embudo: lo dispara el cron (barrido diario) y el endpoint interno.
        services.Configure<IndicatorCaptureOptions>(configuration.GetSection("Indicators:Capture"));
        services.AddScoped<IIndicatorSnapshotService, IndicatorSnapshotService>();
        services.AddScoped<IIndicatorGoalsService, IndicatorGoalsService>();
        services.AddScoped<IIntegrationJob, IndicatorsSnapshotJob>();
        services.AddScoped<IIntegrationJob, IndicatorsOpeningJob>();
        services.Configure<VacationAlertsOptions>(configuration.GetSection(VacationAlertsOptions.SectionName));
        services.AddScoped<VacationAlertReportBuilder>();
        services.AddScoped<IVacationAlertGenerationService, VacationAlertGenerationService>();
        services.AddScoped<IVacationAlertSimulationService, VacationAlertSimulationService>();
        services.AddScoped<IVacationAlertOrchestratorService, VacationAlertOrchestratorService>();
        services.AddScoped<IVacationAlertQueryService, VacationAlertQueryService>();
        services.AddScoped<IVacationAlertNotificationDispatcher, VacationAlertNotificationDispatcher>();
        services.AddScoped<IIntegrationJob, VacationAlertsGenerateJob>();
        services.AddScoped<IIntegrationJob, VacationAlertsSendJob>();
        services.AddScoped<IIntegrationJob, CesesAutoSyncJob>();
        services.AddScoped<IIntegrationJob, CacheRefreshJob>();
        services.AddSingleton<IVacationSettingsService>(new VacationSettingsService(contentRootPath));

        // Flag global de regularizaci?n: por defecto activo. Se apaga con "Vacations:EnableRegularizacion" = 0/false
        // cuando Buk no permita regularizar y esos d?as deban pagarse.
        // Temp conserva evidencia de apertura y no se registra como fuente operativa.
        services.Configure<VacationOpeningPlanningOptions>(configuration.GetSection("Vacations:OpeningPlanning"));
        services.AddScoped<IPlanningLedgerReader, OfficialV2PlanningLedgerReader>();

        services.AddScoped<IVacationTeamService>(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            var raw = configuration["Vacations:EnableRegularizacion"];
            var regularizacionActiva = !(string.Equals(raw, "0", StringComparison.Ordinal)
                                        || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase));

            return new VacationTeamService(
                provider.GetRequiredService<IDbContextFactory<IbrDbContext>>(),
                provider.GetRequiredService<IVacationSettingsService>(),
                provider.GetRequiredService<IVacationAdminService>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<VacationTeamService>>(),
                regularizacionActiva,
                provider.GetService<IImpersonationWriteGuard>(),
                provider.GetService<IOptions<PlanificacionControlOptions>>(),
                provider.GetService<IExpiredDaysPolicyService>(),
                provider.GetRequiredService<IPlanningLedgerReader>(),
                provider.GetRequiredService<IOptions<VacationOpeningPlanningOptions>>().Value.Enabled,
                provider.GetRequiredService<IVacationPlanningGate>(),
                provider.GetRequiredService<VacationFractionationService>(),
                provider.GetRequiredService<VacationFractionationAttributionService>(),
                provider.GetService<IVacationDefinitionCache>());
        });

        // Motor MPAV: planificaci?n adaptativa con bloques, secuencia y auditor?a.
        // H5: adaptador C4 -> motor y fachada con disponibilidad/postergaci?n.
        // Env?o de planificaci?n y conciliaci?n manual. Reutilizan Graph, ClosedXML y el
        // reconciliador existente; no crean clientes ni motores paralelos.
        services.Configure<PlanificacionEnvioOptions>(configuration.GetSection(PlanificacionEnvioOptions.SectionName));
        services.Configure<PlanificacionControlOptions>(configuration.GetSection(PlanificacionControlOptions.SectionName));
        services.AddScoped<IPlanificacionEnvioService>(provider => new PlanificacionEnvioService(
            provider.GetRequiredService<IDbContextFactory<IbrDbContext>>(),
            provider.GetRequiredService<IVacationTeamService>(),
            provider.GetService<IImpersonationWriteGuard>(),
            provider.GetRequiredService<IMailService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IOptions<PlanificacionEnvioOptions>>(),
            contentRootPath,
            provider.GetService<IOptions<PlanificacionControlOptions>>(),
            provider.GetService<IOptions<VacationOpeningPlanningOptions>>(),
            provider.GetRequiredService<IPlanningLedgerReader>(),
            provider.GetRequiredService<IVacationPlanningGate>()));
        services.AddScoped<IVacationConciliationService, VacationConciliationService>();

        services.AddScoped<IVacationPlanningDataSource, VacationPlanningDataSource>();
        services.AddScoped<IVacationPlanningFacade, MpavVacationPlanningFacade>();

        services.AddScoped<IMpavService>(provider =>
            new MpavService(
                provider.GetRequiredService<IDbContextFactory<IbrDbContext>>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<IImpersonationWriteGuard>()));
        services.AddScoped<IMpavAdvisorService, MpavAdvisorService>();
        services.AddScoped<Ibr.Application.Ibri.Contracts.IIbriVacationStatusService,
            Ibr.Infrastructure.Vacations.Ibri.IbriVacationStatusService>();
        return services;
    }
}

