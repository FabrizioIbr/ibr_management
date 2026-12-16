using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Identity;
using Ibr.Api.Controllers;
using Ibr.Application;
using Ibr.Application.Auth;
using Ibr.Application.External.Ceses;
using Ibr.Infrastructure;
using Ibr.Web.Auth;
using Ibr.Web.External;
using Ibr.Web.External.Ceses;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Ibr.Web.Components;
using Ibr.Web.Components.Ibri.Core;
using Ibr.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.EventLog;
using Radzen;

var builder = WebApplication.CreateBuilder(args);
var externalCeses = builder.Configuration.GetSection(ExternalCesesOptions.SectionName).Get<ExternalCesesOptions>() ?? new ExternalCesesOptions();

// ClosedXML/OpenXml 3.x crea un archivo temporal incluso cuando solo lee el Excel. En algunas
// máquinas la cuenta de la app no puede escribir en %TEMP% (Permission denied) y la validación
// de la Base Maestra falla. Se redirige el temporal del proceso a una carpeta propia y escribible.
// Si no se puede preparar, se deja el %TEMP% del sistema (comportamiento anterior).
var appTempPath = TryPrepareTempDirectory(builder.Environment.ContentRootPath)
    ?? TryPrepareTempDirectory(AppContext.BaseDirectory);
if (appTempPath is not null)
{
    Environment.SetEnvironmentVariable("TMP", appTempPath);
    Environment.SetEnvironmentVariable("TEMP", appTempPath);
    // En Linux/macOS .NET resuelve Path.GetTempPath con TMPDIR.
    Environment.SetEnvironmentVariable("TMPDIR", appTempPath);
}

// Dev Tunnels y App Service terminan TLS y envían X-Forwarded-Proto/Host/For. Sin esto, la app
// cree que el usuario entró por http://localhost:5231 y genera redirecciones a localhost.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
        | ForwardedHeaders.XForwardedProto
        | ForwardedHeaders.XForwardedHost;

    // La app solo es alcanzable a través del túnel/proxy: se confía en sus cabeceras.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// El host registra el proveedor EventLog de Windows, que exige privilegios para escribir en el
// origen ".NET Runtime". Sin ellos, el primer error registrado —no el error original— tumba el
// arranque con "Acceso denegado". La aplicación registra a consola; este proveedor se silencia.
if (OperatingSystem.IsWindows())
{
    builder.Logging.AddFilter<EventLogLoggerProvider>(null, LogLevel.None);
}

var keyVaultUri = builder.Configuration["KeyVault:Uri"];
if (!string.IsNullOrWhiteSpace(keyVaultUri))
{
    builder.Configuration.AddAzureKeyVault(new Uri(keyVaultUri), new DefaultAzureCredential());
}

builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddApplication();
builder.Services.AddIbri(builder.Environment.IsDevelopment());
var useAzureCliAccessToken = builder.Configuration.GetValue(
    "Database:UseAzureCliAccessToken",
    builder.Environment.IsDevelopment());
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment.ContentRootPath, useAzureCliAccessToken);
// Los IHostedService arrancan en secuencia (ServicesStartConcurrently no está activo):
// primero se calienta modelo/conexión, luego las consultas de portales, y al final el scheduler.
if (builder.Configuration.GetValue("BackgroundServices:StaleIntegrationRunsCleanup:Enabled", true))
{
    builder.Services.AddHostedService<StaleIntegrationRunsCleanup>();
}
builder.Services.AddHostedService<DatabaseWarmupService>();
builder.Services.AddSingleton<IntegrationSchedulerRuntime>();
if (builder.Configuration.GetValue("BackgroundServices:IntegrationScheduler:Enabled", true))
{
    builder.Services.AddHostedService<IntegrationSchedulerService>();
}
builder.Services.AddScoped<DialogService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<TooltipService>();
builder.Services.AddScoped<ContextMenuService>();
builder.Services.AddScoped<Ibr.Web.Components.Portals.ControlVacaciones.PlanningCenterPresenter>();

// Todo controlador exige sesión salvo que lleve [AllowAnonymous] (AuthController).
builder.Services
    .AddControllers(options =>
    {
        options.Filters.Add(new AuthorizeFilter());
        options.Filters.Add(new Ibr.Web.Auth.ImpersonationReadOnlyFilter());
    })
    .AddApplicationPart(typeof(Ibr.Api.Controllers.AuthController).Assembly);

var security = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>()
    ?? new SecurityOptions();

builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.SectionName));
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ConfiguredCookieEvents>();
builder.Services.AddScoped<IRemuneracionesHistoricalWriteGuard, RemuneracionesHistoricalWriteGuard>();

// Microsoft Entra ID es el único proveedor de identidad. Los valores no secretos viven en
// appsettings y el ClientSecret en User Secrets (o Key Vault en producción). Un mismo App
// registration multinquilino puede atender varios directorios: TenantId es el principal y
// AdditionalTenants los demás.
var entra = builder.Configuration.GetSection(EntraOptions.SectionName).Get<EntraOptions>()
    ?? new EntraOptions();

if (!entra.IsConfigured)
{
    throw new InvalidOperationException(
        "Falta la configuración de Microsoft Entra ID: define Auth:EntraId:TenantId (y, si hay " +
        "más de un directorio, Auth:EntraId:AdditionalTenants) y Auth:EntraId:ClientId. El secreto " +
        "va en Auth:EntraId:ClientSecret (User Secrets o Key Vault).");
}

builder.Services.Configure<EntraOptions>(builder.Configuration.GetSection(EntraOptions.SectionName));

builder.Services
    .AddAuthentication("DynamicAuth")
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";

        // Endurecimiento de la cookie (OWASP ASVS 3.4): __Host- obliga a Secure, Path=/ y sin Domain.
        // En Development el perfil "http" no sirve HTTPS, así que appsettings.Development.json usa
        // otro nombre de cookie y SecurePolicy se relaja a SameAsRequest.
        options.Cookie.Name = security.CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.Path = "/";
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;

        // Caducidad por inactividad; la absoluta la aplica ConfiguredCookieEvents.
        options.ExpireTimeSpan = TimeSpan.FromMinutes(Math.Max(1, security.IdleMinutes));
        options.SlidingExpiration = true;
        options.EventsType = typeof(ConfiguredCookieEvents);
    })
    .AddCookie(ExternalPortalAuth.Scheme, options =>
    {
        // Cookie compartida por los portales externos. La sesión se aísla por claims de portal,
        // acceso y recurso; el Path la limita a /externo.
        options.Cookie.Name = ExternalPortalAuth.CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.Path = ExternalPortalAuth.CookiePath;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(Math.Max(5, externalCeses.SessionMinutes));
        options.SlidingExpiration = false;
        options.LoginPath = "/externo/ceses/acceso";
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
    })
    .AddPolicyScheme("DynamicAuth", "Autenticación por entorno", options =>
    {
        options.ForwardDefaultSelector = context =>
            context.Request.Path.StartsWithSegments("/externo/ceses", StringComparison.OrdinalIgnoreCase)
                ? ExternalPortalAuth.Scheme
                : CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddOpenIdConnect(AuthSchemes.Entra, options =>
    {
        options.Authority = entra.Authority;
        options.ClientId = entra.ClientId;
        options.ClientSecret = entra.ClientSecret;
        options.CallbackPath = entra.CallbackPath;
        options.ResponseType = "code";
        options.UsePkce = true;

        // No se guardan tokens: la app solo necesita la identidad, no llamar a Graph.
        options.SaveTokens = false;
        options.GetClaimsFromUserInfoEndpoint = false;
        options.TokenValidationParameters.NameClaimType = "name";

        // Con más de un inquilino la autoridad es organizations y el documento publica la
        // plantilla {tenantid} como emisor; se exige que el emisor real sea el de un tenant permitido.
        options.TokenValidationParameters.IssuerValidator = EntraIssuerValidator.Create(entra);

        options.Scope.Clear();
        foreach (var scope in entra.Scopes.Split(
            ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            options.Scope.Add(scope);
        }

        options.Events = new OpenIdConnectEvents
        {
            OnRedirectToIdentityProvider = EntraOidcEvents.OnRedirectToIdentityProvider,
            OnTokenValidated = EntraOidcEvents.OnTokenValidated,
            OnRemoteFailure = EntraOidcEvents.OnRemoteFailure
        };
    });

builder.Services.AddHttpContextAccessor();
builder.Services.AddRateLimiter(options =>
{
    options.AddFixedWindowLimiter("ExternalCeses", limiter =>
    {
        limiter.PermitLimit = 30;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});
builder.Services.AddScoped<Ibr.Application.Auth.IImpersonationWriteGuard, Ibr.Web.Auth.ImpersonationWriteGuard>();
builder.Services.AddScoped<Ibr.Application.Integrations.IAutomationAdminService, AutomationAdminService>();
builder.Services.AddScoped<Ibr.Application.Integrations.IFlowAutomationAdminService, Ibr.Web.Services.FlowAutomationAdminService>();
builder.Services.AddScoped<IExternalCesesSessionService, ExternalCesesSessionService>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, Ibr.Web.Auth.PortalAccessHandler>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, Ibr.Web.Auth.EffectiveRoleHandler>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, Ibr.Web.Auth.ActorCanImpersonateHandler>();

builder.Services.AddAuthorization(options =>
{
    // Denegar por defecto: cualquier endpoint sin política explícita exige sesión. La prueba de
    // arquitectura exige además una política por portal en cada controlador/endpoint.
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    options.AddPolicy(PortalPolicies.Authenticated, policy =>
        policy.RequireAuthenticatedUser());

    options.AddPolicy(PortalPolicies.ControlVacaciones, policy =>
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.ControlVacaciones)));

    options.AddPolicy(PortalPolicies.GestionMaestros, policy =>
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.GestionMaestros)));

    options.AddPolicy(PortalPolicies.RemuneracionesRead, policy =>
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.Remuneraciones)));

    options.AddPolicy(PortalPolicies.RemuneracionesWrite, policy =>
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.Remuneraciones)));

    options.AddPolicy(PortalPolicies.RemuneracionesHistoricalWrite, policy =>
    {
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.Remuneraciones));
        policy.Requirements.Add(new Ibr.Web.Auth.EffectiveRoleRequirement(["System_Admin", "RRHH"]));
    });

    options.AddPolicy(PortalPolicies.IntegrationsAdmin, policy =>
    {
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.GestionMaestros));
        policy.Requirements.Add(new Ibr.Web.Auth.EffectiveRoleRequirement(["System_Admin"]));
    });

    options.AddPolicy(PortalPolicies.EffectiveStaff, policy =>
        policy.Requirements.Add(new Ibr.Web.Auth.EffectiveRoleRequirement(["System_Admin", "RRHH"])));

    options.AddPolicy(PortalPolicies.ActorCanImpersonate, policy =>
        policy.Requirements.Add(new Ibr.Web.Auth.ActorCanImpersonateRequirement()));

    options.AddPolicy(PortalPolicies.RemuneracionesAdmin, policy =>
    {
        policy.Requirements.Add(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.Remuneraciones));
        policy.Requirements.Add(new Ibr.Web.Auth.EffectiveRoleRequirement([PortalPolicies.HighestRole]));
    });
});

