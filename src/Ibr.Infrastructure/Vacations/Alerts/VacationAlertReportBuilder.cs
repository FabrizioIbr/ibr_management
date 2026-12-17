using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.ManagementGoals;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Construye el informe inicial del día 15 desde el Ledger V2 vigente. No escribe nada: la
/// generación oficial y el simulador comparten este mismo cálculo.
/// </summary>
internal sealed class VacationAlertReportBuilder(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IPortalAccessService portalAccess,
    IPlanningLedgerReader ledgerReader,
    IExpiredDaysPolicyService policyService,
    IVacationManagementGoalCalculator? goalCalculator = null,
    IOptions<VacationAlertsOptions>? alertOptions = null,
    IOptions<PlanificacionControlOptions>? planningControlOptions = null)
{
    private const int CompanyId = 2;

    public async Task<VacationAlertReportBuildResult> BuildAsync(
        DateOnly periodo,
        int? onlyApproverEmployeeId,
        CancellationToken cancellationToken = default) =>
        await BuildAsync(
            periodo,
            onlyApproverEmployeeId is { } approverId ? [approverId] : null,
            cancellationToken);

    public async Task<VacationAlertReportBuildResult> BuildAsync(
        DateOnly periodo,
        IReadOnlyCollection<int>? onlyApproverEmployeeIds,
        CancellationToken cancellationToken = default,
        VacationManagementGoalRateVersion? scenarioRate = null,
        bool generateEmail = true,
        bool generateAttachments = true)
    {
        var asOf = clock.PeruToday();
        var period = VacationAlertCalendar.PeriodoDe(periodo);
        var reportDate = VacationAlertCalendar.FechaInforme(period);
        var planningDeadline = VacationAlertCalendar.FechaLimitePlanificacion(period);
        var registryDeadline = VacationAlertCalendar.FechaLimiteRegistroBuk(period);
        var adaptationStart = alertOptions?.Value.AdaptationPeriodStart ?? VacationAlertsOptions.DefaultAdaptationPeriodStart;
        var adaptationEnd = alertOptions?.Value.AdaptationPeriodEnd ?? VacationAlertsOptions.DefaultAdaptationPeriodEnd;
        var adaptationActive = asOf >= adaptationStart && asOf <= adaptationEnd;
        var firstMonth = new DateOnly(asOf.Year, asOf.Month, 1);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(db, cancellationToken);
        var eligibleEmployees = directory.Employees
            .Where(employee => employee.HireDate is null || employee.HireDate <= asOf)
            .ToList();
        var eligibleEmployeeIds = eligibleEmployees.Select(employee => employee.EmployeeId).ToHashSet();
        var employeeIds = eligibleEmployeeIds.ToArray();
        var annualEntitlements = await LoadAnnualEntitlementsAsync(db, eligibleEmployees, asOf, cancellationToken);
        var configuredPercentage = alertOptions?.Value.ManagementGoalPercentage;
        var configuredRate = configuredPercentage is >= 0m and <= 100m
            ? new VacationManagementGoalRateVersion($"config-{configuredPercentage:0.##}", reportDate, configuredPercentage.Value / 100m)
            : null;
        var officialRate = scenarioRate ?? configuredRate;

        var ledger = await ledgerReader.LoadAsync(db, employeeIds, asOf, cancellationToken);
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => employeeIds.Contains(plan.EmployeeId)
                           && plan.DeletedAt == null
                           && plan.FechaFinPropuesta >= firstMonth)
            .ToListAsync(cancellationToken);
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId)
                              && request.VacationId > 0
                              && request.EndDate >= firstMonth)
            .ToListAsync(cancellationToken);

        var cycleEnd = IndicatorCycleCalendar.FinHorizonte(period);
        var officialCycleSnapshots = await db.IndicatorSnapshots
            .AsNoTracking()
            .Where(snapshot => snapshot.Anio == period.Year
                              && snapshot.Mes == period.Month
                              && snapshot.CicloHito == "apertura"
                              && snapshot.VersionCalculo == 2
                              && employeeIds.Contains(snapshot.EmployeeId))
            .ToListAsync(cancellationToken);
        var officialNeedsByEmployee = officialCycleSnapshots
            .GroupBy(snapshot => snapshot.EmployeeId)
            .ToDictionary(group => group.Key, group => group
                .OrderByDescending(snapshot => snapshot.CapturaVersion)
                .ThenByDescending(snapshot => snapshot.SnapshotId)
                .First());

        var plansByEmployee = plans
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationPlan>)group.ToList());
        var requestsByEmployee = requests
            .GroupBy(request => request.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationRequest>)group.ToList());
        var effectiveGoce = await VacationEffectiveAssignments.LoadAsync(
            db, employeeIds, cancellationToken, goceOnly: true);
        var effectiveGoceByEmployee = effectiveGoce
            .GroupBy(item => item.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationEffectiveAssignmentRow>)group.ToList());
        var ledgerPostedGoceRequestIds = effectiveGoce
            .Where(item => item.MovementDate <= asOf)
            .GroupBy(item => (item.EmployeeId, item.VacationId))
            .Where(group => requestsByEmployee.GetValueOrDefault(group.Key.EmployeeId, [])
                .FirstOrDefault(request => request.VacationId == group.Key.VacationId) is { } request
                && group.Sum(item => item.Days) >= request.CalendarDays)
            .GroupBy(group => group.Key.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlySet<int>)group.Select(item => item.Key.VacationId).ToHashSet());
        var ledgerByEmployee = ledger.Rows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());
        var coverageByEmployee = new Dictionary<int, PlanningCoverageResult>();

        var policy = policyService.GetForMonth(asOf);
        var candidates = new List<EmployeeCandidate>();
        var risksByEmployee = new Dictionary<int, VacationAlertEmployeeRisk>();
        var reportableEmployeeIds = new HashSet<int>();
        var unresolved = new List<VacationAlertUnresolved>();
        var blocked = new List<VacationAlertBlockedReport>();
        var blockedByApprover = new Dictionary<int, List<VacationAlertBlockedReport>>();

        foreach (var employee in eligibleEmployees)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var isBlocked = ledger.BlockedEmployees.Contains(employee.EmployeeId);
            var employeePlans = plansByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [];
            var employeeRequests = requestsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [];
            var preliminaryRisk = VacationAlertRiskCalculator.Calculate(
                employee.EmployeeId,
                ledgerByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                employeePlans,
                employeeRequests,
                asOf,
                policy,
                isBlocked);
            var coverage = PlanningCoverageBuilder.Build(new PlanningCoverageInput(
                employee.EmployeeId,
                asOf,
                preliminaryRisk.DiasRiesgo,
                PlanningCoverageReader.MapPlans(employeePlans),
                PlanningCoverageReader.MapRequests(employeeRequests),
                HistoricalRegularizationStart: planningControlOptions?.Value.FechaInicioControlPlanificacion
                    ?? PlanificacionControlOptions.DefaultStart));
            coverage = ExcludeLedgerPostedGoceCoverage(
                coverage,
                ledgerPostedGoceRequestIds.GetValueOrDefault(employee.EmployeeId)
                    ?? (IReadOnlySet<int>)new HashSet<int>());
            coverageByEmployee[employee.EmployeeId] = coverage;
            var risk = VacationAlertRiskCalculator.Calculate(
                employee.EmployeeId,
                ledgerByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                employeePlans,
                employeeRequests,
                asOf,
                policy,
                isBlocked,
                coverage);
            risksByEmployee[employee.EmployeeId] = risk;

            if (risk.LedgerBloqueado)
            {
                var blockedReport = new VacationAlertBlockedReport(
                    employee.EmployeeId,
                    employee.FullName,
                    "Ledger bloqueado: la apertura oficial requiere revisión antes de emitir un informe definitivo.");
                blocked.Add(blockedReport);
                var approverForBlocked = await ResolveApproverAsync(
                    employee.BossId, directory, cancellationToken, eligibleEmployeeIds);
                if (approverForBlocked is not null)
                {
                    if (!blockedByApprover.TryGetValue(approverForBlocked.EmployeeId, out var list))
                    {
                        list = [];
                        blockedByApprover[approverForBlocked.EmployeeId] = list;
                    }
                    list.Add(blockedReport);
                }
                continue;
            }

            var hasOfficialQuarterNeed = officialNeedsByEmployee.TryGetValue(employee.EmployeeId, out var quarterSnapshot)
                && (quarterSnapshot.DiasNecesarios > 0m || quarterSnapshot.DiasNecesariosOperativoCarry > 0m);
            var hasPendingAction = HasPendingManagerAction(employee.EmployeeId, employeePlans, employeeRequests, asOf);
            if (!risk.TieneRiesgo && !hasOfficialQuarterNeed && !hasPendingAction) continue;
            reportableEmployeeIds.Add(employee.EmployeeId);

            var approver = await ResolveApproverAsync(employee.BossId, directory, cancellationToken, eligibleEmployeeIds);
            if (approver is null)
            {
                unresolved.Add(new VacationAlertUnresolved(
                    employee.EmployeeId,
                    employee.FullName,
                    risk.DiasRiesgo,
                    0m,
                    "Sin jefe activo con cuenta y acceso al portal de vacaciones."));
                continue;
            }

            candidates.Add(new EmployeeCandidate(employee, approver, risk));
        }

        var approvers = new List<VacationAlertApproverReport>();
        var requestedApproverIds = onlyApproverEmployeeIds?.ToHashSet();
        foreach (var group in candidates.GroupBy(candidate => candidate.Approver.EmployeeId))
        {
            if (requestedApproverIds is not null && !requestedApproverIds.Contains(group.Key)) continue;
            var approver = group.First().Approver;
            var scopedEmployeeIds = GetScopeEmployeeIds(approver.EmployeeId, directory);
            var collaborators = directory.Employees
                .Where(employee => scopedEmployeeIds.Contains(employee.EmployeeId)
                                   && reportableEmployeeIds.Contains(employee.EmployeeId)
                                   && risksByEmployee.ContainsKey(employee.EmployeeId))
                .Select(employee =>
                {
                    var isPersonal = employee.EmployeeId == approver.EmployeeId;
                    var isDirect = !isPersonal && employee.BossId == approver.EmployeeId;
                    return new VacationAlertEmployeeReport(
                        employee.EmployeeId,
                        employee.FullName,
                        employee.Email,
                        employee.BossId,
                        employee.BossId is { } bossId ? directory.EmployeesById.GetValueOrDefault(bossId)?.FullName : null,
                        risksByEmployee[employee.EmployeeId])
                    {
                        Seccion = isPersonal ? "Tu situación vacacional" : isDirect ? "Tu equipo directo" : "Equipos bajo tu supervisión",
                        ResponsableDirectoNombre = employee.BossId is { } directBossId
                            ? directory.EmployeesById.GetValueOrDefault(directBossId)?.FullName
                            : null,
                        NecesidadTrimestral = officialNeedsByEmployee.TryGetValue(employee.EmployeeId, out var official)
                            ? new VacationAlertQuarterlyNeed(
                                official.DiasNecesarios,
                                official.DiasNecesariosVencidos,
                                official.DiasNecesariosPorVencer,
                                ResolveOfficialCoverage(official),
                                official.DiasPlanificados,
                                official.DiasRegistrados,
                                official.DiasEjecutados,
                                official.DiasNecesariosOperativoCarry,
                                period,
                                cycleEnd,
                                official.EsProvisional)
                            : null,
                        Acciones = BuildActions(
                            plansByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                            requestsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                            asOf,
                            coverageByEmployee[employee.EmployeeId],
                            effectiveGoceByEmployee.GetValueOrDefault(employee.EmployeeId) ?? []),
                    };
                })
                .OrderBy(item => ScopeRank(item.Seccion))
                .ThenBy(item => VacationAlertRiskClass.Rank(item.Risk.Clasificacion))
                .ThenByDescending(item => item.Risk.DiasRiesgo)
                .ThenBy(item => item.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var blockedForApprover = blockedByApprover.GetValueOrDefault(approver.EmployeeId) ?? [];
            var manager = await ResolveGerenteAsync(approver.EmployeeId, directory, cancellationToken);
            var goal = BuildManagementGoal(
                approver.EmployeeId, period, reportDate, planningDeadline, officialRate,
                scopedEmployeeIds, directory, annualEntitlements, risksByEmployee, coverageByEmployee);
            var managedCoverage = goal.Result?.Coverage
                .Where(item => item.DaysWithinPlanningHorizon > 0m)
                .Select(item => new VacationAlertCoverageReport(
                    item.EmployeeId,
                    directory.EmployeesById.GetValueOrDefault(item.EmployeeId)?.FullName ?? $"Colaborador {item.EmployeeId}",
                    item.StartDate,
                    item.EndDate,
                    item.DaysWithinPlanningHorizon))
                .ToList() ?? [];
            var riskTotal = collaborators.Sum(item => item.Risk.DiasRiesgo);
            var plannedTotal = collaborators.Sum(item => item.Risk.DiasPlanificadosValidos);
            var registeredTotal = collaborators.Sum(item => item.Risk.DiasRegistradosBuk);
            var approvedTotal = collaborators.Sum(item => item.Risk.DiasAprobadosBuk);
            var coverageTotal = collaborators.Sum(item => item.Risk.CoberturaUnica);

            var (subject, body) = generateEmail
                ? VacationAlertEmailBuilder.Build(
                    approver.FullName, period, reportDate, planningDeadline, registryDeadline,
                    collaborators, blockedForApprover, riskTotal, plannedTotal, registeredTotal,
                    approvedTotal, coverageTotal, esPrueba: false, testRecipient: null,
                    portalUrl: alertOptions?.Value.PortalUrl ?? string.Empty, managementGoal: goal.Result,
                    adaptationPeriodActive: adaptationActive, adaptationPeriodEnd: adaptationEnd,
                    generatedAt: asOf, managedCoverage: managedCoverage, includeActionDetails: true)
                : (string.Empty, string.Empty);

            var report = new VacationAlertApproverReport(
                approver.EmployeeId,
                approver.FullName,
                approver.Email,
                manager?.EmployeeId,
                manager?.FullName,
                period,
                reportDate,
                planningDeadline,
                registryDeadline,
                riskTotal,
                plannedTotal,
                registeredTotal,
                approvedTotal,
                coverageTotal,
                collaborators,
                blockedForApprover,
                subject,
                body)
            {
                ObjetivoGestion = goal.Result,
                ObjetivoGestionNoDisponible = goal.UnavailableReason,
                CoberturaGestionada = managedCoverage,
                PeriodoAdaptacionActivo = adaptationActive,
                FechaFinAdaptacion = adaptationEnd
            };
            if (generateAttachments)
            {
                var logo = VacationAlertPdfBuilder.LoadLogo();
                var assistant = VacationAlertPdfBuilder.LoadAssistant();
                var pdf = VacationAlertPdfBuilder.Build(report, asOf, logo, assistant);
                var storedHtml = VacationAlertPdfPayloadCodec.Embed(body, pdf, logo, assistant);
                report = report with { CuerpoHtml = storedHtml };
            }
            approvers.Add(report);
        }

        if (onlyApproverEmployeeIds is not null)
        {
            var selectedApprovers = onlyApproverEmployeeIds.ToHashSet();
            approvers = approvers.Where(report => selectedApprovers.Contains(report.AprobadorEmployeeId)).ToList();
        }

        return new VacationAlertReportBuildResult(
            period,
            reportDate,
            planningDeadline,
            registryDeadline,
            approvers.OrderBy(report => report.AprobadorNombre, StringComparer.CurrentCultureIgnoreCase).ToList(),
            unresolved,
            blocked.OrderBy(item => item.FullName, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    public Task<VacationAlertReportBuildResult> BuildScenarioAsync(
        DateOnly periodo,
        int approverEmployeeId,
        decimal percentage,
        CancellationToken cancellationToken = default)
    {
        if (percentage is < 0m or > 100m) throw new ArgumentOutOfRangeException(nameof(percentage));
        var reportDate = VacationAlertCalendar.FechaInforme(VacationAlertCalendar.PeriodoDe(periodo));
        return BuildAsync(periodo, [approverEmployeeId], cancellationToken,
            new VacationManagementGoalRateVersion($"preview-{percentage:0.00}-{reportDate:yyyyMM}", reportDate, percentage / 100m));
    }

    public async Task<IReadOnlyList<VacationAlertSimulationApproverDto>> GetApproversAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(db, cancellationToken);
        var today = clock.PeruToday();
        var eligibleEmployees = directory.Employees
            .Where(employee => employee.HireDate is null || employee.HireDate <= today)
            .ToList();
        var eligibleIds = eligibleEmployees.Select(employee => employee.EmployeeId).ToHashSet();
        var approvers = new Dictionary<int, VacationAlertSimulationApproverDto>();

        foreach (var employee in eligibleEmployees)
        {
            var approver = await ResolveApproverAsync(employee.BossId, directory, cancellationToken, eligibleIds);
            if (approver is null) continue;
            approvers[approver.EmployeeId] = new VacationAlertSimulationApproverDto(
                approver.EmployeeId,
                approver.FullName,
                approver.Email);
        }

        return approvers.Values
            .OrderBy(item => item.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private async Task<Directory> LoadDirectoryAsync(IbrDbContext db, CancellationToken cancellationToken)
    {
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == CompanyId && employee.Status == "activo")
            .Select(employee => new EmployeeRow(
                employee.EmployeeId,
                employee.FullName,
                employee.Email,
                employee.BossIdMap ?? employee.BossId,
                employee.HireDate,
                employee.DiasVacacionesAnuales,
                employee.Departamento))
            .ToListAsync(cancellationToken);

        var appUsers = await db.AppUsers
            .AsNoTracking()
            .Where(user => user.IsActive == true
                           && user.EmployeeId != null
                           && !string.IsNullOrWhiteSpace(user.EmailCorporativo))
            .Select(user => new AppUserRow(user.UserId, user.EmployeeId!.Value, user.EmailCorporativo!))
            .ToListAsync(cancellationToken);

        var appUsersByEmployee = appUsers
            .GroupBy(user => user.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<AppUserRow>)group.OrderBy(user => user.UserId).ToList());

        return new Directory(
            employees,
            employees.ToDictionary(employee => employee.EmployeeId),
            appUsersByEmployee,
            new Dictionary<int, bool>());
    }

    private static decimal ResolveOfficialCoverage(IndicatorSnapshot snapshot)
    {
        var fromRemaining = snapshot.DiasNecesarios - snapshot.SaldoDisponible;
        var legacyFloor = Math.Max(snapshot.DiasPlanificados, snapshot.DiasRegistrados);
        return Math.Clamp(Math.Max(fromRemaining, legacyFloor), 0m, snapshot.DiasNecesarios);
    }

    private static async Task<IReadOnlyDictionary<int, decimal?>> LoadAnnualEntitlementsAsync(
        IbrDbContext db,
        IReadOnlyList<EmployeeRow> employees,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        if (employees.Count == 0) return new Dictionary<int, decimal?>();
        var ids = employees.Select(employee => employee.EmployeeId).ToArray();
        var evidence = await db.PeriodosApiBuk.AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId)).ToListAsync(cancellationToken);
        var definitions = await db.VacationDefinitions.AsNoTracking()
            .ToDictionaryAsync(row => row.DefinitionId, cancellationToken);
        var employeePeriods = await db.EmployeePeriods.AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId)).ToListAsync(cancellationToken);
        var evidenceByEmployee = evidence.ToLookup(row => row.EmployeeId);
        var closedPeriodsByEmployee = employeePeriods.ToLookup(row => row.EmployeeId);
        return employees.ToDictionary(employee => employee.EmployeeId, employee =>
        {
            var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, closedPeriodsByEmployee[employee.EmployeeId]);
            var resolution = VacationPolicyResolver.ResolveCurrent(
                evidenceByEmployee[employee.EmployeeId], definitions, asOf, anchor, employee.AnnualVacationDays);
            return resolution.IsConfirmed ? resolution.NominalAnnualDays : null;
        });
    }

    private (VacationManagementGoalResult? Result, string? UnavailableReason) BuildManagementGoal(
        int approverEmployeeId,
        DateOnly period,
        DateOnly reportDate,
        DateOnly planningDeadline,
        VacationManagementGoalRateVersion? rate,
        IReadOnlySet<int> scopedEmployeeIds,
        Directory directory,
        IReadOnlyDictionary<int, decimal?> annualEntitlements,
        IReadOnlyDictionary<int, VacationAlertEmployeeRisk> risks,
        IReadOnlyDictionary<int, PlanningCoverageResult> coverageByEmployee)
    {
        if (rate is null)
            return (null, "Configura un porcentaje oficial vigente para incluir el objetivo en comunicaciones oficiales.");
        var scope = directory.Employees.Where(employee => scopedEmployeeIds.Contains(employee.EmployeeId)
            && annualEntitlements.ContainsKey(employee.EmployeeId)).ToList();
        if (scope.Count == 0 || scope.Any(employee => annualEntitlements.GetValueOrDefault(employee.EmployeeId) is null))
            return (null, "El derecho anual de una o más personas del alcance no está confirmado; revisa la política antes de calcular el objetivo.");

        var monthStart = new DateOnly(period.Year, period.Month, 1);
        var planningEnd = monthStart.AddMonths(3).AddDays(-1);
        var eligible = scope.Select(employee => new VacationManagementEligibleEmployee(
            employee.EmployeeId, annualEntitlements[employee.EmployeeId]!.Value, true)).ToList();
        var needs = new List<VacationManagementPriorityNeed>();
        var additionalRights = new List<VacationManagementAdditionalRight>();
        var coverage = new List<VacationManagementCoverage>();
        var allocations = new List<VacationManagementPriorityAllocation>();

        foreach (var employee in scope)
        {
            var risk = risks.GetValueOrDefault(employee.EmployeeId);
            if (risk is null || risk.LedgerBloqueado) continue;
            var periods = risk.Periodos;
            var needKeys = new Dictionary<string, string>(StringComparer.Ordinal);
            var fifoSlices = new List<FifoSlice>();
            foreach (var slice in periods)
            {
                var always = slice.Clasificacion is VacationAlertRiskClass.Regularizacion or VacationAlertRiskClass.Acumulado;
                var due = slice.VenceEl ?? reportDate;
                var key = $"{employee.EmployeeId}:{slice.LedgerId}:{slice.Clasificacion}:{slice.Periodo}:{slice.Bolsa}:{slice.VinculoLaboralId}:{slice.EarningPeriodId}";
                var link = slice.VinculoLaboralId ?? $"EMP:{employee.EmployeeId}";
                needs.Add(new VacationManagementPriorityNeed(key, employee.EmployeeId, link,
                    slice.EarningPeriodId ?? slice.Periodo, due, slice.Dias, always, employee.FullName,
                    slice.Periodo, slice.Bolsa));
                if (!always && due > monthStart.AddMonths(5).AddDays(-1))
                    additionalRights.Add(new VacationManagementAdditionalRight(
                        key, employee.EmployeeId, employee.FullName, link,
                        slice.EarningPeriodId ?? slice.Periodo, slice.VenceEl, slice.Dias, FractionationEligible: true));
                var fifo = new FifoSlice(slice.Dias, slice.VenceEl, always, always, slice.Periodo,
                    slice.Bolsa, slice.LedgerId, slice.VinculoLaboralId, slice.EarningPeriodId,
                    slice.Clasificacion == VacationAlertRiskClass.Acumulado);
                fifoSlices.Add(fifo);
                needKeys[fifo.ToString() ?? key] = key;
            }

            var sourceCoverage = coverageByEmployee.GetValueOrDefault(employee.EmployeeId)?.CoverageItems ?? [];
            if (sourceCoverage.Any(item => item.Days != item.EndDate.DayNumber - item.StartDate.DayNumber + 1m))
                return (null, "Una planificación tiene una duración distinta a sus fechas; verifica el detalle antes de calcular el objetivo.");
            var normalized = NormalizeGoalCoverage(employee.EmployeeId, sourceCoverage, monthStart, planningEnd);
            var pool = FifoPool.Create(fifoSlices);
            foreach (var item in normalized)
            {
                coverage.Add(item.Coverage);
                var allocation = pool.Allocate(item.Coverage.StartDate, item.Coverage.EndDate);
                foreach (var entry in allocation.Trace)
                {
                    var source = entry.Slice;
                    var key = needKeys.GetValueOrDefault(source.ToString() ?? string.Empty);
                    if (key is not null && (source.AlwaysRisk || source.Expiration <= monthStart.AddMonths(5).AddDays(-1)))
                        allocations.Add(new VacationManagementPriorityAllocation(key, item.Coverage.CoverageKey, entry.Days));
                }
            }
        }

        try
        {
            return ((goalCalculator ?? new VacationManagementGoalCalculator()).Calculate(new VacationManagementGoalInput(
                reportDate, VacationManagementGoalWindow.RollingQuarter, rate, eligible, needs, coverage, allocations, additionalRights)), null);
        }
        catch (ArgumentException)
        {
            return (null, "No se pudo verificar la cobertura única del objetivo. Revisa los planes y solicitudes vigentes.");
        }
    }

    private static IReadOnlyList<NormalizedGoalCoverage> NormalizeGoalCoverage(
        int employeeId,
        IReadOnlyList<PlanningCoverageItem> items,
        DateOnly planningStart,
        DateOnly planningEnd)
    {
        var result = new List<NormalizedGoalCoverage>();
        var assignedDates = new HashSet<DateOnly>();
        foreach (var item in items.OrderBy(item => item.StartDate).ThenBy(item => item.EndDate).ThenBy(item => item.PlanId))
        {
            var ranges = new List<(DateOnly Start, DateOnly End)>();
            DateOnly? rangeStart = null;
            DateOnly? previous = null;
            for (var day = item.StartDate; day <= item.EndDate; day = day.AddDays(1))
            {
                if (assignedDates.Add(day))
                {
                    if (rangeStart is null) rangeStart = day;
                    previous = day;
                }
                else if (rangeStart is { } start && previous is { } end)
                {
                    ranges.Add((start, end));
                    rangeStart = null;
                    previous = null;
                }
            }
            if (rangeStart is { } remainingStart && previous is { } remainingEnd)
                ranges.Add((remainingStart, remainingEnd));

            var segment = 0;
            foreach (var range in ranges)
            {
                var days = range.End.DayNumber - range.Start.DayNumber + 1m;
                var withinStart = range.Start > planningStart ? range.Start : planningStart;
                var withinEnd = range.End < planningEnd ? range.End : planningEnd;
                var within = withinEnd < withinStart ? 0m : withinEnd.DayNumber - withinStart.DayNumber + 1m;
                var status = string.Equals(item.RequestStatus, "approved", StringComparison.OrdinalIgnoreCase)
                    ? VacationManagementCoverageStage.Approved
                    : item.RequestStatus is null ? VacationManagementCoverageStage.Planned : VacationManagementCoverageStage.BukPending;
                var key = $"{employeeId}:PLAN:{item.PlanId ?? -1}:REQUEST:{item.RequestId ?? -1}:R{segment++}";
                result.Add(new NormalizedGoalCoverage(new VacationManagementCoverage(
                    key, employeeId, range.Start, range.End, days, within, status)));
            }
        }
        return result;
    }

    private static PlanningCoverageResult ExcludeLedgerPostedGoceCoverage(
        PlanningCoverageResult coverage,
        IReadOnlySet<int> postedGoceRequestIds)
    {
        if (postedGoceRequestIds.Count == 0) return coverage;
        var items = coverage.CoverageItems
            .Where(item => item.RequestId is not { } requestId || !postedGoceRequestIds.Contains(requestId))
            .ToList();
        var localDays = items.Where(item => item.Kind == PlanningCoverageKind.Local).Sum(item => item.Days);
        var conciliatedDays = items.Where(item => item.Kind == PlanningCoverageKind.Conciliated).Sum(item => item.Days);
        var totalDays = localDays + conciliatedDays;
        return coverage with
        {
            CoverageItems = items,
            LocalUnconciliatedDays = localDays,
            ConciliatedBukDays = conciliatedDays,
            TotalPlanningCoverageDays = totalDays,
            PendingPlanningDays = Math.Max(0m, coverage.TargetDays - totalDays)
        };
    }

    private static int ScopeRank(string section) => section switch
    {
        "Tu situación vacacional" => 0,
        "Tu equipo directo" => 1,
        _ => 2
    };

    private static IReadOnlyList<VacationAlertActionItem> BuildActions(
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        DateOnly asOf,
        PlanningCoverageResult coverage,
        IReadOnlyList<VacationEffectiveAssignmentRow> effectiveGoce)
    {
        var linkedRequestIds = coverage.ConciliatedPlans
            .Where(plan => plan.RequestId is not null)
            .Select(plan => plan.RequestId!.Value)
            .ToHashSet();
        var reviewRequestIds = coverage.ExcludedRequests
            .Where(item => item.RequiresReview)
            .Select(item => item.Request.VacationId)
            .Concat(requests.Where(RequiresReconciliation).Select(request => request.VacationId))
            .ToHashSet();
        var plansByDates = plans
            .Where(plan => plan.DeletedAt is null
                           && !ClosedStatuses.Contains(plan.Estado ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                           && !string.Equals(VacationPlanOrigin.Resolve(plan), VacationPlanOrigin.BukEspejo, StringComparison.OrdinalIgnoreCase)
                           && (plan.FechaFinPropuesta >= asOf
                               || (plan.SolicitudId is { } requestId && linkedRequestIds.Contains(requestId)
                                   && requests.Any(request => request.VacationId == requestId
                                       && !string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)))))
            .GroupBy(plan => (Start: plan.FechaInicioPropuesta, End: plan.FechaFinPropuesta))
            .ToDictionary(group => group.Key, group => group.OrderBy(plan => plan.Id).ToList());

        var requestsByDates = requests
            .Where(request => request.VacationId > 0)
            .Where(request => !ClosedStatuses.Contains(request.Status ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                              || reviewRequestIds.Contains(request.VacationId))
            .GroupBy(request => (Start: request.StartDate, End: request.EndDate))
            .ToDictionary(group => group.Key, group => group.OrderBy(request => request.VacationId).ToList());

        return plansByDates.Keys.Union(requestsByDates.Keys)
            .Select(dates =>
            {
                var datePlans = plansByDates.GetValueOrDefault(dates) ?? [];
                var planIds = datePlans.Select(plan => plan.Id).ToArray();
                var dateRequests = requestsByDates.GetValueOrDefault(dates) ?? [];
                var reconciliation = dateRequests.Any(request => reviewRequestIds.Contains(request.VacationId));
                var statuses = dateRequests.Select(request => request.Status).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var status = statuses.Count > 1 ? string.Join(" / ", statuses) : statuses.FirstOrDefault()
                    ?? (planIds.Length > 0 ? "Planificado" : "Pendiente");
                var type = planIds.Length > 0 && dateRequests.Count > 0
                    ? "Plan y solicitud Buk"
                    : dateRequests.Count > 0 ? "Solicitud Buk" : "Plan local";
                var approvedRequests = dateRequests.Count > 0
                    && dateRequests.All(request => string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase))
                    ? dateRequests
                    : [];
                var actionGoce = effectiveGoce
                    .Where(item => approvedRequests.Any(request => request.VacationId == item.VacationId))
                    .ToList();
                var progress = VacationAlertPresentation.ClassifyRequestProgress(
                    approvedRequests, actionGoce, asOf);
                var approvedDays = approvedRequests.Select(request => Math.Max(0m, request.CalendarDays))
                    .DefaultIfEmpty(0m).Max();
                var effectiveDays = actionGoce
                    .Where(item => item.MovementDate <= asOf)
                    .Sum(item => Math.Max(0m, item.Days));
                effectiveDays = Math.Min(effectiveDays, approvedDays);
                return new VacationAlertActionItem(
                    type,
                    dates.Start,
                    dates.End,
                    dateRequests.Count > 0
                        ? dateRequests.Max(request => Math.Max(0m, request.CalendarDays))
                        : datePlans.Select(plan => Math.Max(0m, plan.DiasPropuestos)).DefaultIfEmpty(0m).Max(),
                    status,
                    reconciliation,
                    planIds,
                    dateRequests.Select(request => request.VacationId).ToArray())
                {
                    ProgresoSolicitud = progress,
                    DiasGoceEfectivo = effectiveDays,
                    DiasSolicitadosAprobados = approvedDays,
                    PendienteFueraFecha = dateRequests.Any(request => request.EndDate < asOf
                        && !ClosedStatuses.Contains(request.Status ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        && !string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)),
                    DescansoCompletado = progress == VacationAlertRequestProgress.FullyAccounted
                };
            })
            .OrderBy(action => action.Inicio)
            .ThenBy(action => action.Fin)
            .ThenBy(action => action.Tipo, StringComparer.Ordinal)
            .ToList();
    }

    private static readonly string[] ClosedStatuses = ["rejected", "cancelled", "canceled"];

    private static bool RequiresReconciliation(VacationRequest request) => request.RequiereAuditoria == true
        || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.Corte, StringComparison.OrdinalIgnoreCase)
        || string.Equals(request.EstadoMapeo, VacationRequestMapeoEstado.MapeadaTemp, StringComparison.OrdinalIgnoreCase);

    private static bool HasPendingManagerAction(
        int employeeId,
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        DateOnly asOf)
    {
        var currentMonth = new DateOnly(asOf.Year, asOf.Month, 1);
        var currentRequests = requests
            .Where(request => request.EmployeeId == employeeId && request.VacationId > 0 && request.EndDate >= currentMonth)
            .Where(request => !ClosedStatuses.Contains(request.Status ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                              || RequiresReconciliation(request))
            .ToList();
        if (currentRequests.Any(request => RequiresReconciliation(request)
                                           || !string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)))
            return true;

        var currentPlans = plans
            .Where(plan => plan.EmployeeId == employeeId && plan.DeletedAt is null && plan.FechaFinPropuesta >= currentMonth)
            .Where(plan => !ClosedStatuses.Contains(plan.Estado ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                           && !string.Equals(VacationPlanOrigin.Resolve(plan), VacationPlanOrigin.BukEspejo, StringComparison.OrdinalIgnoreCase));
        return currentPlans.Any(plan => !currentRequests.Any(request =>
            request.StartDate == plan.FechaInicioPropuesta && request.EndDate == plan.FechaFinPropuesta));
    }

    private async Task<ApproverRow?> ResolveApproverAsync(
        int? startingEmployeeId,
        Directory directory,
        CancellationToken cancellationToken,
        IReadOnlySet<int>? eligibleEmployeeIds = null)
    {
        var visited = new HashSet<int>();
        var current = startingEmployeeId;

        while (current is { } employeeId && visited.Add(employeeId))
        {
            if (!directory.EmployeesById.TryGetValue(employeeId, out var employee))
                return null;

            if ((eligibleEmployeeIds is null || eligibleEmployeeIds.Contains(employeeId))
                && directory.AppUsersByEmployee.TryGetValue(employeeId, out var appUsers))
            {
                foreach (var appUser in appUsers)
                {
                    if (!directory.AccessCache.TryGetValue(appUser.UserId, out var hasAccess))
                    {
                        hasAccess = await portalAccess.CanAccessAsync(
                            appUser.UserId,
                            PortalArea.ControlVacaciones,
                            cancellationToken);
                        directory.AccessCache[appUser.UserId] = hasAccess;
                    }

                    if (hasAccess)
                        return new ApproverRow(employee.EmployeeId, employee.FullName, appUser.Email, employee.Area);
                }
            }

            current = employee.BossId;
        }

        return null;
    }

    private async Task<ApproverRow?> ResolveGerenteAsync(
        int approverEmployeeId,
        Directory directory,
        CancellationToken cancellationToken)
    {
        if (!directory.EmployeesById.TryGetValue(approverEmployeeId, out var approver))
            return null;

        return await ResolveApproverAsync(approver.BossId, directory, cancellationToken);
    }

    private static HashSet<int> GetScopeEmployeeIds(int approverEmployeeId, Directory directory)
    {
        var childrenByBoss = directory.Employees.Where(employee => employee.BossId.HasValue)
            .GroupBy(employee => employee.BossId!.Value)
            .ToDictionary(group => group.Key, group => group.Select(employee => employee.EmployeeId).ToArray());
        var scope = new HashSet<int> { approverEmployeeId };
        var pending = new Stack<int>();
        pending.Push(approverEmployeeId);
        while (pending.TryPop(out var bossId))
        {
            if (!childrenByBoss.TryGetValue(bossId, out var children)) continue;
            foreach (var employeeId in children)
                if (scope.Add(employeeId)) pending.Push(employeeId);
        }
        return scope;
    }

    private sealed record EmployeeRow(int EmployeeId, string FullName, string Email, int? BossId,
        DateOnly? HireDate, decimal? AnnualVacationDays, string? Area);

    private sealed record AppUserRow(int UserId, int EmployeeId, string Email);

    private sealed record ApproverRow(int EmployeeId, string FullName, string? Email, string? Area);

    private sealed record EmployeeCandidate(EmployeeRow Employee, ApproverRow Approver, VacationAlertEmployeeRisk Risk);
    private sealed record NormalizedGoalCoverage(VacationManagementCoverage Coverage);

    private sealed class Directory(
        IReadOnlyList<EmployeeRow> employees,
        IReadOnlyDictionary<int, EmployeeRow> employeesById,
        IReadOnlyDictionary<int, IReadOnlyList<AppUserRow>> appUsersByEmployee,
        Dictionary<int, bool> accessCache)
    {
        public IReadOnlyList<EmployeeRow> Employees { get; } = employees;
        public IReadOnlyDictionary<int, EmployeeRow> EmployeesById { get; } = employeesById;
        public IReadOnlyDictionary<int, IReadOnlyList<AppUserRow>> AppUsersByEmployee { get; } = appUsersByEmployee;
        public Dictionary<int, bool> AccessCache { get; } = accessCache;
    }
}
