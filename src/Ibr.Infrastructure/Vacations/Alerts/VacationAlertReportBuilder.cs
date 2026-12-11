using Ibr.Application.Auth;
using Ibr.Application.Portals;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
    IExpiredDaysPolicyService policyService)
{
    private const int CompanyId = 2;

    public async Task<VacationAlertReportBuildResult> BuildAsync(
        DateOnly periodo,
        int? onlyApproverEmployeeId,
        CancellationToken cancellationToken = default)
    {
        var asOf = clock.PeruToday();
        var period = VacationAlertCalendar.PeriodoDe(periodo);
        var reportDate = VacationAlertCalendar.FechaInforme(period);
        var planningDeadline = VacationAlertCalendar.FechaLimitePlanificacion(period);
        var registryDeadline = VacationAlertCalendar.FechaLimiteRegistroBuk(period);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(db, cancellationToken);
        var employeeIds = directory.EmployeesById.Keys.ToArray();

        var ledger = await ledgerReader.LoadAsync(db, employeeIds, asOf, cancellationToken);
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => employeeIds.Contains(plan.EmployeeId)
                           && plan.DeletedAt == null
                           && plan.FechaFinPropuesta >= asOf)
            .ToListAsync(cancellationToken);
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId)
                              && request.VacationId > 0
                              && request.EndDate >= asOf
                              && (request.RequiereAuditoria == null || request.RequiereAuditoria == false))
            .ToListAsync(cancellationToken);

        var plansByEmployee = plans
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationPlan>)group.ToList());
        var requestsByEmployee = requests
            .GroupBy(request => request.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationRequest>)group.ToList());
        var ledgerByEmployee = ledger.Rows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());

        var policy = policyService.GetForMonth(asOf);
        var candidates = new List<EmployeeCandidate>();
        var unresolved = new List<VacationAlertUnresolved>();
        var blocked = new List<VacationAlertBlockedReport>();
        var blockedByApprover = new Dictionary<int, List<VacationAlertBlockedReport>>();

        foreach (var employee in directory.Employees)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var isBlocked = ledger.BlockedEmployees.Contains(employee.EmployeeId);
            var risk = VacationAlertRiskCalculator.Calculate(
                employee.EmployeeId,
                ledgerByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                plansByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                requestsByEmployee.GetValueOrDefault(employee.EmployeeId) ?? [],
                asOf,
                policy,
                isBlocked);

            if (risk.LedgerBloqueado)
            {
                var blockedReport = new VacationAlertBlockedReport(
                    employee.EmployeeId,
                    employee.FullName,
                    "Ledger bloqueado: la apertura oficial requiere revisión antes de emitir un informe definitivo.");
                blocked.Add(blockedReport);
                var approverForBlocked = await ResolveApproverAsync(
                    employee.BossId, directory, cancellationToken);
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

            if (!risk.TieneRiesgo) continue;

            var approver = await ResolveApproverAsync(employee.BossId, directory, cancellationToken);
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
        foreach (var group in candidates.GroupBy(candidate => candidate.Approver.EmployeeId))
        {
            var items = group.ToList();
            var approver = items[0].Approver;
            var collaborators = items
                .Select(item => new VacationAlertEmployeeReport(
                    item.Employee.EmployeeId,
                    item.Employee.FullName,
                    item.Employee.Email,
                    item.Employee.BossId,
                    item.Employee.BossId is { } bossId ? directory.EmployeesById.GetValueOrDefault(bossId)?.FullName : null,
                    item.Risk))
                .OrderBy(item => VacationAlertRiskClass.Rank(item.Risk.Clasificacion))
                .ThenByDescending(item => item.Risk.DiasRiesgo)
                .ThenBy(item => item.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var blockedForApprover = blockedByApprover.GetValueOrDefault(approver.EmployeeId) ?? [];
            var manager = await ResolveGerenteAsync(approver.EmployeeId, directory, cancellationToken);
            var riskTotal = collaborators.Sum(item => item.Risk.DiasRiesgo);
            var plannedTotal = collaborators.Sum(item => item.Risk.DiasPlanificadosValidos);
            var registeredTotal = collaborators.Sum(item => item.Risk.DiasRegistradosBuk);
            var approvedTotal = collaborators.Sum(item => item.Risk.DiasAprobadosBuk);
            var coverageTotal = collaborators.Sum(item => item.Risk.CoberturaUnica);

            var (subject, body) = VacationAlertEmailBuilder.Build(
                approver.FullName,
                period,
                reportDate,
                planningDeadline,
                registryDeadline,
                collaborators,
                blockedForApprover,
                riskTotal,
                plannedTotal,
                registeredTotal,
                approvedTotal,
                coverageTotal,
                esPrueba: false,
                testRecipient: null);

            approvers.Add(new VacationAlertApproverReport(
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
                body));
        }

        if (onlyApproverEmployeeId is { } approverId)
        {
            approvers = approvers.Where(report => report.AprobadorEmployeeId == approverId).ToList();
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

    public async Task<IReadOnlyList<VacationAlertSimulationApproverDto>> GetApproversAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var directory = await LoadDirectoryAsync(db, cancellationToken);
        var approvers = new Dictionary<int, VacationAlertSimulationApproverDto>();

        foreach (var employee in directory.Employees)
        {
            var approver = await ResolveApproverAsync(employee.BossId, directory, cancellationToken);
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
                employee.BossIdMap ?? employee.BossId))
            .ToListAsync(cancellationToken);

        var appUsers = await db.AppUsers
            .AsNoTracking()
            .Where(user => user.IsActive == true
                           && user.EmployeeId != null
                           && !string.IsNullOrWhiteSpace(user.EmailCorporativo))
            .Select(user => new AppUserRow(user.UserId, user.EmployeeId!.Value, user.EmailCorporativo!))
            .ToListAsync(cancellationToken);

        var appUserByEmployee = appUsers
            .GroupBy(user => user.EmployeeId)
            .ToDictionary(group => group.Key, group => group.OrderBy(user => user.UserId).First());

        return new Directory(
            employees,
            employees.ToDictionary(employee => employee.EmployeeId),
            appUserByEmployee,
            new Dictionary<int, bool>());
    }

    private async Task<ApproverRow?> ResolveApproverAsync(
        int? startingEmployeeId,
        Directory directory,
        CancellationToken cancellationToken)
    {
        var visited = new HashSet<int>();
        var current = startingEmployeeId;

        while (current is { } employeeId && visited.Add(employeeId))
        {
            if (!directory.EmployeesById.TryGetValue(employeeId, out var employee))
                return null;

            if (directory.AppUserByEmployee.TryGetValue(employeeId, out var appUser))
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
                    return new ApproverRow(employee.EmployeeId, employee.FullName, appUser.Email);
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

    private sealed record EmployeeRow(int EmployeeId, string FullName, string Email, int? BossId);

    private sealed record AppUserRow(int UserId, int EmployeeId, string Email);

    private sealed record ApproverRow(int EmployeeId, string FullName, string? Email);

    private sealed record EmployeeCandidate(EmployeeRow Employee, ApproverRow Approver, VacationAlertEmployeeRisk Risk);

    private sealed class Directory(
        IReadOnlyList<EmployeeRow> employees,
        IReadOnlyDictionary<int, EmployeeRow> employeesById,
        IReadOnlyDictionary<int, AppUserRow> appUserByEmployee,
        Dictionary<int, bool> accessCache)
    {
        public IReadOnlyList<EmployeeRow> Employees { get; } = employees;
        public IReadOnlyDictionary<int, EmployeeRow> EmployeesById { get; } = employeesById;
        public IReadOnlyDictionary<int, AppUserRow> AppUserByEmployee { get; } = appUserByEmployee;
        public Dictionary<int, bool> AccessCache { get; } = accessCache;
    }
}
