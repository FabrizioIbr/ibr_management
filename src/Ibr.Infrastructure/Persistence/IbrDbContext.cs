
using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Persistence;

public class IbrDbContext(DbContextOptions<IbrDbContext> options) : DbContext(options)
{
    public DbSet<Area> Areas => Set<Area>();
    public DbSet<AcuerdoCompra> AcuerdosCompra => Set<AcuerdoCompra>();
    public DbSet<AuditDiscrepancy> AuditDiscrepancies => Set<AuditDiscrepancy>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<Cargo> Cargos => Set<Cargo>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<ConvenioAcumulacion> ConveniosAcumulacion => Set<ConvenioAcumulacion>();
    public DbSet<HistoricalIncorporationAudit> HistoricalIncorporationAudits => Set<HistoricalIncorporationAudit>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<EmployeePeriod> EmployeePeriods => Set<EmployeePeriod>();
    public DbSet<ImpersonationLog> ImpersonationLogs => Set<ImpersonationLog>();
    public DbSet<IndicatorSnapshot> IndicatorSnapshots => Set<IndicatorSnapshot>();
    public DbSet<IndicatorCaptureManifest> IndicatorCaptureManifests => Set<IndicatorCaptureManifest>();
    public DbSet<IndicatorCaptureException> IndicatorCaptureExceptions => Set<IndicatorCaptureException>();
    public DbSet<IndicatorSnapshotNeedDetail> IndicatorSnapshotNeedDetails => Set<IndicatorSnapshotNeedDetail>();
    public DbSet<IndicatorGoalPolicy> IndicatorGoalPolicies => Set<IndicatorGoalPolicy>();
    public DbSet<IndicatorPolicyMonth> IndicatorPolicies => Set<IndicatorPolicyMonth>();
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<IntegrationEndpoint> IntegrationEndpoints => Set<IntegrationEndpoint>();
    public DbSet<IntegrationRun> IntegrationRuns => Set<IntegrationRun>();
    public DbSet<IntegrationSchedulerHeartbeat> IntegrationSchedulerHeartbeats =>
        Set<IntegrationSchedulerHeartbeat>();
    public DbSet<IntegrationFlow> IntegrationFlows => Set<IntegrationFlow>();
    public DbSet<IntegrationFlowStep> IntegrationFlowSteps => Set<IntegrationFlowStep>();
    public DbSet<IntegrationFlowRun> IntegrationFlowRuns => Set<IntegrationFlowRun>();
    public DbSet<IntegrationFlowRunStep> IntegrationFlowRunSteps => Set<IntegrationFlowRunStep>();
    public DbSet<VacationMasterSnapshot> VacationMasterSnapshots => Set<VacationMasterSnapshot>();
    public DbSet<VacationMasterState> VacationMasterStates => Set<VacationMasterState>();
    public DbSet<VacationPeriod> VacationPeriods => Set<VacationPeriod>();
    public DbSet<VacationReporteExcel> ReporteExcels => Set<VacationReporteExcel>();
    public DbSet<VacationApiBuk> PeriodosApiBuk => Set<VacationApiBuk>();
    public DbSet<VacationLedgerFinal> LedgerFinales => Set<VacationLedgerFinal>();
    public DbSet<VacationConciliacion> Conciliaciones => Set<VacationConciliacion>();
    public DbSet<VacationMovement> VacationMovements => Set<VacationMovement>();
    public DbSet<VacationMovementAudit> VacationMovementAudits => Set<VacationMovementAudit>();
    public DbSet<VacationRequestAssignment> VacationRequestAssignments => Set<VacationRequestAssignment>();
    public DbSet<VacationAssignmentDraft> VacationAssignmentDrafts => Set<VacationAssignmentDraft>();
    public DbSet<VacationClosure> VacationClosures => Set<VacationClosure>();
    public DbSet<VacationConsolidationTracking> VacationConsolidationTrackings => Set<VacationConsolidationTracking>();
    public DbSet<VacationConsolidationEvidence> VacationConsolidationEvidences => Set<VacationConsolidationEvidence>();
    public DbSet<VacationPlan> VacationPlans => Set<VacationPlan>();
    public DbSet<PlanificacionConciliacionLog> PlanificacionConciliacionLogs => Set<PlanificacionConciliacionLog>();
    public DbSet<PlanificacionEnvio> PlanificacionEnvios => Set<PlanificacionEnvio>();
    public DbSet<PlanificacionEnvioDetalle> PlanificacionEnvioDetalles => Set<PlanificacionEnvioDetalle>();
    public DbSet<VacationAlert> VacationAlerts => Set<VacationAlert>();
    public DbSet<VacationAlertDetail> VacationAlertDetails => Set<VacationAlertDetail>();
    public DbSet<VacationAlertNotification> VacationAlertNotifications => Set<VacationAlertNotification>();
    public DbSet<VacationDefinition> VacationDefinitions => Set<VacationDefinition>();
    public DbSet<VacationRequest> VacationRequests => Set<VacationRequest>();
    public DbSet<VacationFractionationPolicyRecord> VacationFractionationPolicies => Set<VacationFractionationPolicyRecord>();
    public DbSet<VacationFractionationAttributionRecord> VacationFractionationAttributions => Set<VacationFractionationAttributionRecord>();
    public DbSet<MpavPeriod> MpavPeriods => Set<MpavPeriod>();
    public DbSet<MpavBlock> MpavBlocks => Set<MpavBlock>();
    public DbSet<MpavConfig> MpavConfigs => Set<MpavConfig>();
    public DbSet<MpavAudit> MpavAudits => Set<MpavAudit>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<Portal> Portals => Set<Portal>();
    public DbSet<PortalSection> PortalSections => Set<PortalSection>();
    public DbSet<Position> Positions => Set<Position>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<SyncBukLog> SyncBukLogs => Set<SyncBukLog>();
    public DbSet<ZohoSyncEstado> ZohoSyncEstados => Set<ZohoSyncEstado>();
    public DbSet<ZohoSyncLog> ZohoSyncLogs => Set<ZohoSyncLog>();
    public DbSet<CesadoProceso> CesadoProcesos => Set<CesadoProceso>();
    public DbSet<CesadoProcesoActivo> CesadoProcesoActivos => Set<CesadoProcesoActivo>();
    public DbSet<CesadoProcesoHistorial> CesadoProcesoHistoriales => Set<CesadoProcesoHistorial>();
    public DbSet<TrasladoActivos> TrasladosActivos => Set<TrasladoActivos>();
    public DbSet<TrasladoActivosHistorial> TrasladoActivosHistoriales => Set<TrasladoActivosHistorial>();
    public DbSet<ZohoKardex> ZohoKardexes => Set<ZohoKardex>();
    public DbSet<ZohoKardexDetalle> ZohoKardexDetalles => Set<ZohoKardexDetalle>();
    public DbSet<ZohoKardexHistorial> ZohoKardexHistoriales => Set<ZohoKardexHistorial>();
    public DbSet<PortalExternoAcceso> PortalExternoAccesos => Set<PortalExternoAcceso>();
    public DbSet<PortalExternoConsultaLog> PortalExternoConsultaLogs => Set<PortalExternoConsultaLog>();
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IbrDbContext).Assembly);

        // Los CHECK de fraccionamiento usan funciones de SQL Server (len/trim/isjson). En SQLite
        // no se replican; la validación funcional y las pruebas de dominio cubren esos casos.
        if (Database.IsSqlServer())
        {
            modelBuilder.Entity<VacationConsolidationTracking>()
                .Property(tracking => tracking.RowVersion)
                .IsRowVersion();
            modelBuilder.Entity<VacationFractionationPolicyRecord>()
                .Property(policy => policy.RowVersion)
                .IsRowVersion();
            modelBuilder.Entity<VacationFractionationAttributionRecord>()
                .Property(attribution => attribution.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<VacationFractionationPolicyRecord>().ToTable(
                "Vacaciones_Fraccionamiento_Politica", table =>
                {
                    table.IsTemporal(temporal =>
                    {
                        temporal.HasPeriodStart("SysStartTime");
                        temporal.HasPeriodEnd("SysEndTime");
                        temporal.UseHistoryTable("Vacaciones_Fraccionamiento_Politica_Historial");
                    });
                    table.HasCheckConstraint("CK_VacFraccPolitica_Derecho",
                        "([Politica]='CustomEntitlement' AND [DerechoEspecial] IS NOT NULL AND [DerechoEspecial]>(0) OR [Politica]<>'CustomEntitlement' AND [DerechoEspecial] IS NULL)");
                    table.HasCheckConstraint("CK_VacFraccPolitica_Identidad",
                        "(len(Trim([VinculoLaboralId]))>(0) AND len(Trim([EarningPeriodId]))>(0) AND len(Trim([PoliticaVersion]))>(0) AND len(Trim([Motivo]))>(0))");
                    table.HasCheckConstraint("CK_VacFraccPolitica_Origen",
                        "([Origen]='Excepcion' OR [Origen]='Transicion' OR [Origen]='Confirmada' OR [Origen]='Inferida')");
                    table.HasCheckConstraint("CK_VacFraccPolitica_Politica",
                        "([Politica]='CustomEntitlement' OR [Politica]='LegacyFlexible' OR [Politica]='FixedFlexible7815')");
                });

            modelBuilder.Entity<VacationFractionationAttributionRecord>().ToTable(
                "Vacaciones_Fraccionamiento_Atribucion", table =>
                {
                    table.IsTemporal(temporal =>
                    {
                        temporal.HasPeriodStart("SysStartTime");
                        temporal.HasPeriodEnd("SysEndTime");
                        temporal.UseHistoryTable("Vacaciones_Fraccionamiento_Atribucion_Historial");
                    });
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Atribucion",
                        "([Atribucion]='NoResuelta' OR [Atribucion]='Confirmada' OR [Atribucion]='Inferida')");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Bloque",
                        "([Bloque]='NoResuelta' OR [Bloque]='Flexible' OR [Bloque]='Fijo8' OR [Bloque]='Fijo7')");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Compra",
                        "([OrigenTipo]<>'Compra' OR ([Bloque]='NoResuelta' OR [Bloque]='Flexible'))");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Confirmada",
                        "([Atribucion]<>'Confirmada' OR ([CreadoPorEmployeeID] IS NOT NULL OR nullif(Trim([CreadoPorEmail]),'') IS NOT NULL OR [ModificadoPorEmployeeID] IS NOT NULL OR nullif(Trim([ModificadoPorEmail]),'') IS NOT NULL))");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Dias",
                        "([Dias]>(0) AND ([Bloque]='Fijo7' AND [Dias]=(7) OR [Bloque]='Fijo8' AND [Dias]=(8) OR ([Bloque]='NoResuelta' OR [Bloque]='Flexible')))");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Json",
                        "([EvidenciaJson] IS NULL OR isjson([EvidenciaJson])=(1))");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_OrigenTipo",
                        "(([OrigenTipo]='Compra' OR [OrigenTipo]='Planificacion' OR [OrigenTipo]='Solicitud') AND [OrigenID]>(0))");
                    table.HasCheckConstraint("CK_VacFraccAtribucion_Resolucion",
                        "([Bloque]='NoResuelta' AND [Atribucion]='NoResuelta' OR [Bloque]<>'NoResuelta' AND ([Atribucion]='Confirmada' OR [Atribucion]='Inferida'))");
                });
        }
    }
}
