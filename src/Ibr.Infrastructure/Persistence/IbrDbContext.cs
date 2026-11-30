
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
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<EmployeePeriod> EmployeePeriods => Set<EmployeePeriod>();
    public DbSet<ImpersonationLog> ImpersonationLogs => Set<ImpersonationLog>();
    public DbSet<IndicatorSnapshot> IndicatorSnapshots => Set<IndicatorSnapshot>();
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<IntegrationEndpoint> IntegrationEndpoints => Set<IntegrationEndpoint>();
    public DbSet<IntegrationRun> IntegrationRuns => Set<IntegrationRun>();
    public DbSet<VacationMasterSnapshot> VacationMasterSnapshots => Set<VacationMasterSnapshot>();
    public DbSet<VacationMasterState> VacationMasterStates => Set<VacationMasterState>();
    public DbSet<VacationPeriod> VacationPeriods => Set<VacationPeriod>();
    public DbSet<VacationReporteExcel> ReporteExcels => Set<VacationReporteExcel>();
    public DbSet<VacationStgLote> StgLotes => Set<VacationStgLote>();
    public DbSet<VacationStgReporteExcel> StgReporteExcels => Set<VacationStgReporteExcel>();
    public DbSet<VacationStgMapeoSolicitud> StgMapeoSolicitudes => Set<VacationStgMapeoSolicitud>();
    public DbSet<VacationApiBuk> PeriodosApiBuk => Set<VacationApiBuk>();
    public DbSet<VacationLedgerFinal> LedgerFinales => Set<VacationLedgerFinal>();
    public DbSet<VacationConciliacion> Conciliaciones => Set<VacationConciliacion>();
    public DbSet<VacationMovement> VacationMovements => Set<VacationMovement>();
    public DbSet<VacationMovementAudit> VacationMovementAudits => Set<VacationMovementAudit>();
    public DbSet<VacationRequestAssignment> VacationRequestAssignments => Set<VacationRequestAssignment>();
    public DbSet<VacationAssignmentDraft> VacationAssignmentDrafts => Set<VacationAssignmentDraft>();
    public DbSet<VacationClosure> VacationClosures => Set<VacationClosure>();
    public DbSet<VacationPlan> VacationPlans => Set<VacationPlan>();
    public DbSet<PlanificacionConciliacionLog> PlanificacionConciliacionLogs => Set<PlanificacionConciliacionLog>();
    public DbSet<VacationAlert> VacationAlerts => Set<VacationAlert>();
    public DbSet<VacationAlertDetail> VacationAlertDetails => Set<VacationAlertDetail>();
    public DbSet<VacationAlertNotification> VacationAlertNotifications => Set<VacationAlertNotification>();
    public DbSet<VacationDefinition> VacationDefinitions => Set<VacationDefinition>();
    public DbSet<VacationRequest> VacationRequests => Set<VacationRequest>();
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
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IbrDbContext).Assembly);
    }
}
