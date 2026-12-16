using System.Data;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Ibr.Application.Auth;
using Ibr.Application.Ceses;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>
/// Consolida diagnóstico, expediente y regularización de compensaciones con los lectores oficiales.
/// No crea otro ledger ni consulta Vacaciones_Periodos, tabla ausente en producción.
/// </summary>
public sealed class VacationManagementService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IImpersonationWriteGuard writeGuard,
    IRemuneracionesHistoricalWriteGuard historicalWriteGuard,
    FunctionalCacheRefreshSignal? cacheRefreshSignal = null,
    IIndicatorSnapshotService? indicatorSnapshots = null,
    IMemoryCache? dashboardCache = null,
    ILogger<VacationManagementService>? logger = null,
    IOptions<VacationDiagnosticsOptions>? diagnostics = null) : IVacationManagementService
{
    private const int CompanyId = 2;
    private const decimal Tolerance = 0.005m;
    private const string AuditAction = "AtribuirSuspense";
    private const string AuditPendingAction = "AtribSuspensePendiente";
    private const string AuditRightAction = "REG_DERECHO";
    private const string AuditRightPendingAction = "REG_DERECHO_PENDIENTE";
    private const string DashboardSnapshotCacheKey = "remuneraciones:vacation-dashboard:v1";
    private static readonly SemaphoreSlim DashboardSnapshotGate = new(1, 1);
    private static readonly object DashboardSnapshotSync = new();
    private static long dashboardSnapshotGeneration;
    private static readonly string DiagnosticCodeVersion =
        typeof(VacationManagementService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(VacationManagementService).Assembly.GetName().Version?.ToString()
        ?? "desconocida";

    private bool DiagnosticEnabled(int employeeId) =>
        diagnostics?.Value.Enabled == true && diagnostics.Value.EmployeeId == employeeId;

    public async Task<VacationManagementDashboardDto> GetDashboardAsync(
        VacationManagementDashboardQuery query,
        CancellationToken cancellationToken = default)
    {
        var snapshot = diagnostics?.Value.Enabled == true
            ? await LoadDashboardSnapshotAsync(cancellationToken)
            : await GetDashboardSnapshotAsync(cancellationToken);
        return BuildDashboard(snapshot, query);
    }

    private async Task<DashboardSourceSnapshot> GetDashboardSnapshotAsync(CancellationToken cancellationToken)
    {
        if (dashboardCache is null) return await LoadDashboardSnapshotAsync(cancellationToken);
        if (dashboardCache.TryGetValue(DashboardSnapshotCacheKey, out DashboardSourceSnapshot? cached) && cached is not null)
            return cached;

        await DashboardSnapshotGate.WaitAsync(cancellationToken);
        try
        {
            if (dashboardCache.TryGetValue(DashboardSnapshotCacheKey, out cached) && cached is not null)
                return cached;
            FunctionalCacheKeyRegistry.Track(DashboardSnapshotCacheKey,
                ["source:vacation-management"], key =>
                {
                    lock (DashboardSnapshotSync)
                    {
                        Interlocked.Increment(ref dashboardSnapshotGeneration);
                        dashboardCache.Remove(key);
                    }
                });
            var generation = Volatile.Read(ref dashboardSnapshotGeneration);
            var snapshot = await LoadDashboardSnapshotAsync(cancellationToken);
            lock (DashboardSnapshotSync)
            {
                if (generation == dashboardSnapshotGeneration)
                {
                    dashboardCache.Set(DashboardSnapshotCacheKey, snapshot,
                        new Microsoft.Extensions.Caching.Memory.MemoryCacheEntryOptions
                        { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(10) });
                }
            }
            return snapshot;
        }
        finally
        {
            DashboardSnapshotGate.Release();
        }
    }

    private async Task<DashboardSourceSnapshot> LoadDashboardSnapshotAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var diagnosticTarget = diagnostics?.Value.Enabled == true ? diagnostics.Value.EmployeeId : 0;
        if (diagnosticTarget > 0)
            logger?.LogInformation(
                "INC01_CONTEXT CodeVersion={CodeVersion} Provider={Provider} Database={Database} DataSource={DataSource} EmployeeId={EmployeeId}",
                DiagnosticCodeVersion, db.Database.ProviderName, DiagnosticDatabaseName(db),
                DiagnosticDataSource(db), diagnosticTarget);
        var today = clock.PeruToday();
        var employees = await db.Employees.AsNoTracking()
            .Where(employee => employee.CompanyId == CompanyId
                               && employee.Status == "activo"
                               && (employee.HireDate == null || employee.HireDate <= today))
            .Select(employee => new EmployeeSummary(
                employee.EmployeeId, employee.FullName, employee.DocumentNumber, employee.AreaId,
                employee.Area == null ? null : employee.Area.Name, employee.Departamento, employee.Status,
                employee.HireDate, employee.FechaCese, employee.SaldoActualBuk,
                employee.SaldoLegalesBuk, employee.SaldoLegalesVencidasBuk, employee.SaldosBukSyncAt))
            .ToListAsync(cancellationToken);
        employees = employees.OrderBy(employee => employee.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (diagnosticTarget > 0 && employees.All(employee => employee.EmployeeId != diagnosticTarget))
            logger?.LogWarning(
                "INC01_EMPLOYEE_NOT_IN_UNIVERSE EmployeeId={EmployeeId} UniverseCount={UniverseCount}",
                diagnosticTarget, employees.Count);
        var employeeIds = employees.Select(employee => employee.EmployeeId).ToArray();
        var officialPlanning = employeeIds.Length == 0
            ? PlanningLedgerSnapshot.Empty
            : await new OfficialV2PlanningLedgerReader(clock).LoadAsync(db, employeeIds, today, cancellationToken);
        var movements = employeeIds.Length == 0 ? [] : await db.VacationMovements.AsNoTracking()
            .Where(movement => employeeIds.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);
        var currentLedger = employeeIds.Length == 0 ? [] : await db.LedgerFinales.AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId) && row.IsCurrent)
            .ToListAsync(cancellationToken);
        var bukRights = employeeIds.Length == 0 ? [] : await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId))
            .Select(row => new BukVacationEvidence(row.EmployeeId, row.Id, row.VacationDefinitionId,
                row.IsProportional, row.PeriodStartDate, row.PeriodEndDate, row.EarnedAt,
                row.EarnedDays, row.Compensated, row.SyncedAt))
            .ToListAsync(cancellationToken);
        var bukDefinitionIds = bukRights.Where(row => row.VacationDefinitionId.HasValue)
            .Select(row => row.VacationDefinitionId!.Value).Distinct().ToArray();
        var bukDefinitions = bukDefinitionIds.Length == 0 ? new Dictionary<int, VacationDefinition>()
            : await db.VacationDefinitions.AsNoTracking().Where(row => bukDefinitionIds.Contains(row.DefinitionId))
                .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);
        var purchases = employeeIds.Length == 0 ? [] : await db.AcuerdosCompra.AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId)).ToListAsync(cancellationToken);
        var accumulations = employeeIds.Length == 0 ? [] : await db.ConveniosAcumulacion.AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId)).ToListAsync(cancellationToken);
        var assignments = employeeIds.Length == 0 ? [] : (await VacationEffectiveAssignments.LoadAsync(db, employeeIds, cancellationToken))
            .Select(row => new AssignmentSource(row.VacationId, row.MovementId, row.Bag,
                row.Period, row.EarningPeriodId, row.VinculoLaboralId, row.Days, row.IdentidadCompleta)).ToList();

        var assignmentsByMovement = assignments.GroupBy(row => row.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var movementsByEmployee = movements.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationMovement>)group.ToList());
        var ledgerByEmployee = currentLedger.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());
        var purchasesByEmployee = purchases.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<AcuerdoCompra>)group.ToList());
        var accumulationsByEmployee = accumulations.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<ConvenioAcumulacion>)group.ToList());
        var employeePeriods = await LoadEmployeePeriodsAsync(db, employeeIds, cancellationToken);
        var periodsByEmployee = employeePeriods.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<EmployeePeriod>)group.ToList());
        var bukRightsByEmployee = bukRights.GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<BukVacationEvidence>)group.ToList());
        var findings = new List<VacationManagementFindingDto>();
        var employeesById = employees.ToDictionary(row => row.EmployeeId);
        foreach (var employee in employees)
        {
            var employeeMovements = movementsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [];
            var employeePeriodsForDiagnosis = periodsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [];
            var employeeBukRights = bukRightsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [];
            findings.AddRange(BuildFindings(employee, employeeMovements,
                ledgerByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                purchasesByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                accumulationsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                assignmentsByMovement, employeePeriodsForDiagnosis));
            findings.AddRange(BuildTruncasFindings(employee, employeeMovements, employeeBukRights,
                bukDefinitions, employeePeriodsForDiagnosis, today));
            var ledgerRowsForRights = ledgerByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [];
            var diagnosticEmployee = DiagnosticEnabled(employee.EmployeeId);
            if (diagnosticEmployee)
            {
                var diagnosticLinks = ResolveLinks(employee, employeePeriodsForDiagnosis);
                logger?.LogInformation(
                    "INC01_EMPLOYEE EmployeeId={EmployeeId} Name={EmployeeName} HireDate={HireDate} TerminationDate={TerminationDate} Links={Links} BukRows={BukRows} LedgerRows={LedgerRows} Movements={Movements}",
                    employee.EmployeeId, employee.Name, employee.HireDate, employee.TerminationDate,
                    diagnosticLinks.Select(link => new
                    {
                        link.VinculoLaboralId, link.HireDate, link.TerminationDate, link.IsCurrent
                    }),
                    employeeBukRights.Count, ledgerRowsForRights.Count, employeeMovements.Count);
                foreach (var row in employeeBukRights)
                {
                    var annual = VacationBukPeriodResolver.IsAnnualLegal(row.VacationDefinitionId,
                        row.IsProportional, row.Compensated, row.EarnedDays, bukDefinitions);
                    var matches = diagnosticLinks.Count == 0
                        ? []
                        : VacationBukPeriodResolver.FindMatches(row.PeriodStartDate, row.PeriodEndDate, diagnosticLinks);
                    logger?.LogInformation(
                        "INC01_BUK_ROW EmployeeId={EmployeeId} BukId={BukId} DefinitionId={DefinitionId} Start={Start} End={End} Earned={Earned} Proportional={Proportional} Compensated={Compensated} AnnualLegal={AnnualLegal} MatchCount={MatchCount} Matches={Matches}",
                        employee.EmployeeId, row.Id, row.VacationDefinitionId, row.PeriodStartDate,
                        row.PeriodEndDate, row.EarnedDays, row.IsProportional, row.Compensated, annual,
                        matches.Count, matches.Select(match => new
                        {
                            match.Link.VinculoLaboralId, Period = match.Period.Label,
                            match.Period.Start, match.Period.End
                        }));
                }
                foreach (var row in ledgerRowsForRights)
                {
                    logger?.LogInformation(
                        "INC01_LEDGER_ROW EmployeeId={EmployeeId} LedgerId={LedgerId} Period={Period} EarningPeriod={EarningPeriod} Vinculo={Vinculo} Bag={Bag} Earned={Earned} Taken={Taken} Pending={Pending} Start={Start} End={End} IsCurrent={IsCurrent}",
                        employee.EmployeeId, row.Id, row.Period, row.EarningPeriodId, row.VinculoLaboralId,
                        row.BagType, row.EarnedDays, row.TakenDays, row.PendingBalance,
                        row.PeriodStartDate, row.PeriodEndDate, row.IsCurrent);
                }
                foreach (var movement in employeeMovements)
                {
                    logger?.LogInformation(
                        "INC01_MOVEMENT_ROW EmployeeId={EmployeeId} MovementId={MovementId} SourceKey={SourceKey} Type={Type} Bag={Bag} Period={Period} EarningPeriod={EarningPeriod} Vinculo={Vinculo} Date={Date} Days={Days} State={State} Review={Review} Confidence={Confidence} ReversalOf={ReversalOf}",
                        employee.EmployeeId, movement.Id, movement.SourceRecordKey, movement.Type,
                        movement.Bag, movement.Period, movement.EarningPeriodId, movement.VinculoLaboralId,
                        movement.Date, movement.Days, movement.State, movement.ReviewState,
                        movement.Confidence, movement.ReversalOfMovementId);
                }
            }
            foreach (var bukPeriod in ResolveBukLegalRights(employee, employeeBukRights,
                         bukDefinitions, employeePeriodsForDiagnosis))
            {
                if (diagnosticEmployee)
                    logger?.LogInformation(
                        "INC01_BUK_GROUP EmployeeId={EmployeeId} Link={Link} Period={Period} Days={Days} EvidenceRows={EvidenceRows} EvidenceStart={EvidenceStart} EvidenceEnd={EvidenceEnd} ResolutionIssue={ResolutionIssue}",
                        employee.EmployeeId, bukPeriod.Link?.VinculoLaboralId, bukPeriod.Period?.Label,
                        bukPeriod.Days, bukPeriod.EvidenceRows, bukPeriod.EvidenceStart,
                        bukPeriod.EvidenceEnd, bukPeriod.ResolutionIssue);
                if (bukPeriod.Link is null || bukPeriod.Period is null)
                {
                    findings.Add(new VacationManagementFindingDto(
                        $"DERECHO_SIN_PERIODO:{employee.EmployeeId}:{bukPeriod.EvidenceStart:yyyyMMdd}",
                        employee.EmployeeId, employee.Name, employee.DocumentNumber, employee.AreaName,
                        "Diferencia de derecho adquirido", "Advertencia", "Baja", "En revisión",
                        "Período contractual Buk no resuelto",
                        $"{bukPeriod.EvidenceRows} fila(s) legales Buk desde {bukPeriod.EvidenceStart:dd/MM/yyyy}" +
                        (bukPeriod.EvidenceEnd is { } end ? $" hasta {end:dd/MM/yyyy}" : string.Empty) +
                        $" no se pudieron asociar inequívocamente a vínculo y período contractual: {bukPeriod.ResolutionIssue}",
                        "Revisar fechas y vínculo contractual con Remuneraciones. No regularizar derechos hasta resolver la identidad del período.",
                        null, null, AffectsPlanning: false));
                    continue;
                }
                if (bukPeriod.Period.End >= today) continue;
                var hasPeriodEvidence = VacationRightRecognition.HasPeriodEvidence(
                    bukPeriod.Period, bukPeriod.Link.VinculoLaboralId,
                    ledgerRowsForRights, employeeMovements);
                if (diagnosticEmployee)
                {
                    logger?.LogInformation(
                        "INC01_EVIDENCE EmployeeId={EmployeeId} Period={Period} Link={Link} HasPeriodEvidence={HasPeriodEvidence}",
                        employee.EmployeeId, bukPeriod.Period.Label, bukPeriod.Link.VinculoLaboralId,
                        hasPeriodEvidence);
                    foreach (var row in ledgerRowsForRights)
                    {
                        var included = VacationRightRecognition.MatchesPeriod(row, bukPeriod.Period);
                        var reason = included ? "coincide etiqueta o ventana contractual"
                            : !string.Equals(row.VinculoLaboralId, bukPeriod.Link.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                                ? "vínculo distinto"
                                : "fuera de etiqueta y ventana contractual";
                        logger?.LogInformation(
                            "INC01_LEDGER_MATCH EmployeeId={EmployeeId} Period={Period} LedgerId={LedgerId} Included={Included} Reason={Reason} RowPeriod={RowPeriod} RowEarning={RowEarning} RowStart={RowStart} RowEnd={RowEnd} Bag={Bag} Earned={Earned}",
                            employee.EmployeeId, bukPeriod.Period.Label, row.Id, included, reason,
                            row.Period, row.EarningPeriodId, row.PeriodStartDate, row.PeriodEndDate,
                            row.BagType, row.EarnedDays);
                    }
                    foreach (var movement in employeeMovements)
                    {
                        var included = VacationRightRecognition.MatchesPeriod(movement, bukPeriod.Period);
                        var reason = included ? "coincide etiqueta o fecha contractual"
                            : !string.Equals(movement.VinculoLaboralId, bukPeriod.Link.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                                ? "vínculo distinto"
                                : "fuera de etiqueta y fecha contractual";
                        var recognitionEligible = (movement.Bag == VacationMovementBag.LegalesVencidas
                                || movement.Bag == VacationMovementBag.Legales)
                            && movement.Type == VacationMovementType.Ajuste
                            && (string.Equals(movement.SourceRecordKey, VacationOpeningComponent.Derechos, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(movement.SourceRecordKey, "Regularizacion:Derecho", StringComparison.OrdinalIgnoreCase))
                            && !VacationRightRecognition.IsExactlyReversed(movement, employeeMovements);
                        var recognitionReason = recognitionEligible ? "elegible para derecho de apertura"
                            : movement.Bag is not (VacationMovementBag.LegalesVencidas or VacationMovementBag.Legales)
                                ? "bolsa distinta de Legales/LegalesVencidas"
                                : movement.Type != VacationMovementType.Ajuste
                                    ? "tipo distinto de Ajuste"
                                    : "source key no reconocido o movimiento revertido";
                        logger?.LogInformation(
                            "INC01_MOVEMENT_MATCH EmployeeId={EmployeeId} Period={Period} MovementId={MovementId} Included={Included} Reason={Reason} RecognitionEligible={RecognitionEligible} RecognitionReason={RecognitionReason} SourceKey={SourceKey} Type={Type} Bag={Bag} MovementPeriod={MovementPeriod} MovementEarning={MovementEarning} Date={Date} Days={Days}",
                            employee.EmployeeId, bukPeriod.Period.Label, movement.Id, included, reason,
                            recognitionEligible, recognitionReason, movement.SourceRecordKey,
                            movement.Type, movement.Bag, movement.Period, movement.EarningPeriodId,
                            movement.Date, movement.Days);
                    }
                }
                if (!hasPeriodEvidence) continue;
                var ledgerEarned = VacationRightRecognition.SumRecognizedEarned(
                    bukPeriod.Period, bukPeriod.Link.VinculoLaboralId,
                    ledgerRowsForRights, employeeMovements);
                if (diagnosticEmployee)
                    logger?.LogInformation(
                        "INC01_RECOGNITION EmployeeId={EmployeeId} Period={Period} Link={Link} GrossRecognized={GrossRecognized} BukDays={BukDays} Difference={Difference}",
                        employee.EmployeeId, bukPeriod.Period.Label, bukPeriod.Link.VinculoLaboralId,
                        ledgerEarned, bukPeriod.Days, bukPeriod.Days - ledgerEarned);
                if (Math.Abs(ledgerEarned - bukPeriod.Days) <= Tolerance) continue;
                findings.Add(new VacationManagementFindingDto(
                    $"DERECHO:{employee.EmployeeId}:{bukPeriod.Period.Label}", employee.EmployeeId, employee.Name,
                    employee.DocumentNumber, employee.AreaName, "Diferencia de derecho adquirido", "Advertencia", "Alta",
                    "Requiere acción", "Derecho Ledger distinto del devengo Buk",
                    $"Período {bukPeriod.Period.Label}: Ledger reconoce {ledgerEarned:0.####} días y Buk documenta {bukPeriod.Days:0.####} días.",
                    "Revisar evidencia de devengo y, si corresponde, simular una regularización fundamentada desde el expediente.",
                    bukPeriod.Period.Label, bukPeriod.Days - ledgerEarned, AffectsPlanning: false));
                if (diagnosticEmployee)
                    logger?.LogInformation(
                        "INC01_FINDING EmployeeId={EmployeeId} Period={Period} BukDays={BukDays} GrossRecognized={GrossRecognized} Difference={Difference}",
                        employee.EmployeeId, bukPeriod.Period.Label, bukPeriod.Days,
                        ledgerEarned, bukPeriod.Days - ledgerEarned);
            }
        }

        if (diagnostics?.Value.Enabled == true)
        {
            var targetId = diagnostics.Value.EmployeeId;
            logger?.LogInformation(
                "INC01_RESULT EmployeeId={EmployeeId} Findings={Findings}",
                targetId, findings.Where(row => row.EmployeeId == targetId)
                    .Select(row => new { row.Type, row.Period, row.Days, row.Status, row.Detail }));
        }

        foreach (var employeeId in officialPlanning.BlockedEmployees)
            if (employeesById.TryGetValue(employeeId, out var employee)) findings.Add(OperationalBlockFinding(employee));

        var indicatorExceptions = employeeIds.Length == 0 ? [] : await db.IndicatorCaptureExceptions.AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId) && row.Estado != "Resuelta")
            .ToListAsync(cancellationToken);
        foreach (var exception in indicatorExceptions)
            if (employeesById.TryGetValue(exception.EmployeeId, out var employee))
                findings.Add(IndicatorExceptionFinding(exception, employee.Name, employee.DocumentNumber, employee.AreaName));
        findings = GroupRepresentedOperations(findings, movements);

        var resolved = await db.HistoricalIncorporationAudits.AsNoTracking()
            .Where(row => (row.Action == AuditAction || row.Action == AuditPendingAction
                           || row.Action == AuditRightAction || row.Action == AuditRightPendingAction)
                          && row.Employee.CompanyId == CompanyId)
            .OrderByDescending(row => row.Date).Take(100)
            .Select(row => new
            {
                row.Id, row.Action, row.EmployeeId, row.Employee.FullName, row.Employee.DocumentNumber,
                AreaName = row.Employee.Area == null ? null : row.Employee.Area.Name,
                row.Period, row.Days, row.MovementId, row.Actor, row.Date, row.Detail
            }).ToListAsync(cancellationToken);
        var resolvedFindings = resolved.Select(row => new VacationManagementFindingDto(
            $"AUD:{row.Id}", row.EmployeeId, row.FullName, row.DocumentNumber, row.AreaName,
            row.Action == AuditAction ? "Compensación atribuida" : "Regularización pendiente de consistencia",
            row.Action is AuditAction or AuditRightAction ? "Resuelta" : "Advertencia", "Alta",
            row.Action is AuditAction or AuditRightAction ? "Resuelta" : "Consistencia pendiente",
            row.Action == AuditAction ? "Atribución confirmada" : "Falta actualizar caché/indicadores",
            row.Detail ?? "La compensación fue atribuida y auditada.",
            $"Movimiento #{row.MovementId} · responsable {row.Actor} · {row.Date:yyyy-MM-dd HH:mm} UTC",
            row.Period, row.Days, false, row.MovementId)).ToList();
        return new DashboardSourceSnapshot(employees, findings, resolvedFindings);
    }

    private static VacationManagementDashboardDto BuildDashboard(
        DashboardSourceSnapshot snapshot,
        VacationManagementDashboardQuery query)
    {
        var employees = snapshot.Employees;
        var findings = snapshot.Findings;
        var resolvedFindings = snapshot.Resolved;
        var filteredEmployees = employees.AsEnumerable();
        if (query.AreaId is { } areaId) filteredEmployees = filteredEmployees.Where(item => item.AreaId == areaId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            filteredEmployees = filteredEmployees.Where(item => item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (item.DocumentNumber?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || item.EmployeeId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        var allowedEmployeeIds = filteredEmployees.Select(item => item.EmployeeId).ToHashSet();
        var visible = findings.Where(item => allowedEmployeeIds.Contains(item.EmployeeId));
        if (!string.IsNullOrWhiteSpace(query.Type)) visible = visible.Where(item => MatchesCategory(item.Type, query.Type));
        if (!string.IsNullOrWhiteSpace(query.Severity)) visible = visible.Where(item => string.Equals(item.Severity, query.Severity, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query.Status)) visible = visible.Where(item => MatchesStatus(item.Status, query.Status));
        var ordered = visible.OrderByDescending(item => SeverityRank(item.Severity))
            .ThenBy(item => item.EmployeeName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Type, StringComparer.Ordinal).ThenBy(item => item.Id, StringComparer.Ordinal).ToList();
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 10, 100);
        var areas = employees.Select(item => item.AreaName).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var selected = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new VacationManagementDashboardDto(
            EmployeesPending: ordered.Where(item => item.Status != "Observación").Select(item => item.EmployeeId).Distinct().Count(),
            CriticalFindings: ordered.Count(item => item.Status == "Bloqueante"),
            PendingAttributions: ordered.Count(item => item.Type == "Compensación sin atribución" && item.Status == "Requiere acción"),
            PendingPurchases: ordered.Count(item => item.Type.Contains("compra", StringComparison.OrdinalIgnoreCase)
                                                    && item.Status == "Requiere acción"),
            ResolvedFindings: resolvedFindings.Count(item => item.Status == "Resuelta"),
            PlanningImpacts: ordered.Count(item => item.AffectsPlanning), Total: ordered.Count,
            Findings: selected, Resolved: resolvedFindings, Areas: areas)
        {
            CasesToResolve = ordered.Count(item => item.Status is "Bloqueante" or "Requiere acción"),
        };
    }

    private static bool MatchesCategory(string type, string category) => category switch
    {
        "rights-balances" => type is "Diferencia de derecho adquirido"
            or "Diferencia de truncas devengadas" or "Período contable inconsistente"
            or "Ajuste histórico sin período explícito" or "Vínculo sin identificar",
        "requests" => type is "Goce sin asignación válida" or "Necesidad vacacional indeterminada",
        "purchases-agreements" => type.Contains("compra", StringComparison.OrdinalIgnoreCase)
            || type.Contains("acumulación", StringComparison.OrdinalIgnoreCase)
            || type.Contains("compensación", StringComparison.OrdinalIgnoreCase),
        "other" => !MatchesCategory(type, "rights-balances")
            && !MatchesCategory(type, "requests") && !MatchesCategory(type, "purchases-agreements"),
        _ => string.Equals(type, category, StringComparison.OrdinalIgnoreCase),
    };

    private static bool MatchesStatus(string status, string filter) => filter switch
    {
        "requires-attention" => status is "Bloqueante" or "Requiere acción",
        "review" => string.Equals(status, "En revisión", StringComparison.OrdinalIgnoreCase),
        "observations" => string.Equals(status, "Observación", StringComparison.OrdinalIgnoreCase),
        _ => string.Equals(status, filter, StringComparison.OrdinalIgnoreCase),
    };

    public async Task<IReadOnlyList<VacationManagementEmployeeOptionDto>> SearchEmployeesAsync(
        string term,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var tokens = NormalizeSearchText(term).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0 || string.Join(' ', tokens).Length < 2) return [];
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employees = await db.Employees.AsNoTracking()
            .Where(employee => employee.CompanyId == CompanyId)
            .Select(employee => new VacationManagementEmployeeOptionDto(
                employee.EmployeeId, employee.FullName, employee.DocumentNumber,
                employee.Area == null ? null : employee.Area.Name,
                employee.Departamento, employee.Status))
            .ToListAsync(cancellationToken);

        return employees
            .Where(employee =>
            {
                var name = NormalizeSearchText(employee.Name);
                var document = NormalizeSearchText(employee.DocumentNumber);
                var id = employee.EmployeeId.ToString(CultureInfo.InvariantCulture);
                return tokens.All(token => name.Contains(token, StringComparison.Ordinal)
                    || document.Contains(token, StringComparison.Ordinal)
                    || id.Contains(token, StringComparison.Ordinal));
            })
            .OrderBy(employee => employee.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();
    }

    private static string NormalizeSearchText(string? value)
    {
        var decomposed = (value ?? string.Empty).Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.IsWhiteSpace(character) ? ' ' : char.ToUpperInvariant(character));
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    public async Task<VacationManagementEmployeeDto?> GetEmployeeCaseAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0) return null;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();
        var employee = await db.Employees.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.CompanyId == CompanyId)
            .Select(row => new EmployeeSummary(
                row.EmployeeId, row.FullName, row.DocumentNumber, row.AreaId,
                row.Area == null ? null : row.Area.Name, row.Departamento, row.Status,
                row.HireDate, row.FechaCese, row.SaldoActualBuk, row.SaldoLegalesBuk,
                row.SaldoLegalesVencidasBuk, row.SaldosBukSyncAt))
            .FirstOrDefaultAsync(cancellationToken);
        if (employee is null) return null;

        var isOperationallyEligible = IsOperationallyEligible(employee.Status, employee.HireDate, today);
        var officialPlanning = isOperationallyEligible
            ? await new OfficialV2PlanningLedgerReader(clock).LoadAsync(db, [employeeId], today, cancellationToken)
            : null;

        var periods = await db.EmployeePeriods.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId).ToListAsync(cancellationToken);
        var links = ResolveLinks(employee, periods);
        var ledger = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .OrderBy(row => row.Period).ThenBy(row => row.BagType)
            .ToListAsync(cancellationToken);
        var movements = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .OrderByDescending(row => row.Date).ThenByDescending(row => row.Id)
            .ToListAsync(cancellationToken);
        var reversedMovementIds = movements
            .Where(row => row.State == VacationMovementState.Vigente && row.ReversalOfMovementId.HasValue)
            .Select(row => row.ReversalOfMovementId!.Value).ToHashSet();
        var effectiveMovements = movements.Where(row => row.State == VacationMovementState.Vigente
            && row.ReversalOfMovementId is null && !reversedMovementIds.Contains(row.Id)).ToList();
        var effectiveMovementIds = effectiveMovements.Select(row => row.Id).ToHashSet();
        var requests = await db.VacationRequests.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .OrderByDescending(row => row.StartDate)
            .Select(row => new RequestSource(row.VacationId, row.StartDate, row.EndDate,
                row.Status, row.CalendarDays, row.WorkingDays, row.EstadoMapeo))
            .ToListAsync(cancellationToken);
        var requestIds = requests.Select(row => row.VacationId).ToHashSet();
        var assignments = requestIds.Count == 0
            ? []
            : (await VacationEffectiveAssignments.LoadAsync(db, [employeeId], cancellationToken))
                .Where(row => requestIds.Contains(row.VacationId))
                .Select(row => new AssignmentSource(row.VacationId, row.MovementId, row.Bag,
                    row.Period, row.EarningPeriodId, row.VinculoLaboralId, row.Days,
                    row.IdentidadCompleta))
                .ToList();
        var purchaseEntities = await db.AcuerdosCompra.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .OrderByDescending(row => row.CreatedAt)
            .ToListAsync(cancellationToken);
        var purchases = purchaseEntities.Select(row => new VacationManagementAgreementDto(
            row.Id, row.EsHistorico, row.PeriodoComprado, row.DiasComprados, row.Estado,
            row.EstadoContable, row.MovementId, row.DocumentoFirmado, row.DocumentoSubidoBuk,
            row.FechaDocumento, row.NumeroDocumentoLegal, row.SourceRecordKey)).ToList();
        var accumulationEntities = await db.ConveniosAcumulacion.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .OrderByDescending(row => row.CreatedAt)
            .ToListAsync(cancellationToken);
        var accumulations = accumulationEntities.Select(row => new VacationManagementAgreementDto(
            row.Id, row.EsHistorico, row.PeriodoAcumulado, row.DiasAcumulados, row.Estado,
            row.EstadoContable, row.MovementId, row.DocumentoFirmado, row.DocumentoSubidoBuk,
            row.FechaDocumento, row.NumeroDocumentoLegal, row.SourceRecordKey)).ToList();
        var assignmentMap = assignments.GroupBy(row => row.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var requestsDto = requests.Select(request =>
        {
            var requestAssignments = assignments.Where(row => row.VacationId == request.VacationId).ToList();
            var validAssignments = requestAssignments.Where(row => IsValidAssignment(row, links)
                && effectiveMovementIds.Contains(row.MovementId)).ToList();
            var requestMovements = effectiveMovements.Where(row =>
                string.Equals(row.ReferenceType, VacationMovementReference.Solicitud, StringComparison.OrdinalIgnoreCase)
                && row.ReferenceId == request.VacationId).ToList();
            var historicalCut = string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.Corte, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.MapeadaTemp, StringComparison.OrdinalIgnoreCase);
            var accountingStatus = validAssignments.Count > 0 || requestMovements.Count > 0
                ? "Contabilizada"
                : historicalCut ? "Reconocida en el corte histórico"
                : requestAssignments.Count > 0 ? "Asignación por revisar"
                : "Sin registro contable asociado";

            return new VacationManagementRequestDto(
                request.VacationId, request.StartDate, request.EndDate, request.Status,
                request.CalendarDays, request.WorkingDays,
                requestAssignments.Select(row => new VacationManagementAssignmentDto(
                    row.MovementId, row.Bag, row.Period, row.EarningPeriodId,
                    row.VinculoLaboralId, row.Days, IsValidAssignment(row, links)
                        && effectiveMovementIds.Contains(row.MovementId)))
                    .ToList())
            {
                AccountingStatus = accountingStatus,
                HasEffectiveReservation = officialPlanning?.Reservations.Any(row => row.VacationId == request.VacationId) == true,
                RecognizedDays = validAssignments.Count > 0
                    ? validAssignments.Sum(row => row.Days)
                    : requestMovements.Count > 0
                        ? requestMovements.Where(row => row.Days < 0m).Sum(row => Math.Abs(row.Days))
                        : null,
            };
        }).ToList();
        var movementDtos = movements.Select(row => new VacationManagementMovementDto(
            row.Id, row.Date, row.Type, row.Bag, row.Period, row.EarningPeriodId,
            row.VinculoLaboralId, row.Days, row.ReferenceType, row.ReferenceId,
            row.SourceSystem, row.SourceRecordKey, row.PostingKey, row.ReversalOfMovementId,
            row.Confidence, row.ReviewState, row.Reason)).ToList();
        var findings = BuildFindings(employee, movements, ledger, purchaseEntities,
            accumulationEntities, assignmentMap, periods);
        var employeeExceptions = await db.IndicatorCaptureExceptions.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.Estado != "Resuelta")
            .ToListAsync(cancellationToken);
        findings.AddRange(employeeExceptions.Select(row =>
            IndicatorExceptionFinding(row, employee.Name, employee.DocumentNumber, employee.AreaName)));
        var ledgerDto = ledger.Select(row => new VacationManagementPeriodDto(
            row.Period, row.BagType, row.PeriodStartDate, row.PeriodEndDate, row.MaxUseDate,
            row.EarnedDays, row.TakenDays, row.CompensatedDays, row.ExpiredDays,
            row.TruncatedDays, row.AccumulatedDays, row.ReservasAprobadas,
            row.SuspenseDays, row.PendingBalance, row.Confidence)
        { VinculoLaboralId = row.VinculoLaboralId, EarningPeriodId = row.EarningPeriodId }).ToList();
        var bukRights = await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);
        var definitionIds = bukRights.Where(row => row.VacationDefinitionId.HasValue)
            .Select(row => row.VacationDefinitionId!.Value).Distinct().ToArray();
        var definitions = definitionIds.Length == 0 ? new Dictionary<int, VacationDefinition>()
            : await db.VacationDefinitions.AsNoTracking().Where(row => definitionIds.Contains(row.DefinitionId))
                .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);
        var bukEvidence = bukRights.Select(row => new BukVacationEvidence(row.EmployeeId, row.Id,
            row.VacationDefinitionId, row.IsProportional, row.PeriodStartDate, row.PeriodEndDate,
            row.EarnedAt, row.EarnedDays, row.Compensated, row.SyncedAt)).ToList();
        var bukByPeriod = ResolveBukLegalRights(employee, bukEvidence, definitions, periods);
        foreach (var bukPeriod in bukByPeriod)
        {
            if (bukPeriod.Link is null || bukPeriod.Period is null)
            {
                findings.Add(Finding(employee, $"DERECHO_SIN_PERIODO:{bukPeriod.EvidenceStart:yyyyMMdd}",
                    "Diferencia de derecho adquirido", "Advertencia", "Baja", "En revisión",
                    "Período contractual Buk no resuelto",
                    $"{bukPeriod.EvidenceRows} fila(s) legales Buk no se asociaron inequívocamente a vínculo/período: {bukPeriod.ResolutionIssue}",
                    "Revisar fechas y vínculo contractual antes de regularizar.", null, null, affectsPlanning: false));
                continue;
            }
            var period = bukPeriod.Period.Label;
            if (bukPeriod.Period.End >= today) continue;
            var bukEarned = bukPeriod.Days;
            if (!VacationRightRecognition.HasPeriodEvidence(
                    bukPeriod.Period, bukPeriod.Link.VinculoLaboralId, ledger, movements)) continue;
            var ledgerEarned = VacationRightRecognition.SumRecognizedEarned(
                bukPeriod.Period, bukPeriod.Link.VinculoLaboralId, ledger, movements);
            if (Math.Abs(ledgerEarned - bukEarned) <= Tolerance) continue;
            findings.Add(Finding(employee, $"DERECHO:{period}", "Diferencia de derecho adquirido",
                "Advertencia", "Alta", "Requiere acción", "Derecho Ledger distinto del devengo Buk",
                $"Período {period}: Ledger reconoce {ledgerEarned:0.####} días y earned_vacations documenta {bukEarned:0.####} días.",
                "Revisar el detalle earned_vacations, el vínculo y la evidencia de devengo antes de simular una regularización.",
                period, bukEarned - ledgerEarned, affectsPlanning: false));
        }
        ledgerDto = ledgerDto.Select(row => row with
            { BukEarnedDays = row.Bag == VacationLedgerCategory.Legales
                && bukByPeriod.FirstOrDefault(item => item.Period is { } periodMatch
                    && SamePeriod(periodMatch.Label, row.Period)
                    && !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
                    && string.Equals(item.Link?.VinculoLaboralId, row.VinculoLaboralId,
                        StringComparison.OrdinalIgnoreCase)) is { } match ? match.Days : null })
            .ToList();
        foreach (var bukPeriod in bukByPeriod)
        {
            if (bukPeriod.Link is null || bukPeriod.Period is not { } resolvedPeriod) continue;
            var period = resolvedPeriod.Label;
            var days = bukPeriod.Days;
            if (ledgerDto.Any(row => row.Bag == VacationLedgerCategory.Legales
                && SamePeriod(row.Period, period)
                && string.Equals(row.VinculoLaboralId, bukPeriod.Link.VinculoLaboralId, StringComparison.OrdinalIgnoreCase))) continue;
            ledgerDto.Add(new VacationManagementPeriodDto(period, VacationLedgerCategory.Legales,
                resolvedPeriod.Start, resolvedPeriod.End, resolvedPeriod.End.AddYears(1),
                0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, "Buk; sin proyección Ledger")
            { BukEarnedDays = days, VinculoLaboralId = bukPeriod.Link.VinculoLaboralId,
                EarningPeriodId = resolvedPeriod.Label });
        }

        var earnedEvidence = bukRights.Select(row => new BukVacationEvidence(
            row.EmployeeId, row.Id, row.VacationDefinitionId, row.IsProportional, row.PeriodStartDate,
            row.PeriodEndDate, row.EarnedAt, row.EarnedDays, row.Compensated, row.SyncedAt)).ToList();
        findings.AddRange(BuildTruncasFindings(employee, movements, earnedEvidence, definitions, periods, today));
        if (officialPlanning?.BlockedEmployees.Contains(employeeId) == true)
            findings.Add(OperationalBlockFinding(employee));
        findings = GroupRepresentedOperations(findings, movements);
        if (!isOperationallyEligible)
            findings = findings.Select(MarkHistoricalObservation).ToList();

        var officialBalances = officialPlanning is null
            ? null
            : GetOfficialEmployeeBalances(employeeId, officialPlanning);
        var officialPeriodRows = (officialPlanning?.Rows ?? ledger)
            .Select(row => new VacationManagementPeriodDto(
                row.Period, row.BagType, row.PeriodStartDate, row.PeriodEndDate, row.MaxUseDate,
                row.EarnedDays, row.TakenDays, row.CompensatedDays, row.ExpiredDays,
                row.TruncatedDays, row.AccumulatedDays, row.ReservasAprobadas,
                row.SuspenseDays, row.PendingBalance, row.Confidence)
            { VinculoLaboralId = row.VinculoLaboralId, EarningPeriodId = row.EarningPeriodId })
            .Select(row => row with
            {
                BukEarnedDays = row.Bag == VacationLedgerCategory.Legales
                    ? bukByPeriod.FirstOrDefault(item => item.Period is { } resolved
                        && SamePeriod(resolved.Label, row.Period)
                        && !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
                        && string.Equals(item.Link?.VinculoLaboralId, row.VinculoLaboralId,
                            StringComparison.OrdinalIgnoreCase))?.Days
                    : null,
            }).ToList();
        var functionalPeriods = BuildFunctionalPeriods(
            officialPlanning?.Accounts ?? [], officialPeriodRows, requestsDto, purchases,
            accumulations, movementDtos, today);
        var accountingBalance = ledger.Where(row => !string.Equals(row.BagType, "Suspense", StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.PendingBalance);
        DateTime? ledgerCalculatedAt = ledger.Count == 0 ? null : ledger.Max(row => row.CalculatedAt);

        return new VacationManagementEmployeeDto(
            employee.EmployeeId, employee.Name, employee.DocumentNumber, employee.AreaName,
            employee.Department, employee.Status, employee.HireDate, employee.BukBalance,
            employee.BukLegalBalance, employee.BukExpiredBalance, employee.BukObservedAt,
            accountingBalance, ledgerDto, requestsDto, purchases,
            accumulations, movementDtos, findings)
        {
            Links = links.Select(link => new VacationManagementLinkDto(
                link.VinculoLaboralId, link.HireDate, link.TerminationDate, link.IsCurrent)).ToList(),
            FunctionalPeriods = functionalPeriods,
            ReservedDays = officialBalances?.ReservedDays ?? 0m,
            SuspenseBalance = officialBalances?.SuspenseBalance ?? 0m,
            AvailableAfterReservations = officialBalances?.AvailableAfterReservations,
            BukBalanceDifference = employee.BukBalance is { } bukBalance
                ? accountingBalance - bukBalance : null,
            LedgerCalculatedAt = ledgerCalculatedAt
        };
    }

    public async Task<VacationCompensationAttributionSimulationDto> SimulateAttributionAsync(
        VacationCompensationAttributionInput input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await SimulateAttributionAsync(db, input, cancellationToken);
    }

    public async Task<VacationCompensationAttributionResultDto> ApplyAttributionAsync(
        VacationCompensationAttributionInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await historicalWriteGuard.EnsureCanWriteAsync(cancellationToken);
        ValidateInput(input);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var reversalKey = ReversalPostingKey(input.MovementId);
        var attributionKey = AttributionPostingKey(input.MovementId);
        var existingAttribution = await db.VacationMovements.AsNoTracking()
            .FirstOrDefaultAsync(row => row.PostingKey == attributionKey
                                        && row.State == VacationMovementState.Vigente,
                cancellationToken);
        if (existingAttribution is not null)
        {
            var reversal = await db.VacationMovements.AsNoTracking()
                .FirstOrDefaultAsync(row => row.PostingKey == reversalKey
                                            && row.State == VacationMovementState.Vigente,
                    cancellationToken);
            var auditRow = await db.HistoricalIncorporationAudits
                .FirstOrDefaultAsync(row => row.MovementId == existingAttribution.Id
                    && (row.Action == AuditAction || row.Action == AuditPendingAction), cancellationToken);
            var audit = auditRow?.Id ?? 0;
            var pendingConsistencyComplete = auditRow?.Action != AuditPendingAction;
            if (!pendingConsistencyComplete && auditRow is not null)
            {
                var sourceDate = await db.VacationMovements.AsNoTracking()
                    .Where(row => row.Id == input.MovementId)
                    .Select(row => row.Date).FirstOrDefaultAsync(cancellationToken);
                pendingConsistencyComplete = await CompletePostCommitConsistencyAsync(
                    input.EmployeeId, auditRow.Id, sourceDate, cancellationToken);
            }
            var current = await SimulateAttributionAsync(db, input with { SimulationKey = string.Empty }, cancellationToken);
            var alreadyResolved = reversal is not null
                                  && await IsCauseResolvedAsync(db, input.MovementId, cancellationToken);
            if (alreadyResolved)
            {
                var caseAfter = await GetEmployeeCaseAsync(input.EmployeeId, cancellationToken);
                alreadyResolved = caseAfter is not null && !caseAfter.Findings.Any(finding =>
                    finding.Type == "Compensación sin atribución" && finding.MovementId == input.MovementId);
            }
            return new VacationCompensationAttributionResultDto(
                alreadyResolved && pendingConsistencyComplete, true, alreadyResolved,
                reversal?.Id ?? 0, existingAttribution.Id, audit, current,
                pendingConsistencyComplete
                    ? "Esta compensación ya fue atribuida. No se creó otro descuento."
                    : "La atribución existe, pero su consistencia derivada está pendiente; reintenta la actualización.")
            { ConsistencyPending = !pendingConsistencyComplete };
        }

        var simulation = await SimulateAttributionAsync(db, input, cancellationToken);
        if (!simulation.CanApply)
            throw new InvalidOperationException(simulation.Detail);
        if (!string.Equals(simulation.SimulationKey, input.SimulationKey, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "La evidencia cambió desde la simulación. Actualiza el expediente y simula otra vez.");

        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var operationDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await operationDb.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);
            try
            {
                await AcquireAttributionLockAsync(operationDb, input.EmployeeId, input.MovementId, cancellationToken);
                var committedAttribution = await operationDb.VacationMovements.AsNoTracking()
                    .FirstOrDefaultAsync(row => row.PostingKey == attributionKey
                                                && row.State == VacationMovementState.Vigente,
                        cancellationToken);
                if (committedAttribution is not null)
                {
                    var committedReversal = await operationDb.VacationMovements.AsNoTracking()
                        .FirstOrDefaultAsync(row => row.PostingKey == reversalKey
                                                    && row.State == VacationMovementState.Vigente,
                            cancellationToken);
                    var committedAuditId = await operationDb.HistoricalIncorporationAudits.AsNoTracking()
                        .Where(row => row.MovementId == committedAttribution.Id
                            && (row.Action == AuditAction || row.Action == AuditPendingAction))
                        .Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken) ?? 0;
                    await transaction.CommitAsync(cancellationToken);
                    var committedSourceDate = await operationDb.VacationMovements.AsNoTracking()
                        .Where(row => row.Id == input.MovementId).Select(row => row.Date)
                        .FirstOrDefaultAsync(cancellationToken);
                    return (ReversalId: committedReversal?.Id ?? 0,
                        AttributionId: committedAttribution.Id, AuditId: committedAuditId,
                        SourceDate: committedSourceDate, AlreadyApplied: true);
                }
                var currentSimulation = await SimulateAttributionAsync(operationDb, input, cancellationToken);
                if (!currentSimulation.CanApply
                    || !string.Equals(currentSimulation.SimulationKey, input.SimulationKey, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "La cuenta o evidencia cambió durante la confirmación. Vuelve a simular la operación.");

                var source = await operationDb.VacationMovements
                    .FirstOrDefaultAsync(row => row.Id == input.MovementId
                                                && row.EmployeeId == input.EmployeeId,
                        cancellationToken)
                    ?? throw new InvalidOperationException("La compensación ya no está disponible.");
                var now = clock.UtcStamp();
                var reversal = new VacationMovement
                {
                    EmployeeId = source.EmployeeId,
                    Type = source.Type,
                    Bag = source.Bag,
                    Period = source.Period,
                    EarningPeriodId = source.EarningPeriodId,
                    Date = clock.PeruToday(),
                    Days = -source.Days,
                    ReferenceType = source.ReferenceType,
                    ReferenceId = source.ReferenceId,
                    Reason = $"Reverso por atribución a {input.Period.Trim()}",
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.Actor.Trim(),
                    CreatedAt = now,
                    VinculoLaboralId = source.VinculoLaboralId,
                    PostingKey = reversalKey,
                    ReversalOfMovementId = source.Id,
                    SourceSystem = VacationMovementSource.Ibr,
                    SourceRecordKey = source.SourceRecordKey,
                    SourceHash = source.SourceHash,
                    Confidence = source.Confidence,
                    ReviewState = "Aprobado"
                };
                var attributed = new VacationMovement
                {
                    EmployeeId = source.EmployeeId,
                    Type = VacationMovementType.Compensacion,
                    Bag = VacationMovementBag.Legales,
                    Period = input.Period.Trim(),
                    EarningPeriodId = input.Period.Trim(),
                    Date = source.Date,
                    Days = source.Days,
                    ReferenceType = "Regularizacion",
                    ReferenceId = source.Id,
                    Reason = input.Justification.Trim(),
                    State = VacationMovementState.Vigente,
                    CreatedBy = input.Actor.Trim(),
                    CreatedAt = now,
                    VinculoLaboralId = input.VinculoLaboralId.Trim(),
                    PostingKey = attributionKey,
                    SourceSystem = VacationMovementSource.Ibr,
                    SourceRecordKey = $"Regularizacion:Suspense:{source.Id}",
                    SourceHash = source.SourceHash,
                    Confidence = PersistableConfidence(currentSimulation.Confidence),
                    ReviewState = "Aprobado"
                };
                operationDb.VacationMovements.AddRange(reversal, attributed);
                await operationDb.SaveChangesAsync(cancellationToken);
                if (input.C4EvidenceMovementId is { } c4Id)
                {
                    var c4 = await operationDb.VacationMovements.FirstOrDefaultAsync(row => row.Id == c4Id
                        && row.EmployeeId == input.EmployeeId && row.State == VacationMovementState.Vigente,
                        cancellationToken) ?? throw new InvalidOperationException("La evidencia C4 seleccionada ya no está vigente.");
                    if (!IsC4Evidence(c4) || c4.Days != source.Days
                        || await operationDb.VacationMovements.AnyAsync(row => row.ReversalOfMovementId == c4.Id
                            && row.State == VacationMovementState.Vigente, cancellationToken))
                        throw new InvalidOperationException("La evidencia C4 cambió o ya fue revertida; vuelve a simular.");
                    operationDb.VacationMovements.Add(new VacationMovement
                    {
                        EmployeeId = c4.EmployeeId, Type = c4.Type, Bag = c4.Bag,
                        Period = c4.Period, EarningPeriodId = c4.EarningPeriodId,
                        Date = clock.PeruToday(), Days = -c4.Days,
                        ReferenceType = c4.ReferenceType, ReferenceId = c4.ReferenceId,
                        Reason = $"Reverso C4 por duplicidad corroborada: {input.EvidenceReference.Trim()}",
                        State = VacationMovementState.Vigente, CreatedBy = input.Actor.Trim(), CreatedAt = now,
                        VinculoLaboralId = c4.VinculoLaboralId,
                        PostingKey = $"Remuneraciones:AtribucionSuspense:C4:Reverso:{c4.Id}",
                        ReversalOfMovementId = c4.Id, SourceSystem = VacationMovementSource.Ibr,
                        SourceRecordKey = c4.SourceRecordKey, SourceHash = c4.SourceHash,
                        Confidence = c4.Confidence, ReviewState = "Aprobado"
                    });
                    await operationDb.SaveChangesAsync(cancellationToken);
                }
                var purchase = await EnsureHistoricalPurchaseAgreementAsync(
                    operationDb, input, source, attributed, now, cancellationToken);
                var detail = BuildAuditDetail(input, source, currentSimulation);
                if (purchase is not null)
                    detail = $"{detail} AcuerdoCompraID={purchase.Id}; EstadoContable=YaContabilizado; sin nuevo descuento.";
                if (input.C4EvidenceMovementId is { } selectedC4)
                    detail = $"{detail} EvidenciaC4Revertida={selectedC4}; representaciones netas conservadas sin segundo impacto.";
                var auditRow = new HistoricalIncorporationAudit
                {
                    Action = AuditPendingAction,
                    Actor = input.Actor.Trim(),
                    Tipo = "Compensacion",
                    SourceRecordKey = source.SourceRecordKey ?? $"Movimiento:{source.Id}",
                    EmployeeId = source.EmployeeId,
                    Period = input.Period.Trim(),
                    Days = Math.Abs(source.Days),
                    MovementId = attributed.Id,
                    Detail = detail,
                    Date = now
                };
                operationDb.HistoricalIncorporationAudits.Add(auditRow);
                await operationDb.SaveChangesAsync(cancellationToken);

                var projection = await VacationOfficialLedgerProjection.SynchronizeAsync(
                    operationDb, [input.EmployeeId], clock.PeruToday(), clock, cancellationToken,
                    throwOnBlocked: true);
                if (projection.BlockedEmployees.Count > 0)
                    throw new InvalidOperationException("No se pudo recalcular el expediente contable del colaborador.");
                var official = await new OfficialV2PlanningLedgerReader(clock).LoadAsync(
                    operationDb, [input.EmployeeId], clock.PeruToday(), cancellationToken);
                if (official.BlockedEmployees.Contains(input.EmployeeId))
                    throw new InvalidOperationException("El lector oficial todavía bloquea al colaborador después de la regularización; se revierte la operación.");
                await transaction.CommitAsync(cancellationToken);
                return (ReversalId: reversal.Id, AttributionId: attributed.Id,
                    AuditId: auditRow.Id, SourceDate: source.Date, AlreadyApplied: false);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });

        var consistencyComplete = await CompletePostCommitConsistencyAsync(
            input.EmployeeId, result.AuditId, result.SourceDate, cancellationToken);

        await using var verifyDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var resolved = await IsCauseResolvedAsync(verifyDb, input.MovementId, cancellationToken);
        if (resolved)
        {
            var caseAfter = await GetEmployeeCaseAsync(input.EmployeeId, cancellationToken);
            resolved = caseAfter is not null && !caseAfter.Findings.Any(finding =>
                finding.Type == "Compensación sin atribución" && finding.MovementId == input.MovementId);
        }
        var finalSimulation = await SimulateAttributionAsync(
            verifyDb, input with { SimulationKey = string.Empty }, cancellationToken);
        return new VacationCompensationAttributionResultDto(
            resolved && consistencyComplete, result.AlreadyApplied, resolved, result.ReversalId, result.AttributionId, result.AuditId,
            finalSimulation,
            !consistencyComplete
                ? "La atribución quedó registrada, pero la actualización de caché/indicadores está pendiente y requiere recuperación."
                : resolved
                    ? "Compensación atribuida, expediente y lector oficial verificados; vistas derivadas actualizadas."
                    : "La operación se guardó, pero el diagnóstico todavía detecta la causa. Revisa el expediente.")
        { ConsistencyPending = !consistencyComplete };
    }

    public async Task<VacationRightAdjustmentSimulationDto> SimulateRightAdjustmentAsync(
        VacationRightAdjustmentInput input,
        CancellationToken cancellationToken = default)
    {
        ValidateRightAdjustmentInput(input, requireSimulationKey: false);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employee = await db.Employees.AsNoTracking().Where(row => row.EmployeeId == input.EmployeeId
                && row.CompanyId == CompanyId).Select(row => new EmployeeSummary(
                    row.EmployeeId, row.FullName, row.DocumentNumber, row.AreaId,
                    row.Area == null ? null : row.Area.Name, row.Departamento, row.Status,
                    row.HireDate, row.FechaCese, row.SaldoActualBuk, row.SaldoLegalesBuk,
                    row.SaldoLegalesVencidasBuk, row.SaldosBukSyncAt))
            .SingleOrDefaultAsync(cancellationToken);
        if (employee is null) throw new InvalidOperationException("El colaborador no pertenece a la empresa habilitada.");
        var links = ResolveLinks(employee, await LoadEmployeePeriodsAsync(db, [input.EmployeeId], cancellationToken));
        if (links.Count == 0) throw new InvalidOperationException("No se pudo resolver el vínculo laboral con la lógica oficial.");
        var targetLink = links.SingleOrDefault(link => Same(link.VinculoLaboralId, input.VinculoLaboralId))
            ?? throw new InvalidOperationException("El vínculo laboral seleccionado no existe en el historial oficial.");
        if (!SamePeriod(input.Period, input.EarningPeriodId))
            throw new InvalidOperationException("El período contable y el período de devengo deben coincidir para regularizar derechos.");
        var targetPeriod = VacationBukPeriodResolver.ResolveContractPeriod(targetLink, input.EarningPeriodId)
            ?? throw new InvalidOperationException("El período de devengo no corresponde a una anualidad del vínculo seleccionado.");
        // Se prefiltra solo por empleado; la identidad contractual se decide con el matcher
        // central sobre la ventana anual completa, sin tolerancias SQL de fecha.
        var bukRows = await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId)
            .OrderBy(row => row.Id)
            .Select(row => new BukEarnedEvidence(row.Id, row.VacationDefinitionId, row.IsProportional,
                row.EarnedDays, row.PeriodStartDate, row.PeriodEndDate, row.Compensated, row.SyncedAt))
            .ToListAsync(cancellationToken);
        var evidenceDefinitionIds = bukRows.Where(row => row.VacationDefinitionId.HasValue)
            .Select(row => row.VacationDefinitionId!.Value).Distinct().ToArray();
        var evidenceDefinitions = evidenceDefinitionIds.Length == 0 ? new Dictionary<int, VacationDefinition>()
            : await db.VacationDefinitions.AsNoTracking().Where(row => evidenceDefinitionIds.Contains(row.DefinitionId))
                .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);
        bukRows = bukRows.Where(row => VacationBukPeriodResolver.IsAnnualLegal(row.VacationDefinitionId,
                row.IsProportional, row.Compensated, row.EarnedDays, evidenceDefinitions)
            && VacationBukPeriodResolver.FindMatches(row.PeriodStartDate, row.PeriodEndDate, links,
                targetLink.VinculoLaboralId, input.EarningPeriodId).Count == 1).ToList();
        var evidenceDays = bukRows.Sum(row => row.EarnedDays);
        if (bukRows.Count == 0 || Math.Abs(evidenceDays - input.TargetEarnedDays) > Tolerance)
            throw new InvalidOperationException("El derecho objetivo debe coincidir con el devengo legal disponible en Buk para ese período; si la evidencia externa requiere otro valor, debe pasar por revisión documental.");
        var evidenceLinks = bukRows.Select(_ => targetLink.VinculoLaboralId)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (evidenceLinks.Count != 1 || !string.Equals(evidenceLinks[0], input.VinculoLaboralId.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El devengo Buk no corresponde inequívocamente al vínculo seleccionado.");
        var identity = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId
                          && (row.Bag == VacationMovementBag.Legales || row.Bag == VacationMovementBag.LegalesVencidas)
                          && row.Period == input.Period && row.State == VacationMovementState.Vigente
                          && row.VinculoLaboralId != null)
            .Select(row => new { row.VinculoLaboralId, row.EarningPeriodId }).Distinct().ToListAsync(cancellationToken);
        if (identity.Any(row => !string.Equals(row.VinculoLaboralId, input.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                                || !string.Equals(row.EarningPeriodId, input.EarningPeriodId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("El período tiene identidad laboral distinta o ambigua; requiere revisión individual.");
        var right = new VacationRegularizationRightTarget(input.Period, input.TargetEarnedDays,
            input.VinculoLaboralId, input.EarningPeriodId, true, true,
            BukEvidenceKey: BukEvidenceFingerprint(bukRows),
            PeriodStart: targetPeriod.Start, PeriodEnd: targetPeriod.End);
        var result = await new VacationLedgerRegularizationSimulationService(dbContextFactory)
            .SimulateAsync(input.EmployeeId, [right], [], cancellationToken: cancellationToken);
        var recognizedRightBags = new[] { VacationLedgerCategory.Legales, VacationLedgerCategory.LegalesVencidas };
        var before = result.Before.Where(row => recognizedRightBags.Contains(row.BagType)).ToList();
        var after = result.After.Where(row => recognizedRightBags.Contains(row.BagType)).ToList();
        var currentEarned = result.RecognizedRightsBefore.GetValueOrDefault(input.Period);
        var targetEarned = result.RecognizedRightsAfter.GetValueOrDefault(input.Period);
        var periodBalanceAfter = after.Where(row => SamePeriod(row.Period, input.Period)).Sum(row => row.Saldo);
        var reserved = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId && row.IsCurrent
                && recognizedRightBags.Contains(row.BagType) && row.Period == input.Period)
            .SumAsync(row => (decimal?)row.ReservasAprobadas, cancellationToken) ?? 0m;
        var reservationDays = await VacationReservationBuilder.BuildAsync(
            db, [input.EmployeeId], clock.PeruToday(), cancellationToken: cancellationToken);
        var periodReservations = reservationDays.Where(row => row.Bag is VacationMovementBag.Legales or VacationMovementBag.LegalesVencidas
            && SamePeriod(row.Period, input.Period)).Sum(row => row.Days);
        var warnings = result.ReviewReasons.ToList();
        if (periodBalanceAfter + Tolerance < reserved)
            warnings.Add($"El ajuste dejaría {periodBalanceAfter:0.####} días para {reserved:0.####} días ya reservados.");
        if (periodBalanceAfter + Tolerance < periodReservations)
            warnings.Add($"El saldo simulado ({periodBalanceAfter:0.####}) no cubre {periodReservations:0.####} días de solicitudes aprobadas vigentes.");
        return new VacationRightAdjustmentSimulationDto(
            result.Status == "Regularizable" && periodBalanceAfter + Tolerance >= reserved
                && periodBalanceAfter + Tolerance >= periodReservations, input.EmployeeId, input.Period,
            currentEarned, targetEarned, decimal.Round(targetEarned - currentEarned, 4),
            result.Before.Sum(row => row.Saldo), result.After.Sum(row => row.Saldo),
            before.Where(row => SamePeriod(row.Period, input.Period)).Sum(row => row.Saldo),
            periodBalanceAfter,
            "Alta", warnings.Count > 0 ? string.Join(" | ", warnings)
                : $"Devengo Buk verificado ({evidenceDays:0.####} días). Se proyecta el expediente Ledger V2.",
            warnings, result.SimulationKey)
        { BukEvidenceIds = bukRows.Select(row => row.Id).Order().ToList(),
            BukEvidenceKey = BukEvidenceFingerprint(bukRows),
            PeriodStart = targetPeriod.Start, PeriodEnd = targetPeriod.End };
    }

    public async Task<VacationRightAdjustmentResultDto> ApplyRightAdjustmentAsync(
        VacationRightAdjustmentInput input,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await historicalWriteGuard.EnsureCanWriteAsync(cancellationToken);
        ValidateRightAdjustmentInput(input, requireSimulationKey: true);
        var simulation = await SimulateRightAdjustmentAsync(input, cancellationToken);
        if (!simulation.CanApply || !string.Equals(simulation.SimulationKey, input.SimulationKey, StringComparison.Ordinal))
            throw new InvalidOperationException("La evidencia o el saldo cambió desde la simulación; simula de nuevo.");
        var right = new VacationRegularizationRightTarget(input.Period, input.TargetEarnedDays,
            input.VinculoLaboralId, input.EarningPeriodId, true, true,
            BukEvidenceKey: simulation.BukEvidenceKey,
            PeriodStart: simulation.PeriodStart, PeriodEnd: simulation.PeriodEnd);
        var applyService = new VacationLedgerRegularizationApplyService(dbContextFactory,
            new VacationLedgerRegularizationSimulationService(dbContextFactory), writeGuard, clock);
        var applied = await applyService.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(
            input.EmployeeId, [right], [], DryRun: false, CandidateApproved: true,
            ApprovedSimulationKey: input.SimulationKey, Actor: input.Actor)
        { EvidenceReference = $"{input.EvidenceReference.Trim()} | Buk ApiPeriodoID: {string.Join(',', simulation.BukEvidenceIds)}",
            Justification = input.Justification, AuditRightAdjustment = true }, cancellationToken);
        int movementId; int auditId;
        var postingKey = $"RegularizeRight:{input.SimulationKey}:{input.Period}";
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            movementId = await db.VacationMovements.AsNoTracking()
                .Where(row => row.EmployeeId == input.EmployeeId && row.PostingKey == postingKey)
                .Select(row => row.Id).SingleOrDefaultAsync(cancellationToken);
            auditId = movementId == 0 ? 0 : await db.HistoricalIncorporationAudits.AsNoTracking()
                .Where(row => row.MovementId == movementId && row.Tipo == "DERECHO")
                .Select(row => row.Id).FirstOrDefaultAsync(cancellationToken);
        }
        var verified = auditId > 0 && await CompletePostCommitConsistencyAsync(
            input.EmployeeId, auditId, clock.PeruToday(), cancellationToken);
        var after = await SimulateRightAdjustmentAsync(input with { SimulationKey = string.Empty }, cancellationToken);
        verified &= Math.Abs(after.CurrentEarnedDays - input.TargetEarnedDays) <= Tolerance;
        return new VacationRightAdjustmentResultDto(movementId > 0, applied.Status == "YaAplicada", verified,
            movementId, auditId, after, verified ? "Derecho regularizado y verificado." :
                "El movimiento quedó aplicado y auditado en el Ledger; la consistencia derivada sigue pendiente y puede reintentarse desde el historial.");
    }

    private static async Task<AcuerdoCompra?> EnsureHistoricalPurchaseAgreementAsync(
        IbrDbContext db,
        VacationCompensationAttributionInput input,
        VacationMovement source,
        VacationMovement attributed,
        DateTime now,
        CancellationToken cancellationToken)
    {
        AcuerdoCompra? agreement = null;
        if (input.PurchaseAgreementId is { } agreementId)
        {
            agreement = await db.AcuerdosCompra.FirstOrDefaultAsync(row => row.Id == agreementId
                && row.EmployeeId == source.EmployeeId, cancellationToken)
                ?? throw new InvalidOperationException("El acuerdo de compra seleccionado no existe para el colaborador.");
            if (!Same(agreement.PeriodoComprado, input.Period)
                || Math.Abs(agreement.DiasComprados - Math.Abs(source.Days)) > Tolerance)
                throw new InvalidOperationException("El acuerdo seleccionado no coincide con el período y días de la compensación.");
        }
        else if (input.CreateHistoricalPurchaseAgreement)
        {
            var matches = await db.AcuerdosCompra.Where(row => row.EmployeeId == source.EmployeeId
                    && row.EsHistorico && row.EstadoContable == EstadoContableHistorico.YaContabilizado
                    && row.PeriodoComprado == input.Period
                    && row.DiasComprados == Math.Abs(source.Days))
                .ToListAsync(cancellationToken);
            if (matches.Count > 1)
                throw new InvalidOperationException("Hay varios acuerdos históricos compatibles; selecciona explícitamente el correcto.");
            agreement = matches.SingleOrDefault();
            if (agreement is null)
            {
                agreement = new AcuerdoCompra
                {
                    EmployeeId = source.EmployeeId,
                    PeriodoComprado = input.Period.Trim(),
                    DiasComprados = Math.Abs(source.Days),
                    Estado = "Aprobado",
                    EsHistorico = true,
                    EstadoContable = EstadoContableHistorico.YaContabilizado,
                    SourceRecordKey = $"Regularizacion:CompraSuspense:{source.Id}",
                    VinculoLaboralId = input.VinculoLaboralId.Trim(),
                    EarningPeriodId = input.Period.Trim(),
                    CreatedAt = now
                };
                db.AcuerdosCompra.Add(agreement);
            }
        }

        if (agreement is null) return null;
        if (!agreement.EsHistorico
            || agreement.EstadoContable != EstadoContableHistorico.YaContabilizado)
            throw new InvalidOperationException("Solo se puede vincular una compra histórica ya contabilizada; los acuerdos nuevos siguen su flujo contable propio.");
        if (agreement.MovementId is { } existingMovementId
            && existingMovementId != source.Id && existingMovementId != attributed.Id)
            throw new InvalidOperationException("El acuerdo ya está vinculado a otro movimiento contable.");
        agreement.MovementId = attributed.Id;
        agreement.VinculoLaboralId ??= input.VinculoLaboralId.Trim();
        agreement.EarningPeriodId ??= input.Period.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return agreement;
    }

    public async Task<bool> RetryPendingConsistencyAsync(
        int auditId,
        CancellationToken cancellationToken = default)
    {
        await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await historicalWriteGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var audit = await db.HistoricalIncorporationAudits.AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == auditId
                && (row.Action == AuditPendingAction || row.Action == AuditRightPendingAction),
                cancellationToken);
        if (audit is null) return false;
        if (audit.Tipo == "DERECHO")
            return await CompletePostCommitConsistencyAsync(audit.EmployeeId, auditId,
                clock.PeruToday(), cancellationToken);
        var sourceId = await db.VacationMovements.AsNoTracking()
            .Where(row => row.Id == audit.MovementId)
            .Select(row => (int?)row.ReferenceId).FirstOrDefaultAsync(cancellationToken);
        if (sourceId is null) return false;
        var sourceDate = await db.VacationMovements.AsNoTracking()
            .Where(row => row.Id == sourceId.Value)
            .Select(row => row.Date).FirstOrDefaultAsync(cancellationToken);
        return await CompletePostCommitConsistencyAsync(audit.EmployeeId, auditId,
            sourceDate, cancellationToken);
    }

    private async Task<bool> CompletePostCommitConsistencyAsync(
        int employeeId,
        int auditId,
        DateOnly sourceDate,
        CancellationToken cancellationToken)
    {
        try
        {
            cacheRefreshSignal?.NotifyEmployeeChanged(employeeId);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var official = await new OfficialV2PlanningLedgerReader(clock)
                .LoadAsync(db, [employeeId], clock.PeruToday(), cancellationToken);
            if (official.BlockedEmployees.Contains(employeeId)) return false;

            if (indicatorSnapshots is not null)
            {
                await indicatorSnapshots.ResolveEmployeeExceptionsAsync(
                    employeeId, "Regularización Remuneraciones", cancellationToken);
                var today = clock.PeruToday();
                var openSnapshots = await db.IndicatorSnapshots.AsNoTracking()
                    .Where(row => row.EmployeeId == employeeId && !row.Cerrado
                                  && row.CicloHito == "operativo" && row.VersionCalculo == 1
                                  && (row.Anio > sourceDate.Year
                                      || (row.Anio == sourceDate.Year && row.Mes >= sourceDate.Month))
                                  && (row.Anio < today.Year
                                      || (row.Anio == today.Year && row.Mes <= today.Month)))
                    .Select(row => new { Year = (int)row.Anio, Month = (int)row.Mes })
                    .ToListAsync(cancellationToken);
                var currentIsClosed = await db.IndicatorSnapshots.AsNoTracking()
                    .AnyAsync(row => row.EmployeeId == employeeId && row.Anio == today.Year
                                     && row.Mes == today.Month && row.CicloHito == "operativo"
                                     && row.VersionCalculo == 1 && row.Cerrado, cancellationToken);
                var months = openSnapshots.Select(month => (month.Year, month.Month))
                    .Append((today.Year, today.Month))
                    .Where(month => !(month.Year == today.Year && month.Month == today.Month && currentIsClosed))
                    .Distinct().ToList();
                if (months.Count > 0)
                {
                    var refreshed = await indicatorSnapshots.RecalcularEmpleadoMesesAsync(
                        employeeId, months, cancellationToken, overwriteClosed: false);
                    if (refreshed.Count != months.Count) return false;
                    for (var index = 0; index < openSnapshots.Count; index++)
                    {
                        var monthIndex = months.IndexOf((openSnapshots[index].Year, openSnapshots[index].Month));
                        if (monthIndex >= 0 && !refreshed[monthIndex]) return false;
                    }
                }
            }

            var audit = await db.HistoricalIncorporationAudits.FirstOrDefaultAsync(
                row => row.Id == auditId && (row.Action == AuditPendingAction
                    || row.Action == AuditRightPendingAction), cancellationToken);
            if (audit is not null)
            {
                if (audit.Tipo == "DERECHO")
                {
                    var periodExists = await db.LedgerFinales.AsNoTracking().AnyAsync(row =>
                        row.EmployeeId == employeeId && row.IsCurrent && row.Period == audit.Period
                        && row.BagType == VacationLedgerCategory.Legales, cancellationToken);
                    if (!periodExists) return false;
                    audit.Action = AuditRightAction;
                    await db.SaveChangesAsync(cancellationToken);
                    return true;
                }
                var sourceId = await db.VacationMovements.AsNoTracking()
                    .Where(row => row.Id == audit.MovementId)
                    .Select(row => (int?)row.ReferenceId).FirstOrDefaultAsync(cancellationToken);
                if (sourceId is null
                    || !await IsCauseResolvedAsync(db, sourceId.Value, cancellationToken)) return false;
                var caseFile = await GetEmployeeCaseAsync(employeeId, cancellationToken);
                if (caseFile is null || caseFile.Findings.Any(finding =>
                        finding.Type == "Compensación sin atribución" && finding.MovementId == sourceId.Value))
                    return false;
                audit.Action = AuditAction;
                await db.SaveChangesAsync(cancellationToken);
            }
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // El ledger ya fue confirmado de forma atómica; la auditoría pendiente habilita reintento.
            return false;
        }
    }

    private async Task<VacationCompensationAttributionSimulationDto> SimulateAttributionAsync(
        IbrDbContext db,
        VacationCompensationAttributionInput input,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var employee = await db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(row => row.EmployeeId == input.EmployeeId
                                        && row.CompanyId == CompanyId,
                cancellationToken);
        if (employee is null)
            return InvalidSimulation(input, "El colaborador no pertenece a Remuneraciones.");
        var source = await db.VacationMovements.AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == input.MovementId
                                        && row.EmployeeId == input.EmployeeId,
                cancellationToken);
        if (source is null || source.State != VacationMovementState.Vigente)
            return InvalidSimulation(input, "La compensación ya no está vigente.");
        if (!IsSuspenseCompensation(source))
            return InvalidSimulation(input, "El movimiento no es una compensación vigente pendiente de atribución.");
        if (source.Days >= 0m || source.Bag != VacationMovementBag.Legales)
            return InvalidSimulation(input, "La compensación no cumple el signo o la bolsa legal esperados.");
        if (await db.VacationMovements.AsNoTracking().AnyAsync(row =>
                row.ReversalOfMovementId == source.Id && row.State == VacationMovementState.Vigente,
                cancellationToken))
            return InvalidSimulation(input, "La compensación ya tiene un reverso vigente.");
        const string targetBag = VacationMovementBag.Legales;
        if (string.IsNullOrWhiteSpace(input.Period))
            return InvalidSimulation(input, "Selecciona un período de destino.");
        if (string.IsNullOrWhiteSpace(input.Justification) || string.IsNullOrWhiteSpace(input.EvidenceReference))
            return InvalidSimulation(input, "Registra una justificación y la referencia de evidencia existente.");
        if (string.IsNullOrWhiteSpace(input.Actor))
            return InvalidSimulation(input, "No se pudo identificar al responsable de Remuneraciones.");

        var employeePeriods = await db.EmployeePeriods.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId).ToListAsync(cancellationToken);
        IReadOnlyList<VacationLaborLink> links;
        try
        {
            links = VacationLaborLinkResolver.Resolve(employee, employeePeriods);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidSimulation(input, $"No se pudo resolver el vínculo laboral: {exception.Message}");
        }
        var link = links.FirstOrDefault(row => Same(row.VinculoLaboralId, input.VinculoLaboralId));
        if (link is null)
            return InvalidSimulation(input, "El vínculo seleccionado no pertenece al historial laboral del colaborador.");
        if (!string.IsNullOrWhiteSpace(source.VinculoLaboralId)
            && !Same(source.VinculoLaboralId, link.VinculoLaboralId))
            return InvalidSimulation(input, "El vínculo elegido no coincide con el vínculo del movimiento original.");
        if (string.IsNullOrWhiteSpace(source.VinculoLaboralId))
        {
            var linkByDate = VacationLaborLinkResolver.ResolveForDate(links, source.Date);
            if (linkByDate is null || !Same(linkByDate.VinculoLaboralId, link.VinculoLaboralId))
                return InvalidSimulation(input,
                    "El movimiento no tiene vínculo y su fecha no identifica uno solo. Requiere revisión documental antes de atribuirlo.");
        }

        var target = input.Period.Trim();
        var officialPeriods = VacationPeriodResolver.Generate(
                link.HireDate, clock.PeruToday(), extraFuture: 2)
            .Select(period => period.Label)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!officialPeriods.Contains(target))
            return InvalidSimulation(input,
                "El período seleccionado no corresponde al calendario de aniversario del vínculo según el resolvedor oficial.");

        var targetCandidates = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId
                          && row.IsCurrent
                          && row.Period == target
                          && row.BagType == targetBag)
            .ToListAsync(cancellationToken);
        var targetMatches = targetCandidates.Where(row =>
        {
            if (!IsEmpty(row.VinculoLaboralId)) return Same(row.VinculoLaboralId, link.VinculoLaboralId);
            if (row.PeriodStartDate is not { } start) return false;
            var resolved = VacationLaborLinkResolver.ResolveForDate(links, start);
            return resolved is not null && Same(resolved.VinculoLaboralId, link.VinculoLaboralId);
        }).ToList();
        var targetRow = targetMatches.Count == 1 ? targetMatches[0] : null;
        if (targetRow is null)
            return InvalidSimulation(input,
                "El período no tiene una única fila vigente asociable al vínculo mediante el vínculo guardado o la fecha contractual oficial.");
        if (targetRow.MaxUseDate is not { } maxUseDate)
            return InvalidSimulation(input,
                "El período no conserva fecha máxima de goce verificable; la atribución requiere revisión documental.");
        if (source.Date > maxUseDate)
            return InvalidSimulation(input,
                "La compensación original ocurrió después del vencimiento del período legal. La regularización ordinaria se bloquea; solicita revisión documentada.");

        var c4EvidenceCandidates = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId && row.State == VacationMovementState.Vigente
                          && row.Id != source.Id && row.SourceRecordKey != null
                          && row.SourceRecordKey.StartsWith("C4Evidence:")
                          && row.Days == source.Days
                          && (row.Period == null || row.Period.Trim() == "" || row.Period == target))
            .ToListAsync(cancellationToken);
        if (input.C4EvidenceMovementId is { } selectedC4
            && !c4EvidenceCandidates.Any(row => row.Id == selectedC4))
            return InvalidSimulation(input, "La evidencia C4 seleccionada no coincide con el colaborador, importe y período elegidos.");
        if (input.C4EvidenceMovementId is { } selectedC4Id
            && await db.VacationMovements.AsNoTracking().AnyAsync(row => row.ReversalOfMovementId == selectedC4Id
                && row.State == VacationMovementState.Vigente, cancellationToken))
            return InvalidSimulation(input, "La evidencia C4 elegida ya tiene un reverso vigente.");
        if (c4EvidenceCandidates.Count > 0 && input.C4EvidenceMovementId is null)
            warnings.Add("Hay representaciones C4 del mismo importe. Selecciona la fila que la evidencia externa confirma como duplicada; no se revertirá automáticamente por coincidencia de monto.");

        var legalMovements = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId && row.State == VacationMovementState.Vigente
                          && row.Bag == VacationMovementBag.Legales && row.Period == target)
            .ToListAsync(cancellationToken);
        var laterImpact = legalMovements.Where(row => row.Date > source.Date
                && (Same(row.VinculoLaboralId, link.VinculoLaboralId)
                    || (IsEmpty(row.VinculoLaboralId)
                        && Same(VacationLaborLinkResolver.ResolveForDate(links, row.Date)?.VinculoLaboralId,
                            link.VinculoLaboralId))))
            .Sum(row => row.Days);
        var removedDuplicateImpact = input.C4EvidenceMovementId is { } duplicateId
            ? legalMovements.FirstOrDefault(row => row.Id == duplicateId)?.Days ?? 0m
            : 0m;
        var availableAtOriginalDate = targetRow.PendingBalance - laterImpact - removedDuplicateImpact;
        if (availableAtOriginalDate + Tolerance < Math.Abs(source.Days))
            return InvalidSimulation(input,
                "La evidencia contable no acredita disponibilidad legal suficiente en la fecha original. Requiere revisión documental; no se atribuirá a otra bolsa.");

        var currentLedger = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == input.EmployeeId && row.IsCurrent)
            .ToListAsync(cancellationToken);
        var globalBefore = currentLedger.Sum(row => row.PendingBalance);
        var suspenseBefore = currentLedger.Where(row => row.BagType == "Suspense")
            .Sum(row => row.SuspenseDays);
        if (suspenseBefore + Tolerance < Math.Abs(source.Days))
            warnings.Add("El saldo agregado de suspense es menor que el asiento seleccionado; se verificará el neto del movimiento dentro de la transacción.");

        var relatedPeriod = await RecommendPeriodAsync(
            db, source, link.VinculoLaboralId, targetBag, currentLedger, links, cancellationToken);
        if (relatedPeriod is { Confidence: "Alta", Period: { } highConfidencePeriod }
            && !Same(highConfidencePeriod, target))
            warnings.Add($"La evidencia vinculada sugiere {highConfidencePeriod}; revisa antes de confirmar {target}.");
        else if (relatedPeriod is { Confidence: "Media", Period: { } mediumConfidencePeriod }
                 && !Same(mediumConfidencePeriod, target))
            warnings.Add($"Una coincidencia de evidencia apunta a {mediumConfidencePeriod}; confirma el período con respaldo documental.");
        else if (relatedPeriod is null)
            warnings.Add("No hay una correspondencia contable inequívoca de período; la selección requiere validación documental humana.");

        if (Math.Abs(targetRow.PendingBalance - Math.Abs(source.Days)) < Tolerance)
            warnings.Add("La atribución consumirá el saldo completo disponible del período.");
        else if (targetRow.PendingBalance < Math.Abs(source.Days))
            warnings.Add("El saldo del período quedará negativo. La simulación conserva el total global, pero puede afectar disponibilidad por período.");

        var reservations = await VacationReservationBuilder.BuildAsync(
            db, [input.EmployeeId], clock.PeruToday(), link.VinculoLaboralId,
            excludeVacationId: null, cancellationToken: cancellationToken);
        var commitments = reservations.Sum(row => row.Days);
        if (commitments > Math.Max(0m, globalBefore))
            warnings.Add("Los compromisos de planificación ya exceden el saldo global disponible; la atribución conserva esa disponibilidad global y requiere revisión del expediente.");

        var globalAfter = globalBefore;
        var periodAfter = targetRow.PendingBalance - Math.Abs(source.Days);
        var suspenseAfter = Math.Max(0m, suspenseBefore - Math.Abs(source.Days));
        var key = SimulationFingerprint(input, employee, source, link.VinculoLaboralId,
            target, targetRow.PendingBalance, globalBefore, suspenseBefore, currentLedger,
            c4EvidenceCandidates);
        var canApply = !string.IsNullOrWhiteSpace(input.Justification)
                       && !string.IsNullOrWhiteSpace(input.EvidenceReference)
                       && (c4EvidenceCandidates.Count == 0 || input.C4EvidenceMovementId is not null)
                       && Math.Abs(globalBefore - globalAfter) <= Tolerance;
        return new VacationCompensationAttributionSimulationDto(
            canApply, input.EmployeeId, input.MovementId, source.Period, target,
            link.VinculoLaboralId, Math.Abs(source.Days), globalBefore, globalAfter,
            targetRow.PendingBalance, periodAfter, suspenseBefore, suspenseAfter,
            commitments, relatedPeriod?.Confidence ?? "Revisión humana",
            canApply
                ? "La simulación conserva el saldo global. Al confirmar se revierte el asiento suspense, se registra la atribución por período y se reproyecta solo este colaborador."
                : "La operación no es elegible para confirmar.",
            warnings,
            currentLedger.Where(row => row.BagType == targetBag
                    && (Same(row.VinculoLaboralId, link.VinculoLaboralId)
                        || (IsEmpty(row.VinculoLaboralId) && row.PeriodStartDate is { } start
                            && VacationLaborLinkResolver.ResolveForDate(links, start) is { } rowLink
                            && Same(rowLink.VinculoLaboralId, link.VinculoLaboralId))))
                .Select(row => row.Period).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToList(),
            key)
        {
            RecommendationBasis = relatedPeriod?.Reason
                ?? "No hay evidencia suficiente para distinguir los períodos elegibles; requiere revisión documental.",
            C4EvidenceMovementOptions = c4EvidenceCandidates.OrderBy(row => row.Id)
                .Select(row => new VacationC4EvidenceOptionDto(row.Id,
                    $"Movimiento #{row.Id} · {row.Period ?? "período sin identificar"} · {row.Days:0.####} días"))
                .ToList()
        };
    }

    private static async Task<PeriodRecommendation?> RecommendPeriodAsync(
        IbrDbContext db,
        VacationMovement source,
        string vinculo,
        string targetBag,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationLaborLink> links,
        CancellationToken cancellationToken)
    {
        var validPeriods = ledger.Where(row => row.BagType == targetBag
                                                && (Same(row.VinculoLaboralId, vinculo)
                                                    || (IsEmpty(row.VinculoLaboralId)
                                                        && row.PeriodStartDate is { } start
                                                        && VacationLaborLinkResolver.ResolveForDate(links, start) is { } rowLink
                                                        && Same(rowLink.VinculoLaboralId, vinculo))))
            .Select(row => row.Period).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var evidence = new List<PeriodRecommendation>();
        var direct = Normalize(source.EarningPeriodId);
        if (direct is not null && validPeriods.Contains(direct))
            evidence.Add(new PeriodRecommendation(direct, "Alta", "Período de devengo explícito en el asiento."));

        if (!string.IsNullOrWhiteSpace(source.ReferenceType) && source.ReferenceId is { } referenceId)
        {
            var siblingPeriods = await db.VacationMovements.AsNoTracking()
                .Where(row => row.EmployeeId == source.EmployeeId
                              && row.State == VacationMovementState.Vigente
                              && row.Id != source.Id
                              && row.ReferenceType == source.ReferenceType
                              && row.ReferenceId == referenceId
                              && row.VinculoLaboralId == vinculo
                              && row.Period != null && row.Period.Trim() != "")
                .Select(row => row.Period!)
                .Distinct()
                .ToListAsync(cancellationToken);
            var matched = siblingPeriods.Where(validPeriods.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            evidence.AddRange(matched.Select(period => new PeriodRecommendation(
                period, "Alta", "Movimiento relacionado por la misma referencia contable.")));
        }

        // Una fila C4Evidence:Neto es una representación de apertura, no prueba de otro descuento.
        // Solo se usa como sugerencia media si empleado, vínculo e importe identifican un período único.
        var evidencePeriods = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == source.EmployeeId
                          && row.State == VacationMovementState.Vigente
                          && row.SourceRecordKey == "C4Evidence:Neto"
                          && row.Days < 0m
                          && row.VinculoLaboralId == vinculo
                          && row.Period != null && row.Period.Trim() != ""
                          && row.Days == source.Days)
            .Select(row => row.Period!)
            .Distinct()
            .ToListAsync(cancellationToken);
        evidence.AddRange(evidencePeriods.Where(validPeriods.Contains).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(period => new PeriodRecommendation(period, "Media",
                "Una evidencia neta C4 coincide por vínculo, importe y período.")));

        // La representación transaccional de Buk es una fuente adicional cuando el conector
        // conserva los movimientos (el saldo agregado de la ficha no atribuye períodos).
        var bukPeriods = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == source.EmployeeId
                          && row.State == VacationMovementState.Vigente
                          && row.SourceSystem == VacationMovementSource.Buk
                          && (row.Type == VacationMovementType.Compensacion
                              || row.Type == VacationMovementType.Compensadas)
                          && row.Days == source.Days
                          && row.VinculoLaboralId == vinculo
                          && row.Period != null && row.Period.Trim() != "")
            .Select(row => row.Period!)
            .Distinct()
            .ToListAsync(cancellationToken);
        evidence.AddRange(bukPeriods.Where(validPeriods.Contains).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(period => new PeriodRecommendation(period, "Media",
                "Un movimiento de compensación de Buk coincide por vínculo, importe y período.")));

        var supported = evidence.GroupBy(item => item.Period, StringComparer.OrdinalIgnoreCase).ToList();
        if (supported.Count != 1) return null;
        var singlePeriod = supported[0].ToList();
        var confidence = singlePeriod.Any(item => item.Confidence == "Alta") ? "Alta" : "Media";
        return new PeriodRecommendation(singlePeriod[0].Period, confidence,
            string.Join(" ", singlePeriod.Select(item => item.Reason).Distinct(StringComparer.Ordinal)));
    }

    private static VacationManagementFindingDto IndicatorExceptionFinding(
        IndicatorCaptureException exception,
        string employeeName,
        string? documentNumber,
        string? areaName) =>
        new(
            $"IND:{exception.CaptureId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "0"}:{exception.EmployeeId}:{exception.NeedKey ?? exception.ExceptionId.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            exception.EmployeeId,
            employeeName,
            documentNumber,
            areaName,
            "Necesidad vacacional indeterminada",
            "Crítica",
            "Baja",
            "En revisión",
            "Captura de Indicadores publicada como provisional",
            $"{exception.Motivo}. Tipo: {exception.TipoExcepcion}. " +
            (exception.DiasConocidos is { } days
                ? $"Días conocidos: {days:0.####}; no se imputan al denominador determinado."
                : "Días indeterminados: no se asigna cero ni se excluye del universo."),
            "Revisar vínculo, período, bolsa y evidencia en el expediente; regularizar para generar una nueva evaluación auditable.",
            exception.EarningPeriodId ?? exception.Periodo,
            exception.DiasConocidos,
            AffectsPlanning: false);

    private static List<VacationManagementFindingDto> BuildFindings(
        EmployeeSummary employee,
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<AcuerdoCompra> purchases,
        IReadOnlyList<ConvenioAcumulacion> accumulations,
        IReadOnlyDictionary<int, List<AssignmentSource>> assignmentsByMovement,
        IReadOnlyList<EmployeePeriod> employeePeriods)
    {
        var result = new List<VacationManagementFindingDto>();
        var reversed = movements.Where(row => row.State == VacationMovementState.Vigente
                                                && row.ReversalOfMovementId is not null)
            .Select(row => row.ReversalOfMovementId!.Value).ToHashSet();
        var active = movements.Where(row => row.State == VacationMovementState.Vigente
                                             && row.ReversalOfMovementId is null
                                             && !reversed.Contains(row.Id)).ToList();
        var purchaseMovementByReference = active.Where(IsPurchaseMovement)
            .Where(row => row.ReferenceId is not null)
            .Select(row => (ReferenceId: row.ReferenceId!.Value, Period: Normalize(row.Period)?.ToUpperInvariant() ?? string.Empty))
            .ToHashSet();
        var purchaseMovementById = active.Where(IsPurchaseMovement)
            .Select(row => (row.Id, Period: Normalize(row.Period)?.ToUpperInvariant() ?? string.Empty))
            .ToHashSet();
        var purchaseIds = purchases.Select(row => row.Id).ToHashSet();
        var purchaseMovementIds = purchases.Where(row => row.MovementId is not null)
            .Select(row => row.MovementId!.Value).ToHashSet();
        IReadOnlyList<VacationLaborLink> links;
        try
        {
            links = VacationLaborLinkResolver.Resolve(
                employee.EmployeeId, employee.HireDate, employee.TerminationDate,
                employeePeriods.Where(row => row.EmployeeId == employee.EmployeeId));
        }
        catch (InvalidOperationException)
        {
            links = [];
        }

        foreach (var movement in active)
        {
            if (IsSuspenseCompensation(movement))
            {
                var inferredLink = IsEmpty(movement.VinculoLaboralId) && links.Count > 0
                    ? VacationLaborLinkResolver.ResolveForDate(links, movement.Date)?.VinculoLaboralId
                    : movement.VinculoLaboralId;
                var recommendation = FindPeriodRecommendation(movement, ledger, active, inferredLink, links);
                result.Add(Finding(employee, movement.Id.ToString(), "Compensación sin atribución",
                    "Alta", recommendation?.Confidence ?? "Alta", "Pendiente", "Compensación pendiente de período",
                    $"Movimiento #{movement.Id}: {Math.Abs(movement.Days):0.####} días permanecen en suspense. " +
                    "El asiento conserva el descuento global, pero no reduce ningún período.",
                    recommendation is null
                        ? "Revisar la evidencia documental y elegir el período contractual correcto. La recomendación requiere confirmación humana."
                        : $"Revisar {recommendation.Period}: {recommendation.Reason} Confirmar con evidencia documental.",
                    recommendation?.Period, Math.Abs(movement.Days), affectsPlanning: true, movement.Id));
            }

            if (string.IsNullOrWhiteSpace(movement.VinculoLaboralId))
            {
                var validAllocations = assignmentsByMovement.GetValueOrDefault(movement.Id, [])
                    .Where(row => IsValidAssignment(row, links)
                                  && (IsEmpty(movement.VinculoLaboralId)
                                      || Same(movement.VinculoLaboralId, row.VinculoLaboralId)))
                    .ToList();
                var assignmentCovered = IsGoce(movement)
                                        && Math.Abs(validAllocations.Sum(row => row.Days)
                                                    - Math.Abs(movement.Days)) <= Tolerance;
                if (!assignmentCovered)
                {
                var link = links.Count > 0 ? VacationLaborLinkResolver.ResolveForDate(links, movement.Date) : null;
                result.Add(Finding(employee, $"VINC:{movement.Id}", "Vínculo sin identificar",
                    link is null ? "Media" : "Baja", link is null ? "Baja" : "Media", "Pendiente",
                    "Movimiento sin vínculo laboral", link is null
                        ? $"Movimiento #{movement.Id}: no hay un vínculo único que contenga la fecha {movement.Date:dd/MM/yyyy}."
                        : $"Movimiento #{movement.Id}: la fecha cae en {link.VinculoLaboralId}, pero el asiento no conserva ese vínculo.",
                    "Contrastar fecha, período y expediente laboral. No asignar al vínculo vigente solo por ser el actual.",
                    Normalize(movement.Period), Math.Abs(movement.Days), affectsPlanning: false, movement.Id));
                }
            }

            if (string.IsNullOrWhiteSpace(movement.PostingKey)
                && (movement.SourceSystem == VacationMovementSource.Ibr
                    || movement.Type is VacationMovementType.Compensacion or VacationMovementType.Compensadas
                    or VacationMovementType.Goce or VacationMovementType.Devengo))
            {
                result.Add(Finding(employee, $"KEY:{movement.Id}", "Trazabilidad incompleta",
                    "Baja", "Baja", "Observación", "Movimiento sin clave de origen",
                    $"Movimiento #{movement.Id} no tiene PostingKey. Puede pertenecer al conjunto histórico previo a la idempotencia V2.",
                    "Verificar sus referencias y representaciones. No completar claves de forma masiva ni considerar que exista un doble asiento.",
                    Normalize(movement.Period), Math.Abs(movement.Days), affectsPlanning: false, movement.Id));
            }

            if (IsGoce(movement) && IsEmpty(movement.Period) && IsEmpty(movement.EarningPeriodId))
            {
                var validAssignments = assignmentsByMovement.GetValueOrDefault(movement.Id, [])
                    .Where(row => IsValidAssignment(row, links)
                                  && (IsEmpty(movement.VinculoLaboralId)
                                      || Same(movement.VinculoLaboralId, row.VinculoLaboralId)))
                    .ToList();
                var assignedDays = validAssignments.Sum(row => row.Days);
                if (Math.Abs(assignedDays - Math.Abs(movement.Days)) > Tolerance)
                {
                    var hasAny = assignmentsByMovement.ContainsKey(movement.Id);
                    result.Add(Finding(employee, $"GOCE:{movement.Id}", "Goce sin asignación válida",
                        "Alta", "Media", "Pendiente", "Solicitud sin atribución completa",
                        $"Movimiento #{movement.Id}: no hay desglose que cubra {Math.Abs(movement.Days):0.####} días " +
                        $"(asignado válido: {assignedDays:0.####}).", hasAny
                            ? "Revisar las asignaciones y el movimiento original antes de atribuir el goce."
                            : "Revisar solicitud Buk, fechas efectivas y asignación legal; no inferir la bolsa por saldo actual.",
                        null, Math.Abs(movement.Days), affectsPlanning: true, movement.Id));
                }
            }

            if (movement.Type == VacationMovementType.Ajuste
                && (movement.SourceSystem is VacationMovementSource.Opening or VacationMovementSource.Historico
                    || movement.SourceRecordKey?.StartsWith("C4", StringComparison.OrdinalIgnoreCase) == true
                    || movement.SourceRecordKey?.StartsWith("Opening:", StringComparison.OrdinalIgnoreCase) == true)
                && IsEmpty(movement.Period)
                && movement.SourceRecordKey != "C4Evidence:Neto")
            {
                var assignment = assignmentsByMovement.GetValueOrDefault(movement.Id, [])
                    .Where(row => IsValidAssignment(row, links)).ToList();
                var assignmentCovers = assignment.Count > 0
                                       && Math.Abs(assignment.Sum(row => row.Days)
                                                   - Math.Abs(movement.Days)) <= Tolerance;
                if (!assignmentCovers)
                {
                    var resolvedLink = IsEmpty(movement.VinculoLaboralId) && links.Count > 0
                        ? VacationLaborLinkResolver.ResolveForDate(links, movement.Date)?.VinculoLaboralId
                        : movement.VinculoLaboralId;
                    var recommendation = FindPeriodRecommendation(movement, ledger, active, resolvedLink, links);
                    result.Add(Finding(employee, $"C4PER:{movement.Id}", "Ajuste histórico sin período explícito",
                        recommendation?.Confidence == "Alta" ? "Media" : "Baja",
                        recommendation?.Confidence ?? "Baja", "Pendiente", "Ajuste C4 requiere conciliación",
                        $"Movimiento #{movement.Id}: Periodo={DisplayPeriod(movement.Period)}; " +
                        $"EarningPeriodId={DisplayPeriod(movement.EarningPeriodId)}; " +
                        $"VinculoLaboralId={DisplayPeriod(movement.VinculoLaboralId)}.",
                        recommendation is null
                            ? "Contrastar referencia contable, vínculo resuelto por fecha y evidencia histórica. No contabilizar una representación C4 como un segundo movimiento."
                            : $"Revisar {recommendation.Period}: {recommendation.Reason} La coincidencia es una recomendación, no autorización de contabilización.",
                        recommendation?.Period, Math.Abs(movement.Days), affectsPlanning: false, movement.Id));
                }
            }

            var period = Normalize(movement.Period);
            var earning = Normalize(movement.EarningPeriodId);
            if (movement.Type == VacationMovementType.Compensacion && period is not null
                && earning is not null && !Same(period, earning))
            {
                result.Add(Finding(employee, $"PER:{movement.Id}", "Período contable inconsistente",
                    "Media", "Media", "Pendiente", "Período de imputación y devengo distintos",
                    $"Movimiento #{movement.Id}: Periodo={period}; EarningPeriodId={earning}.",
                    "Contrastar acuerdo, vínculo, período de origen y referencias. No cambiar el período automáticamente.",
                    period, Math.Abs(movement.Days), affectsPlanning: true, movement.Id));
            }

            if (IsPurchaseMovement(movement)
                && !(movement.ReferenceId is { } referenceId && purchaseIds.Contains(referenceId)
                     || purchaseMovementIds.Contains(movement.Id)))
            {
                result.Add(Finding(employee, $"COMPRA:{movement.Id}", "Compra contable sin acuerdo identificable",
                    "Media", "Media", "Pendiente", "Compensación sin acuerdo vinculado",
                    $"Movimiento #{movement.Id} registra {Math.Abs(movement.Days):0.####} días, sin acuerdo relacionado por ID o referencia.",
                    "Revisar si el movimiento ya está representado en otra evidencia histórica. Si corresponde a una compra, vincular el acuerdo existente sin crear otro descuento.",
                    period, Math.Abs(movement.Days), affectsPlanning: false, movement.Id));
            }
        }

        foreach (var purchase in purchases)
        {
            var correctlyHistorical = purchase.EsHistorico
                                     && purchase.EstadoContable == EstadoContableHistorico.YaContabilizado;
            if (correctlyHistorical) continue;
            var purchasePeriod = Normalize(purchase.PeriodoComprado)?.ToUpperInvariant() ?? string.Empty;
            var accountedByReference = purchaseMovementByReference.Contains((purchase.Id, purchasePeriod))
                || (purchase.MovementId is { } movementId
                    && purchaseMovementById.Contains((movementId, purchasePeriod)));
            if ((purchase.EstadoContable == EstadoContableHistorico.PendienteAplicacion
                 || (!purchase.EsHistorico && purchase.DocumentoFirmado && purchase.Estado != "Anulado"))
                && !accountedByReference)
            {
                result.Add(Finding(employee, $"ACUERDO:{purchase.Id}", "Compra pendiente de regularización contable",
                    "Alta", "Alta", "Pendiente", "Acuerdo sin movimiento asociado",
                    $"Acuerdo #{purchase.Id}: {purchase.DiasComprados:0.####} días en {purchase.PeriodoComprado}; no se encontró asiento enlazado.",
                    "Simular el impacto y confirmar solo después de verificar que la compra no esté contabilizada en otra representación.",
                    purchase.PeriodoComprado, purchase.DiasComprados, affectsPlanning: true));
            }
        }

        foreach (var agreement in purchases.Where(row => row.EsHistorico
                                                          && row.EstadoContable != EstadoContableHistorico.YaContabilizado))
        {
            result.Add(Finding(employee, $"HCOMP:{agreement.Id}", "Estado histórico de compra incompleto",
                "Media", "Media", "Pendiente", "Compra histórica requiere revisión",
                $"Acuerdo histórico #{agreement.Id} tiene estado contable {agreement.EstadoContable ?? "vacío"}.",
                "Contrastar SourceRecordKey, referencias contables y su representación en C4 antes de completar su estado.",
                agreement.PeriodoComprado, agreement.DiasComprados, false));
        }

        foreach (var convention in accumulations.Where(row => row.EsHistorico
                                                               && row.EstadoContable != EstadoContableHistorico.SinImpacto))
        {
            result.Add(Finding(employee, $"HCONV:{convention.Id}", "Estado histórico de acumulación incompleto",
                "Media", "Media", "Pendiente", "Convenio histórico requiere revisión",
                $"Convenio histórico #{convention.Id} tiene estado contable {convention.EstadoContable ?? "vacío"}.",
                "Verificar evidencia documental y manténlo sin impacto contable si su naturaleza es solo documental.",
                convention.PeriodoAcumulado, convention.DiasAcumulados, false));
        }

        return result;
    }

    private static VacationManagementFindingDto Finding(
        EmployeeSummary employee,
        string suffix,
        string type,
        string severity,
        string confidence,
        string status,
        string title,
        string detail,
        string recommendation,
        string? period,
        decimal? days,
        bool affectsPlanning,
        int? movementId = null) =>
        new($"{employee.EmployeeId}:{suffix}", employee.EmployeeId, employee.Name,
            employee.DocumentNumber, employee.AreaName, type, severity, confidence,
            ClassifyFindingStatus(type, status), title, detail, recommendation, period, days,
            AffectsPlanning: false, MovementId: movementId)
        {
            RelatedMovementIds = movementId is { } id ? [id] : []
        };

    private static string ClassifyFindingStatus(string type, string originalStatus) => type switch
    {
        "Trazabilidad incompleta" => "En revisión",
        "Compensación sin atribución" or "Goce sin asignación válida"
            or "Compra pendiente de regularización contable"
            or "Diferencia de derecho adquirido" or "Diferencia de truncas devengadas" => "Requiere acción",
        "Bloqueo operativo confirmado" => "Bloqueante",
        "Vínculo sin identificar" or "Ajuste histórico sin período explícito"
            or "Período contable inconsistente" or "Compra contable sin acuerdo identificable"
            or "Estado histórico de compra incompleto" or "Estado histórico de acumulación incompleto"
            or "Necesidad vacacional indeterminada" => "En revisión",
        _ => originalStatus == "Pendiente" ? "En revisión" : originalStatus
    };

    private static VacationManagementFindingDto OperationalBlockFinding(EmployeeSummary employee) => new(
        $"BLOQUEO:{employee.EmployeeId}", employee.EmployeeId, employee.Name, employee.DocumentNumber,
        employee.AreaName, "Bloqueo operativo confirmado", "Crítica", "Alta", "Bloqueante",
        "El lector oficial no confirma disponibilidad para planificar",
        "OfficialV2PlanningLedgerReader marcó al colaborador como bloqueado. Revisar evidencia, identidad laboral, confianza y proyección del Ledger.",
        "Abrir el expediente y corregir la causa sustentada antes de planificar. No ajustar el saldo para eliminar el bloqueo.",
        null, null, AffectsPlanning: true);

    private static VacationManagementFindingDto MarkHistoricalObservation(VacationManagementFindingDto finding) =>
        finding with
        {
            Status = "Observación",
            AffectsPlanning = false,
            Detail = $"Expediente histórico de colaborador inactivo; fuera de la cola operativa. {finding.Detail}"
        };

    private static List<VacationManagementFindingDto> GroupRepresentedOperations(
        IReadOnlyList<VacationManagementFindingDto> findings,
        IReadOnlyList<VacationMovement> movements)
    {
        var movementById = movements.ToDictionary(row => row.Id);
        var groups = new Dictionary<string, List<VacationManagementFindingDto>>(StringComparer.Ordinal);
        foreach (var finding in findings)
        {
            if (finding.MovementId is not { } movementId || !movementById.TryGetValue(movementId, out var movement))
            {
                groups[$"finding:{finding.Id}"] = [finding];
                continue;
            }

            var operationKey = !string.IsNullOrWhiteSpace(movement.ReferenceType) && movement.ReferenceId is { } referenceId
                ? $"ref:{movement.ReferenceType}:{referenceId}"
                : !string.IsNullOrWhiteSpace(movement.PostingKey)
                    ? $"posting:{movement.PostingKey}"
                    : !string.IsNullOrWhiteSpace(movement.SourceRecordKey)
                        ? $"source:{movement.SourceSystem}:{movement.SourceRecordKey}"
                        : $"movement:{movement.Id}";
            var key = $"{finding.EmployeeId}|{finding.Type}|{finding.Status}|{finding.Period}|{finding.Days}|{operationKey}";
            if (!groups.TryGetValue(key, out var related)) groups[key] = related = [];
            related.Add(finding);
        }

        return groups.Values.SelectMany(group =>
        {
            if (group.Count == 1) return group;
            var first = group.OrderBy(row => row.MovementId).First();
            var movementIds = group.Select(row => row.MovementId!.Value).Distinct().Order().ToArray();
            return [first with
            {
                Id = $"{first.EmployeeId}:OP:{string.Join('-', movementIds)}:{first.Type}",
                Detail = $"Representación consolidada de los movimientos {string.Join(", ", movementIds.Select(id => $"#{id}"))}. {first.Detail}",
                RelatedMovementIds = movementIds
            }];
        }).ToList();
    }

    private static List<VacationManagementFindingDto> BuildTruncasFindings(
        EmployeeSummary employee,
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<BukVacationEvidence> bukRows,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        IReadOnlyList<EmployeePeriod> employeePeriods,
        DateOnly today)
    {
        if (employee.HireDate is not { } hireDate || hireDate > today) return [];
        var anchor = VacationPeriodResolver.ResolveAnchor(hireDate, employeePeriods);
        if (anchor is null) return [];
        var current = VacationPeriodResolver.Generate(anchor.Value, today, extraFuture: 0).LastOrDefault();
        if (current is null) return [];

        var proportional = bukRows.Where(row => row.IsProportional
                && row.PeriodStartDate >= hireDate && row.PeriodStartDate <= today
                && PeriodLabel(row.PeriodStartDate) == current.Label)
            .ToList();
        if (proportional.Count == 0) return [];

        var consolidated = bukRows.Any(row => !row.IsProportional && !row.Compensated && row.EarnedDays > 0m
            && PeriodLabel(row.PeriodStartDate) == current.Label
            && BukDefinitionBag.Of(row.VacationDefinitionId, row.IsProportional,
                row.VacationDefinitionId is { } id ? definitions.GetValueOrDefault(id) : null) != BukDefinitionBag.Vencidas);
        if (consolidated) return [];

        var expected = decimal.Round(proportional.Sum(row => row.EarnedDays), 4, MidpointRounding.AwayFromZero);
        var link = CesesClaves.VinculoLaboralId(employee.EmployeeId, hireDate);
        var recognized = VacationBukTruncasPosting.Compute(movements, link, current.Label, expected,
            includeNullVinculo: false);
        if (Math.Abs(recognized.Delta) <= 0.00005m) return [];

        // No declarar error contable comparando dos cortes diferentes. Una publicación de
        // truncas posterior al espejo demuestra que C3 quedó atrás; la sincronización siguiente
        // debe actualizar el espejo (la ruta sin tracking ya lo hace). Hasta entonces el delta
        // no es comparable y no se eleva a incidencia.
        var bukCutoff = proportional.Max(row => row.SyncedAt);
        var ledgerCutoff = movements.Where(movement =>
                (Same(movement.Period, current.Label) || Same(movement.EarningPeriodId, current.Label))
                && Same(movement.VinculoLaboralId, link)
                && VacationTruncasRecognition.IsRecognizedTrunca(movement))
            .Select(movement => (DateTime?)movement.CreatedAt)
            .Max();
        if (ledgerCutoff is { } laterCutoff && laterCutoff > bukCutoff) return [];

        var confidence = proportional.All(row => row.EarnedAt is not null) ? "Alta" : "Media";
        return [Finding(employee, $"TRUNCA:{current.Label}", "Diferencia de truncas devengadas",
            "Advertencia", confidence, "Requiere acción", "Truncas Buk distintas de las reconocidas en Ledger",
            $"Período {current.Label}: earned_vacations informa {expected:0.####} truncas y la regla oficial reconoce {recognized.Recognized:0.####}; delta {recognized.Delta:0.####}.",
            "Validar el feed proporcional vigente y los movimientos reconocidos. No usar vacations_available ni ajustar el saldo agregado.",
            current.Label, recognized.Delta, affectsPlanning: false)];
    }

    private static string PeriodLabel(DateOnly start) => $"{start.Year}-{start.Year + 1}";

    private static IReadOnlyList<BukLegalPeriodGroup> ResolveBukLegalRights(
        EmployeeSummary employee,
        IReadOnlyList<BukVacationEvidence> rows,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        IReadOnlyList<EmployeePeriod> employeePeriods)
    {
        var links = ResolveLinks(employee, employeePeriods);
        if (links.Count == 0) return [];

        var resolved = new List<(VacationLaborLink Link, VacationLaborPeriod Period, decimal Days)>();
        var unresolved = new List<(BukVacationEvidence Row, string Reason)>();
        foreach (var row in rows)
        {
            if (!VacationBukPeriodResolver.IsAnnualLegal(row.VacationDefinitionId,
                    row.IsProportional, row.Compensated, row.EarnedDays, definitions))
                continue;
            var matches = VacationBukPeriodResolver.FindMatches(
                row.PeriodStartDate, row.PeriodEndDate, links);
            if (matches.Count != 1)
            {
                if (matches.Count == 0 && VacationBukPeriodResolver.IsHistoricalPriorWindow(
                        row.PeriodStartDate, row.PeriodEndDate, links))
                    continue;
                unresolved.Add((row, matches.Count == 0
                    ? "fecha inicial/final fuera de la ventana contractual oficial"
                    : "más de un vínculo/período coincide con la evidencia"));
                continue;
            }
            resolved.Add((matches[0].Link, matches[0].Period, row.EarnedDays));
        }

        var groups = resolved.GroupBy(item => (item.Link.VinculoLaboralId, item.Period.Label))
            .Select(group => new BukLegalPeriodGroup(group.First().Link,
                group.First().Period, group.Sum(item => item.Days), group.Count(),
                group.First().Period.Start, group.First().Period.End, null))
            .OrderBy(group => group.Period?.Start ?? group.EvidenceStart)
            .ToList();
        groups.AddRange(unresolved.GroupBy(item => (item.Row.PeriodStartDate, item.Row.PeriodEndDate, item.Reason))
            .Select(group => new BukLegalPeriodGroup(null, null, group.Sum(item => item.Row.EarnedDays),
                group.Count(), group.Key.PeriodStartDate, group.Key.PeriodEndDate, group.Key.Reason)));
        return groups;
    }

    private static bool IsOperationallyEligible(string? status, DateOnly? hireDate, DateOnly today) =>
        string.Equals(status, "activo", StringComparison.OrdinalIgnoreCase)
        && (hireDate is null || hireDate.Value <= today);

    private static OfficialEmployeeBalances GetOfficialEmployeeBalances(
        int employeeId,
        PlanningLedgerSnapshot snapshot)
    {
        var rows = snapshot.Rows.Where(row => row.EmployeeId == employeeId
                                              && !string.Equals(row.BagType, "Suspense", StringComparison.OrdinalIgnoreCase)
                                              && !string.IsNullOrWhiteSpace(row.VinculoLaboralId)).ToList();
        var holds = snapshot.Holds.Where(row => row.EmployeeId == employeeId).ToList();
        var reserved = rows.Sum(row => row.ReservasAprobadas) + holds.Sum(row => row.ReservasSinAsignar);
        var suspense = snapshot.SuspenseByEmployee.GetValueOrDefault(employeeId);
        var available = rows.Sum(row => Math.Max(0m, row.PendingBalance - row.ReservasAprobadas))
                        - holds.Sum(row => row.ReservasSinAsignar)
                        - suspense;
        return new OfficialEmployeeBalances(reserved, suspense,
            snapshot.BlockedEmployees.Contains(employeeId) ? null : available);
    }

    private static PeriodRecommendation? FindPeriodRecommendation(
        VacationMovement source,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> movements,
        string? resolvedVinculo = null,
        IReadOnlyList<VacationLaborLink>? links = null)
    {
        var eligible = ledger.Where(row => row.BagType is VacationLedgerCategory.Legales or VacationLedgerCategory.LegalesVencidas
                                            && (Same(row.VinculoLaboralId, resolvedVinculo ?? source.VinculoLaboralId)
                                                || (IsEmpty(row.VinculoLaboralId)
                                                    && row.PeriodStartDate is { } start
                                                    && links is not null
                                                    && Same(VacationLaborLinkResolver.ResolveForDate(links, start)?.VinculoLaboralId,
                                                        resolvedVinculo ?? source.VinculoLaboralId))))
            .Select(row => row.Period).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var earning = Normalize(source.EarningPeriodId);
        if (earning is not null && eligible.Contains(earning))
            return new PeriodRecommendation(earning, "Alta", "EarningPeriodId coincide con un período legal vigente del mismo vínculo.");
        var sibling = movements.Where(row => row.Id != source.Id
                                              && row.State == VacationMovementState.Vigente
                                              && row.ReferenceType == source.ReferenceType
                                              && row.ReferenceId == source.ReferenceId
                                              && source.ReferenceId is not null
                                              && Same(row.VinculoLaboralId, resolvedVinculo ?? source.VinculoLaboralId))
            .Select(row => Normalize(row.Period)).Where(period => period is not null && eligible.Contains(period))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (sibling.Count == 1)
            return new PeriodRecommendation(sibling[0]!, "Alta", "Movimiento hermano comparte referencia y vínculo.");

        var openingEvidence = movements.Where(row => row.Id != source.Id
                && row.SourceRecordKey == "C4Evidence:Neto"
                && row.Days < 0m && row.Days == source.Days
                && Same(row.VinculoLaboralId, resolvedVinculo ?? source.VinculoLaboralId))
            .Select(row => Normalize(row.Period))
            .Where(period => period is not null && eligible.Contains(period))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return openingEvidence.Count == 1
            ? new PeriodRecommendation(openingEvidence[0]!, "Media",
                "Evidencia neta C4 coincide por vínculo, importe y período; es una recomendación, no un segundo descuento.")
            : null;
    }

    private async Task<IReadOnlyList<EmployeePeriod>> LoadEmployeePeriodsAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];
        return await db.EmployeePeriods.AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId)).ToListAsync(cancellationToken);
    }

    private static IReadOnlyList<VacationLaborLink> ResolveLinks(
        EmployeeSummary employee,
        IReadOnlyList<EmployeePeriod> periods)
    {
        try
        {
            return VacationLaborLinkResolver.Resolve(employee.EmployeeId, employee.HireDate,
                employee.TerminationDate, periods);
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    private static VacationCompensationAttributionSimulationDto InvalidSimulation(
        VacationCompensationAttributionInput input,
        string detail) => new(false, input.EmployeeId, input.MovementId, null,
            input.Period?.Trim() ?? string.Empty, input.VinculoLaboralId?.Trim() ?? string.Empty,
            0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, "Baja", detail, [detail], [], string.Empty);

    private static bool IsSuspenseCompensation(VacationMovement movement) =>
        movement.State == VacationMovementState.Vigente
        && movement.ReversalOfMovementId is null
        && (movement.Type is VacationMovementType.Compensacion or VacationMovementType.Compensadas)
        && movement.Days < 0m
        && IsEmpty(movement.Period);

    private static bool IsC4Evidence(VacationMovement movement) =>
        movement.SourceRecordKey?.StartsWith("C4Evidence:", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsGoce(VacationMovement movement) =>
        movement.Type == VacationMovementType.Goce
        || movement.ReferenceType == VacationMovementReference.Solicitud;

    private static bool IsPurchaseMovement(VacationMovement movement) =>
        (movement.Type is VacationMovementType.Compensacion or VacationMovementType.Compensadas)
        && movement.Days < 0m
        && (movement.ReferenceType == "Compra" || movement.ReferenceType == "AcuerdoCompra");

    private static bool HasMatchingPurchase(VacationMovement movement, IReadOnlyList<AcuerdoCompra> purchases) =>
        purchases.Any(purchase => purchase.Id == movement.ReferenceId
                                  || purchase.MovementId == movement.Id);

    private static bool IsValidAssignment(AssignmentSource row) =>
        row.Days > 0m && !IsEmpty(row.Period) && !IsEmpty(row.EarningPeriodId)
        && !IsEmpty(row.VinculoLaboralId) && row.IdentityComplete;

    private static bool IsValidAssignment(
        AssignmentSource row,
        IReadOnlyList<VacationLaborLink> links) =>
        IsValidAssignment(row) && links.Any(link => Same(link.VinculoLaboralId, row.VinculoLaboralId));

    private static string PersistableConfidence(string confidence) => confidence switch
    {
        "Revisión humana" => "Baja",
        "Alta" or "Media" or "Baja" => confidence,
        _ => "Baja"
    };

    private static bool IsEmpty(string? value) => string.IsNullOrWhiteSpace(value);
    private static string DisplayPeriod(string? value) => Normalize(value) ?? "ausente";
    private static string? Normalize(string? value) => IsEmpty(value) ? null : value!.Trim();
    private static bool Same(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static int SeverityRank(string severity) => severity switch
    {
        "Crítica" => 5,
        "Alta" => 4,
        "Media" => 3,
        "Baja" => 2,
        "Informativa" => 1,
        _ => 0
    };

    private static string SimulationFingerprint(
        VacationCompensationAttributionInput input,
        Employee employee,
        VacationMovement source,
        string link,
        string period,
        decimal periodBalance,
        decimal global,
        decimal suspense,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationMovement> c4EvidenceCandidates)
    {
        var normalized = string.Join('|', input.EmployeeId, input.MovementId,
            input.Period?.Trim(), input.VinculoLaboralId?.Trim(), input.Justification?.Trim(),
            input.EvidenceReference?.Trim(), input.Actor?.Trim(), input.PurchaseAgreementId,
            input.CreateHistoricalPurchaseAgreement, input.C4EvidenceMovementId,
            source.Days.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            source.Period?.Trim(), source.EarningPeriodId?.Trim(), source.VinculoLaboralId?.Trim(),
            source.Date.DayNumber, source.PostingKey, source.SourceHash, source.CreatedAt.Ticks,
            employee.HireDate?.DayNumber, link, period, periodBalance.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            global.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            suspense.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            string.Join(';', c4EvidenceCandidates.OrderBy(row => row.Id).Select(row => string.Join(':',
                row.Id, row.Period, row.EarningPeriodId, row.VinculoLaboralId,
                row.Days.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                row.PostingKey, row.SourceRecordKey, row.SourceHash, row.CreatedAt.Ticks))),
            string.Join(';', ledger.OrderBy(row => row.Period).ThenBy(row => row.BagType)
                .Select(row => string.Join(':', row.Period, row.BagType, row.VinculoLaboralId,
                    row.EarningPeriodId, row.PeriodStartDate, row.PeriodEndDate,
                    row.EarnedDays.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    row.TakenDays.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    row.CompensatedDays.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    row.PendingBalance.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    row.ReservasAprobadas.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    row.SuspenseDays.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    row.Confidence))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static void ValidateInput(VacationCompensationAttributionInput input)
    {
        if (input.EmployeeId <= 0 || input.MovementId <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "Indica un colaborador y movimiento válidos.");
        if (string.IsNullOrWhiteSpace(input.Period)
            || string.IsNullOrWhiteSpace(input.VinculoLaboralId)
            || string.IsNullOrWhiteSpace(input.Justification)
            || string.IsNullOrWhiteSpace(input.EvidenceReference)
            || string.IsNullOrWhiteSpace(input.Actor)
            || string.IsNullOrWhiteSpace(input.SimulationKey))
            throw new InvalidOperationException("La operación requiere período, vínculo, justificación, evidencia, responsable y simulación vigente.");
        if (input.Justification.Trim().Length > 500 || input.EvidenceReference.Trim().Length > 500)
            throw new InvalidOperationException("La justificación y la referencia de evidencia admiten hasta 500 caracteres.");
    }

    private static void ValidateRightAdjustmentInput(VacationRightAdjustmentInput input, bool requireSimulationKey)
    {
        if (input.EmployeeId <= 0 || input.TargetEarnedDays < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Indica un colaborador y derechos objetivo no negativos.");
        if (string.IsNullOrWhiteSpace(input.Period) || string.IsNullOrWhiteSpace(input.VinculoLaboralId)
            || string.IsNullOrWhiteSpace(input.EarningPeriodId) || string.IsNullOrWhiteSpace(input.EvidenceReference)
            || string.IsNullOrWhiteSpace(input.Justification) || string.IsNullOrWhiteSpace(input.Actor)
            || (requireSimulationKey && string.IsNullOrWhiteSpace(input.SimulationKey)))
            throw new InvalidOperationException("La operación exige período, identidad laboral, evidencia, justificación y responsable.");
        if (input.EvidenceReference.Trim().Length > 500 || input.Justification.Trim().Length > 500
            || input.Period.Trim().Length > 20 || input.VinculoLaboralId.Trim().Length > 100
            || input.EarningPeriodId.Trim().Length > 100)
            throw new InvalidOperationException("Uno de los datos supera el máximo admitido.");
        _ = ParsePeriodStartYear(input.Period);
    }

    /// <summary>
    /// Agrupa el resultado oficial por identidad de vínculo y período. Los importes operativos salen
    /// de VacationLedgerAccounts; este método solo arma la vista y clasifica su estado.
    /// </summary>
    private static IReadOnlyList<VacationManagementFunctionalPeriodDto> BuildFunctionalPeriods(
        IReadOnlyList<VacationLedgerAccountRow> officialAccounts,
        IReadOnlyList<VacationManagementPeriodDto> ledgerRows,
        IReadOnlyList<VacationManagementRequestDto> requests,
        IReadOnlyList<VacationManagementAgreementDto> purchases,
        IReadOnlyList<VacationManagementAgreementDto> accumulations,
        IReadOnlyList<VacationManagementMovementDto> movements,
        DateOnly today)
    {
        var hasOfficialAccounts = officialAccounts.Count > 0;
        var rows = hasOfficialAccounts
            ? officialAccounts
            : ledgerRows.Where(row => !string.IsNullOrWhiteSpace(row.Period)
                                      && !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
                                      && !string.Equals(row.Bag, "Suspense", StringComparison.OrdinalIgnoreCase)
                                      && (row.Earned != 0m || row.Taken != 0m || row.Compensated != 0m
                                          || row.Expired != 0m || row.Truncated != 0m || row.Accumulated != 0m
                                          || row.Reserved != 0m || row.Balance != 0m))
                .Select(row => new VacationLedgerAccountRow(
                    0, row.VinculoLaboralId, row.Period, row.Bag, row.Earned, row.Truncated,
                    row.Taken, row.Compensated, row.Expired, row.Balance, row.Reserved,
                    0m, row.Suspense, row.Accumulated) { EsOperativa = true })
                .ToList();

        return rows
            .Where(row => row.EsOperativa && !string.IsNullOrWhiteSpace(row.VinculoLaboralId)
                          && !string.IsNullOrWhiteSpace(row.Period)
                          && !string.Equals(row.BagType, "Suspense", StringComparison.OrdinalIgnoreCase))
            .GroupBy(row => (Link: row.VinculoLaboralId!.Trim(), row.Period))
            .Select(group =>
            {
                var details = ledgerRows.Where(row => SamePeriod(row.Period, group.Key.Period)
                    && string.Equals(row.VinculoLaboralId, group.Key.Link, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(row.Bag, "Suspense", StringComparison.OrdinalIgnoreCase)).ToList();
                var starts = details.Select(row => row.Start).Where(date => date.HasValue).Distinct().ToList();
                var ends = details.Select(row => row.End).Where(date => date.HasValue).Distinct().ToList();
                var start = starts.FirstOrDefault();
                var end = ends.FirstOrDefault();
                var maxUse = details.Select(row => row.MaxUseDate).Where(date => date.HasValue)
                    .OrderByDescending(date => date).FirstOrDefault();
                var acquired = group.Sum(row => row.DerechosGenerados);
                var generated = group.Sum(row => row.TruncasGeneradas);
                var used = group.Sum(row => row.GoceEfectivo);
                var pending = group.Sum(row => row.SaldoPendiente);
                var protectedAccumulation = group.Sum(row => row.DiasAcumulados);
                var reserved = group.Sum(row => row.ReservasAprobadas);
                var available = group.Sum(row => row.SaldoDisponible);
                var operations = movements.Where(row => SamePeriod(row.Period, group.Key.Period)
                    && string.Equals(row.VinculoLaboralId, group.Key.Link, StringComparison.OrdinalIgnoreCase)).ToList();
                var operationIds = operations.Select(row => row.Id).ToHashSet();
                var periodPurchases = purchases.Where(row => (row.MovementId is { } id && operationIds.Contains(id)
                    || operations.Any(operation => operation.ReferenceId == row.Id
                        && operation.ReferenceType is "Compra" or "AcuerdoCompra"))
                    && SamePeriod(row.Period, group.Key.Period)
                    && !string.Equals(row.AccountingStatus, EstadoContableHistorico.Revertido, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var periodAccumulations = accumulations.Where(row =>
                    ((row.MovementId is { } id && operationIds.Contains(id))
                     || operations.Any(operation => operation.ReferenceId == row.Id
                         && operation.ReferenceType is "Convenio" or "AcuerdoConvenio"))
                    && SamePeriod(row.Period, group.Key.Period)).ToList();
                var linkedRequestIds = operations.Where(row => string.Equals(row.ReferenceType,
                        VacationMovementReference.Solicitud, StringComparison.OrdinalIgnoreCase)
                    && row.ReferenceId.HasValue).Select(row => row.ReferenceId!.Value).ToHashSet();
                var periodRequests = requests.Where(request => linkedRequestIds.Contains(request.VacationId)
                    || request.Assignments.Any(assignment => SamePeriod(assignment.Period ?? assignment.EarningPeriodId,
                        group.Key.Period) && string.Equals(assignment.VinculoLaboralId, group.Key.Link,
                        StringComparison.OrdinalIgnoreCase))).ToList();
                var status = starts.Count > 1 || ends.Count > 1
                    ? "En revisión"
                    : FunctionalPeriodStatus(start, end, maxUse, acquired, pending, today);

                return new VacationManagementFunctionalPeriodDto(
                    group.Key.Period, group.Key.Link, start, end, maxUse, acquired, generated,
                    used, periodPurchases.Sum(row => row.Days), protectedAccumulation, pending,
                    reserved, hasOfficialAccounts ? available : null, status, details)
                {
                    Requests = periodRequests,
                    Purchases = periodPurchases,
                    Accumulations = periodAccumulations,
                    Operations = operations,
                };
            })
            .OrderBy(row => row.Start)
            .ThenBy(row => row.VinculoLaboralId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Period, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string FunctionalPeriodStatus(
        DateOnly? start, DateOnly? end, DateOnly? maxUse, decimal acquired, decimal pending, DateOnly today)
    {
        if (pending < 0m) return "En revisión";
        if (start <= today && end >= today && acquired == 0m) return "En formación";
        if (pending == 0m) return "Consumido";
        if (maxUse < today) return "Vencido";
        return "Vigente";
    }

    private static int ParsePeriodStartYear(string period)
    {
        var parts = period.Trim().Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var year)
            || !int.TryParse(parts[1], out var endYear) || endYear != year + 1)
            throw new InvalidOperationException("El período debe tener formato AAAA-AAAA con años consecutivos.");
        return year;
    }

    private static string BukEvidenceFingerprint(IEnumerable<BukEarnedEvidence> rows) => string.Join(';',
        rows.OrderBy(row => row.Id).Select(row => $"{row.Id}:{row.VacationDefinitionId}:{row.IsProportional}:{row.PeriodStartDate:yyyy-MM-dd}:{row.PeriodEndDate:yyyy-MM-dd}:{row.EarnedDays:0.####}:{row.Compensated}:{row.SyncedAt.Ticks}"));

    private static bool SamePeriod(string? left, string right) =>
        string.Equals(left?.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task<bool> IsCauseResolvedAsync(
        IbrDbContext db,
        int movementId,
        CancellationToken cancellationToken)
    {
        var source = await db.VacationMovements.AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == movementId, cancellationToken);
        if (source is null) return false;
        var reversal = await db.VacationMovements.AsNoTracking()
            .AnyAsync(row => row.ReversalOfMovementId == movementId
                             && row.PostingKey == ReversalPostingKey(movementId)
                             && row.State == VacationMovementState.Vigente
                             && row.Days == -source.Days,
                cancellationToken);
        var attributed = await db.VacationMovements.AsNoTracking()
            .AnyAsync(row => row.PostingKey == AttributionPostingKey(movementId)
                             && row.State == VacationMovementState.Vigente
                             && row.EmployeeId == source.EmployeeId
                             && row.Period != null && row.Period.Trim() != ""
                             && row.EarningPeriodId != null && row.EarningPeriodId.Trim() != ""
                             && row.VinculoLaboralId != null && row.VinculoLaboralId.Trim() != ""
                             && row.ReferenceId == source.Id
                             && (row.Bag == VacationMovementBag.Legales
                                 || row.Bag == VacationMovementBag.LegalesVencidas)
                             && row.Days == source.Days,
                cancellationToken);
        return reversal && attributed;
    }

    private static string ReversalPostingKey(int movementId) => $"Remuneraciones:AtribucionSuspense:Reverso:{movementId}";
    private static string AttributionPostingKey(int movementId) => $"Remuneraciones:AtribucionSuspense:{movementId}";

    private async Task AcquireAttributionLockAsync(
        IbrDbContext db,
        int employeeId,
        int movementId,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer()) return;
        var resource = $"Remuneraciones:Vacaciones:Atribucion:{employeeId}:{movementId}";
        var connection = db.Database.GetDbConnection();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("La atribución requiere una transacción activa.");
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DECLARE @result INT; EXEC @result = sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=30000; SELECT @result;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.Value = resource;
        command.Parameters.Add(parameter);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is null || result == DBNull.Value || Convert.ToInt32(result) < 0)
            throw new InvalidOperationException("La cuenta está siendo actualizada por otra operación. Simula nuevamente.");
    }

    private static string BuildAuditDetail(
        VacationCompensationAttributionInput input,
        VacationMovement source,
        VacationCompensationAttributionSimulationDto simulation)
    {
        var text = $"Atribución de compensación suspense #{source.Id}; reverso {ReversalPostingKey(source.Id)}; " +
                   $"período {input.Period.Trim()}; vínculo {input.VinculoLaboralId.Trim()}; " +
                   $"saldo global {simulation.GlobalBefore:0.####}→{simulation.GlobalAfter:0.####}; " +
                   $"saldo período {simulation.PeriodBefore:0.####}→{simulation.PeriodAfter:0.####}; " +
                   $"evidencia: {input.EvidenceReference.Trim()}; motivo: {input.Justification.Trim()}";
        return text.Length <= 2000 ? text : text[..2000];
    }

    private sealed record EmployeeSummary(
        int EmployeeId,
        string Name,
        string? DocumentNumber,
        int? AreaId,
        string? AreaName,
        string? Department,
        string? Status,
        DateOnly? HireDate,
        DateOnly? TerminationDate,
        decimal? BukBalance,
        decimal? BukLegalBalance,
        decimal? BukExpiredBalance,
        DateTime? BukObservedAt);

    private sealed record DashboardSourceSnapshot(
        IReadOnlyList<EmployeeSummary> Employees,
        IReadOnlyList<VacationManagementFindingDto> Findings,
        IReadOnlyList<VacationManagementFindingDto> Resolved);

    private sealed record AssignmentSource(
        int VacationId,
        int MovementId,
        string Bag,
        string? Period,
        string? EarningPeriodId,
        string? VinculoLaboralId,
        decimal Days,
        bool IdentityComplete);

    private sealed record RequestSource(
        int VacationId,
        DateOnly StartDate,
        DateOnly EndDate,
        string Status,
        decimal CalendarDays,
        decimal WorkingDays,
        string EstadoMapeo);

    private sealed record PeriodRecommendation(string Period, string Confidence, string Reason);
    private sealed record BukLegalPeriodGroup(VacationLaborLink? Link, VacationLaborPeriod? Period,
        decimal Days, int EvidenceRows, DateOnly EvidenceStart, DateOnly? EvidenceEnd, string? ResolutionIssue);
    private sealed record BukEarnedEvidence(int Id, int? VacationDefinitionId, bool IsProportional,
        decimal EarnedDays, DateOnly PeriodStartDate, DateOnly? PeriodEndDate, bool Compensated, DateTime SyncedAt);
    private sealed record BukVacationEvidence(int EmployeeId, int Id, int? VacationDefinitionId,
        bool IsProportional, DateOnly PeriodStartDate, DateOnly? PeriodEndDate, DateOnly? EarnedAt, decimal EarnedDays,
        bool Compensated, DateTime SyncedAt);
    private sealed record OfficialEmployeeBalances(decimal ReservedDays, decimal SuspenseBalance,
        decimal? AvailableAfterReservations);

    private static string DiagnosticDatabaseName(IbrDbContext db)
    {
        try
        {
            return db.Database.GetDbConnection().Database;
        }
        catch
        {
            return "desconocida";
        }
    }

    private static string DiagnosticDataSource(IbrDbContext db)
    {
        try
        {
            return db.Database.GetDbConnection().DataSource;
        }
        catch
        {
            return "desconocido";
        }
    }
}