var app = builder.Build();

// Debe ser lo primero: corrige esquema y host antes de HSTS, redirección a HTTPS, cookies y OIDC.
app.UseForwardedHeaders();
// Mantiene coherente el origen localhost/túnel y reescribe redirecciones absolutas a localhost.
app.UseMiddleware<Ibr.Web.Auth.PublicOriginMiddleware>();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
app.UseHttpsRedirection();

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous();

app.MapControllers();
app.MapExternalCesesEndpoints();

// El hub de Blazor Server (/_blazor/*) DEBE ser anónimo a nivel de transporte: el cliente JS
// lo necesita antes de que exista sesión para negociar el circuito. La autenticación real se hace
// por cookie/OIDC en cada petición y la autorización de contenido se mantiene vía [Authorize] en
// páginas/componentes más el FallbackPolicy global. Permitir anónimo aquí NO relaja el
// deny-by-default de la aplicación.
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RestrictExternalCesesPagesToGet()
    .AllowBlazorHubAnonymous(app.Logger);

// Señal temprana en despliegue: si un refactor elimina la convención, el conteo cae a 0.
app.Lifetime.ApplicationStarted.Register(() =>
{
    var count = app.Services.GetRequiredService<EndpointDataSource>()
        .Endpoints
        .OfType<RouteEndpoint>()
        .Count(endpoint => endpoint.RoutePattern.RawText is { } raw && BlazorEndpointExtensions.IsBlazorHubPath(raw));
    app.Logger.LogInformation("Blazor hub: {Count} endpoints marcados como anónimos", count);
});

app.Run();

// Crea y comprueba {base}/App_Data/temp. Devuelve la ruta solo si puede escribir un archivo de
// prueba; si no, null para que el llamador use el temporal del sistema.
static string? TryPrepareTempDirectory(string basePath)
{
    try
    {
        var directory = Path.Combine(basePath, "App_Data", "temp");
        Directory.CreateDirectory(directory);

        var probe = Path.Combine(directory, $"write-test-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
        return directory;
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        return null;
    }
}

// Expone el host de la aplicación a las pruebas de integración (WebApplicationFactory<Program>).
public partial class Program { }

