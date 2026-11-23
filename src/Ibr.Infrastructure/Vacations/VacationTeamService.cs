using System.Globalization;
using Ibr.Application.Time;
using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Vacations;

public sealed class VacationTeamService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationSettingsService settings,
    IVacationAdminService adminService,
    TimeProvider clock,
    IMemoryCache cache,
    IServiceScopeFactory scopeFactory,
    ILogger<VacationTeamService> logger,
    bool enableRegularizacion = true,
    IImpersonationWriteGuard? writeGuard = null) : IVacationTeamService
{
    public const string LevelNormal = "normal";
    public const string LevelAlerta = "alerta";
    public const string LevelCritico = "critico";
    public const string LevelVencido = "vencido";
    /// <summary>Prioridad: días que vencen entre 4 y 6 meses.</summary>
    public const string LevelAlto = "alto";
    /// <summary>Prioridad: no tiene días por vencer próximos, pero arrastra días vencidos.</summary>
    public const string LevelRegularizacion = "regularizacion";
    /// <summary>Clasificación por días: vence dentro de la ventana de alerta.</summary>
    public const string LevelPorVencer = "por_vencer";

    private static readonly string[] PendingStatuses = ["submitted", "pre_approved"];

    public Task<VacationDashboardDto> GetDashboardAsync(
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default) =>
        GetDashboardAsync(bossEmployeeId, unrestricted, new VacationDashboardFilterDto(), cancellationToken);

    public async Task<VacationDashboardDto> GetDashboardAsync(
        int bossEmployeeId,
        bool unrestricted,
        VacationDashboardFilterDto filter,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<VacationBalanceDto> balances = await GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);
        if (filter.AreaId is not null || filter.CargoId is not null || filter.GroupEmployeeId is not null)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var team = await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken);
            var allowed = FilterTeam(team, filter).Select(employee => employee.EmployeeId).ToHashSet();
            balances = balances.Where(balance => allowed.Contains(balance.EmployeeId)).ToList();
        }

        // Distribución de riesgo (crítico/alerta): un colaborador con vencidos y además días por
        // vencer/críticos entra por su riesgo próximo. Los vencidos puros se reflejan en su prioridad.
        var riskCounts = new Dictionary<string, int>
        {
            [LevelNormal] = 0,
            [LevelAlerta] = 0,
            [LevelCritico] = 0
        };
        foreach (var balance in balances)
        {
            var level = PlanningRiskLevel(balance);
            if (level is not null) riskCounts[level]++;
        }

        // Los cinco más urgentes entre los colaboradores en riesgo (crítico, alto o regularización):
        // el mismo conjunto que cuenta MembersAtRisk, para que "Top X" coincida con la tarjeta KPI.
        var planning = balances
            .Where(balance => balance.Priority is LevelCritico or LevelAlto or LevelRegularizacion)
            .ToList();

        // Distribución 1: prioridad del colaborador (critico, alto, regularizacion, normal).
        var priorityCounts = new Dictionary<string, int>
        {
            [LevelCritico] = 0,
            [LevelAlto] = 0,
            [LevelRegularizacion] = 0,
            [LevelNormal] = 0
        };
        foreach (var balance in balances)
        {
            priorityCounts[balance.Priority] = priorityCounts.GetValueOrDefault(balance.Priority) + 1;
        }

        // Distribución 2: días por nivel de riesgo. Solo 3 niveles: por vencer agrupa
        // los días críticos y los de la ventana de alerta, y Regularización cuenta como vencido.
        var daysRisk = new Dictionary<string, decimal>
        {
            [LevelVencido] = 0,
            [LevelPorVencer] = 0,
            [LevelNormal] = 0
        };
        foreach (var balance in balances)
        {
            daysRisk[LevelVencido] += balance.DaysVencido;
            daysRisk[LevelPorVencer] += balance.DaysCritico + balance.DaysAlerta;
            // DaysPending ya es solo la Caja A (planificable): los vencidos no se vuelven a restar.
            daysRisk[LevelNormal] += Math.Max(0, balance.DaysPending - balance.DaysCritico - balance.DaysAlerta);
        }

        // Filas mínimas para las leyendas interactivas del dashboard.
        var members = balances
            .Select(balance => new VacationDashboardMemberDto(
                balance.EmployeeId,
                balance.FullName,
                balance.Priority,
                balance.DaysPending,
                balance.DaysVencido,
                balance.DaysCritico + balance.DaysAlerta,
                balance.UpcomingExpiration ?? balance.NextExpiration,
                balance.DiasPrioritarios,
                balance.DiasHistoricosPrioritarios,
                balance.PrioridadVencimiento))
            .ToList();

        return new VacationDashboardDto(
            balances.Count,
            balances.Sum(balance => balance.DaysPending),
            balances.Sum(balance => balance.DaysSoonToExpire),
            priorityCounts[LevelCritico] + priorityCounts[LevelAlto] + priorityCounts[LevelRegularizacion],
            riskCounts,
            planning
                .OrderBy(balance => balance.PriorityRank)
                .ThenByDescending(balance => balance.DaysCritico)
                .ThenByDescending(balance => balance.DaysAlerta)
                .ThenByDescending(balance => balance.DaysVencido)
                .Take(5)
                .ToList(),
            priorityCounts,
            daysRisk,
            members,
            BuildSoonToExpireWindow(6 * 30),
            BuildAtRiskBreakdown(priorityCounts));
    }

    /// <summary>Ventana de días por vencer legible: meses exactos si los hay ("Próximos 3 meses"); si no, días.</summary>
    private static string BuildSoonToExpireWindow(int alertDays)
    {
        if (alertDays % 30 == 0 && alertDays >= 30)
        {
            return alertDays / 30 == 1 ? "Próximo mes" : $"Próximos {alertDays / 30} meses";
        }

        return alertDays == 1 ? "Próximo día" : $"Próximos {alertDays} días";
    }

    /// <summary>Desglose "(X en Crítico y Y en Alto)" solo con los estados que tienen conteos mayores a 0.</summary>
    private static string BuildAtRiskBreakdown(IReadOnlyDictionary<string, int> priorityCounts)
    {
        var parts = new List<string>();
        foreach (var key in new[] { LevelRegularizacion, LevelCritico, LevelAlto })
        {
            var count = priorityCounts.GetValueOrDefault(key);
            if (count > 0)
            {
                parts.Add($"{count} en {VacationPriorityLabel.Of(key)}");
            }
        }

        return parts.Count == 0 ? string.Empty : $"({string.Join(" y ", parts)})";
    }

    public async Task<VacationDashboardFiltersDto> GetDashboardFiltersAsync(
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var team = await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken);

        var areaIds = team.Where(employee => employee.AreaId is not null)
            .Select(employee => employee.AreaId!.Value).Distinct().ToArray();
        var cargoIds = team.Where(employee => employee.CargoId is not null)
            .Select(employee => employee.CargoId!.Value).Distinct().ToArray();

        var areas = areaIds.Length == 0
            ? new List<VacationFilterOptionDto>()
            : await db.Areas.AsNoTracking()
                .Where(area => areaIds.Contains(area.AreaId))
                .OrderBy(area => area.Name)
                .Select(area => new VacationFilterOptionDto(area.AreaId, area.Name))
                .ToListAsync(cancellationToken);
        var cargos = cargoIds.Length == 0
            ? new List<VacationFilterOptionDto>()
            : await db.Cargos.AsNoTracking()
                .Where(cargo => cargoIds.Contains(cargo.CargoId))
                .OrderBy(cargo => cargo.Name)
                .Select(cargo => new VacationFilterOptionDto(cargo.CargoId, cargo.Name))
                .ToListAsync(cancellationToken);

        // Un "grupo" es un responsable con al menos un subordinado dentro del equipo.
        var groups = team
            .Where(manager => team.Any(employee => employee.BossId == manager.EmployeeId))
            .OrderBy(manager => manager.FullName, StringComparer.CurrentCultureIgnoreCase)
            .Select(manager => new VacationFilterOptionDto(manager.EmployeeId, manager.FullName))
            .ToList();

        return new VacationDashboardFiltersDto(areas, cargos, groups);
    }

    private static IEnumerable<Employee> FilterTeam(List<Employee> team, VacationDashboardFilterDto filter)
    {
        IEnumerable<Employee> scope = team;

        if (filter.GroupEmployeeId is { } groupId)
        {
            var groupIds = new HashSet<int> { groupId };
            bool added;
            do
            {
                added = false;
                foreach (var employee in team)
                {
                    if (employee.BossId is { } bossId && groupIds.Contains(bossId) && groupIds.Add(employee.EmployeeId))
                    {
                        added = true;
                    }
                }
            }
            while (added);

            scope = scope.Where(employee => groupIds.Contains(employee.EmployeeId));
        }

        if (filter.AreaId is { } areaId) scope = scope.Where(employee => employee.AreaId == areaId);
        if (filter.CargoId is { } cargoId) scope = scope.Where(employee => employee.CargoId == cargoId);
        return scope;
    }

    public async Task<IReadOnlyList<VacationBalanceDto>> GetBalancesAsync(
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        // El dashboard, la planificación y la matriz calculan los mismos balances en la misma
        // carga de página: se cachean brevemente (lo único que modifica sus insumos es la
        // sincronización de Buk, que se refleja al vencer la ventana). La fecha de negocio entra
        // en la clave: al cambiar el día el FIFO da otro resultado.
        var cacheKey = $"vacations:balances:{TeamScopeKey(bossEmployeeId, unrestricted)}:{clock.PeruToday():yyyyMMdd}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<VacationBalanceDto>? cached) && cached is not null)
        {
            return cached;
        }

        var balances = await ComputeBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);
        cache.Set(cacheKey, balances, TeamCacheDuration);
        return balances;
    }

    private static readonly TimeSpan TeamCacheDuration = TimeSpan.FromSeconds(20);

    private static string TeamScopeKey(int bossEmployeeId, bool unrestricted) =>
        unrestricted ? "*" : bossEmployeeId.ToString(CultureInfo.InvariantCulture);

    private async Task<IReadOnlyList<VacationBalanceDto>> ComputeBalancesAsync(
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var team = await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken);
        if (team.Count == 0) return [];

        var employeeIds = team.Select(employee => employee.EmployeeId).ToArray();
        // RESET 4 CAPAS: Vacaciones_Periodos eliminada; se alimenta el motor con periodos vacíos.
        var periods = new List<VacationPeriod>();
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId)
                && (request.Status == "approved" || request.Status == "pre_approved")
                && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);

        var bossIds = team.Where(employee => employee.BossId != null).Select(employee => employee.BossId!.Value).Distinct().ToArray();
        var bosses = bossIds.Length == 0
            ? new Dictionary<int, string>()
            : await db.Employees
                .AsNoTracking()
                .Where(employee => bossIds.Contains(employee.EmployeeId))
                .ToDictionaryAsync(employee => employee.EmployeeId, employee => employee.FullName, cancellationToken);

        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        var periodsByEmployee = periods.GroupBy(period => period.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());
        var requestsByEmployee = requests.GroupBy(request => request.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());
        var ledgerRows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);
        var ledgerByEmployee = ledgerRows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());
        var auditEmployeeIds = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId) && request.RequiereAuditoria == true)
            .Select(request => request.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var requiresAudit = auditEmployeeIds.ToHashSet();
        var config = settings.Current;
        var today = clock.PeruToday();
        var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);

        return team
            .Select(employee =>
            {
                var employeeRequests = requestsByEmployee.GetValueOrDefault(employee.EmployeeId, []);
                if (ledgerByEmployee.TryGetValue(employee.EmployeeId, out var ledger) && ledger.Count > 0)
                {
                    return ComputeBalanceFromLedger(
                        employee,
                        ledger,
                        employeeRequests,
                        requiresAudit.Contains(employee.EmployeeId),
                        bosses,
                        today);
                }

                return ComputeBalance(employee, [], employeeRequests,
                    requiresAudit.Contains(employee.EmployeeId),
                    bosses, config.AlertDays, config.CriticalDays, today, definitions, enableRegularizacion, cutoff, false);
            })
            .OrderBy(balance => balance.FullName)
            .ToList();
    }

    public async Task<IReadOnlyList<VacationRequestDto>> GetTeamRequestsAsync(
        int bossEmployeeId,
        bool unrestricted,
        string? status,
        DateOnly? startFrom,
        DateOnly? startTo,
        string? employee = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.VacationRequests.AsNoTracking();

        if (unrestricted)
        {
            query = query.Where(request => request.Employee.CompanyId == 2 && request.Employee.Status == "activo");
        }
        else
        {
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (employeeIds.Count == 0) return [];
            query = query.Where(request => employeeIds.Contains(request.EmployeeId));
        }

        if (!string.IsNullOrWhiteSpace(employee))
        {
            var terms = employee.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = terms.Aggregate(query, (current, part) => current.Where(request =>
                request.Employee.FullName.Contains(part) || request.Employee.Email.Contains(part)));
        }

        query = status?.Trim().ToLowerInvariant() switch
        {
            "aprobado" => query.Where(request => request.Status == "approved"),
            "solicitado" => query.Where(request => PendingStatuses.Contains(request.Status)),
            "rechazado" => query.Where(request => request.Status == "rejected"),
            _ => query
        };

        if (startFrom is { } from)
        {
            query = query.Where(request => request.StartDate >= from);
        }

        if (startTo is { } to)
        {
            query = query.Where(request => request.StartDate <= to);
        }

        return await query
            .OrderByDescending(request => request.StartDate)
            .ThenBy(request => request.Employee.FullName)
            .Select(request => new VacationRequestDto(
                request.VacationId,
                request.EmployeeId,
                request.Employee.FullName,
                request.Employee.Email,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.WorkingDays,
                request.Status,
                request.VacationTypeId,
                request.RequestedAt,
                request.ApprovedAt,
                request.RequiereAuditoria ?? false,
                request.FechaDeteccionAnulacion))
            .ToListAsync(cancellationToken);
    }

    public async Task<EmployeeVacationDto?> GetMemberPeriodsAsync(
        int bossEmployeeId,
        int targetEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (targetEmployeeId <= 0) return null;

        if (!unrestricted)
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (!employeeIds.Contains(targetEmployeeId)) return null;
        }

        return await adminService.GetEmployeeVacationsAsync(targetEmployeeId, cancellationToken);
    }

    public async Task<VacationColaboradorResumenDto?> GetColaboradorResumenAsync(
        int bossEmployeeId,
        int targetEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (targetEmployeeId <= 0) return null;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!unrestricted)
        {
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (!employeeIds.Contains(targetEmployeeId)) return null;
        }

        var employee = await db.Employees
            .AsNoTracking()
            .Where(candidate => candidate.EmployeeId == targetEmployeeId && candidate.CompanyId == 2)
            .Select(candidate => new
            {
                candidate.EmployeeId,
                candidate.FullName,
                candidate.Email,
                candidate.HireDate,
                candidate.SaldoActualBuk,
                Cargo = candidate.Cargo != null ? candidate.Cargo.Name : null,
                Area = candidate.Area != null ? candidate.Area.Name : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (employee is null) return null;

        var vacations = await adminService.GetEmployeeVacationsAsync(targetEmployeeId, cancellationToken);
        var esMaster = vacations?.EsLedgerMaestro == true;
        var config = settings.Current;
        var today = clock.PeruToday();

        decimal disponibles = 0, proximos = 0, criticos = 0, vencidos = 0, acumulados = 0;
        DateOnly? proximaFecha = null;
        var periodos = new List<(VacationPeriodResumenDto Dto, int Anio, bool EsAjuste, DateOnly Inicio)>();

        foreach (var period in vacations?.Periods ?? [])
        {
            var esAjuste = period.EarnedDays < 0;
            var saldo = esAjuste ? 0 : Math.Max(0, period.RemainingDays);
            string estado;
            if (esAjuste)
            {
                estado = "ajustado";
            }
            else if (period.EsVencidasPorBuk && string.Equals(period.TipoBolsa, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
            {
                // Bolsa prioritaria del ledger: se consume primero y no se mezcla con la normal.
                estado = "prioritaria";
            }
            else if (period.EsVencidasPorBuk)
            {
                // Caja B: saldo exacto de Buk; no se suma al disponible de la Caja A.
                estado = "vencido";
            }
            else if (period.RemainingDays <= 0)
            {
                estado = "agotado";
            }
            else if (period.EsTransferido)
            {
                // El remanente normal ya fue transferido a Def-16: se muestra, pero no suma.
                estado = "transferido";
            }
            else if (period.ExpirationDate is not { } vencimiento)
            {
                // Buk no envía vencimiento: puede ser un beneficio que no caduca (Días Administrativos).
                if (period.EsNoVencible)
                {
                    estado = "no_vence";
                    disponibles += saldo;
                }
                else
                {
                    estado = "disponible";
                    disponibles += saldo;
                }
            }
            else if (esMaster)
            {
                // El ledger maestro manda: la bolsa normal/trunca no se marca transferida aunque
                // su fecha de goce ya haya pasado; Buk todavía no la descontó.
                disponibles += saldo;
                estado = "disponible";
            }
            else if (vencimiento < today)
            {
                // Remanente de un periodo normal vencido: Buk ya lo transfirió a Def-16.
                estado = "transferido";
            }
            else
            {
                disponibles += saldo;
                if (vencimiento <= today.AddDays(config.CriticalDays))
                {
                    estado = "critico";
                }
                else
                {
                    estado = vencimiento <= today.AddDays(config.AlertDays) ? "por_vencer" : "disponible";
                }
            }

            var anioCompleto = period.PeriodEndDate.DayNumber - period.PeriodStartDate.DayNumber + 1 >= 365;
            // El Excel puede traer el periodo como año calendario (2025-01-01 a 2025-12-31)
            // pero su etiqueta y su vencimiento son 2025-2026. Solo en ese caso el vencimiento
            // corrige el año final; si el periodo ya cruza dos años, mandan sus fechas.
            var labelEndYear = period.PeriodEndDate.Year;
            if (period.PeriodEndDate.Year == period.PeriodStartDate.Year
                && period.ExpirationDate is { } expirationLabel
                && expirationLabel.Year > period.PeriodStartDate.Year)
            {
                labelEndYear = expirationLabel.Year;
            }

            var periodoLabel = anioCompleto
                ? (period.PeriodStartDate.Year == labelEndYear
                    ? period.PeriodStartDate.Year.ToString()
                    : $"{period.PeriodStartDate.Year} - {labelEndYear}")
                : "Ajuste Especial";

            // Clasificación del bloque de días: solo normal, por vencer o vencido.
            var clasificacion = estado switch
            {
                "prioritaria" => "prioritaria",
                LevelVencido => LevelVencido,
                LevelCritico or LevelPorVencer => LevelPorVencer,
                _ => LevelNormal
            };

            periodos.Add((
                new VacationPeriodResumenDto(
                    period.PeriodId,
                    periodoLabel,
                    period.EarnedDays,
                    period.UsedDays,
                    period.RemainingDays,
                    period.ExpirationDate,
                    period.IsProportional,
                    estado,
                    period.DefinitionName,
                    period.EsNoVencible,
                    period.EsVencidasPorBuk,
                    clasificacion,
                    period.EsTransferido,
                    period.Allocations,
                    period.TipoBolsa),
                period.PeriodStartDate.Year,
                esAjuste,
                period.PeriodStartDate));
        }

        // "Próx. a Vencer" y las alertas usan el Saldo Restante Real de Buk: con saldo oficial
        // es SaldoActualBuk menos los devengos vigentes sin vencimiento (truncas), repartido
        // desde el vencimiento más próximo; sin stock quedan los días crudos del feed.
        // La resta del FIFO local no participa: vive solo en la Auditoría.
        var tramosPorVencer = UpcomingTranches(
            (vacations?.Periods ?? [])
                .Where(row => !row.EsVencidasPorBuk)
                .Select(row => (row.ExpirationDate, esMaster ? row.RemainingDays : row.EarnedDays))
                .ToList(),
            esMaster ? (vacations!.DiasNormales + vacations.DiasTruncas) : employee.SaldoActualBuk,
            today);

        proximos = 0;
        criticos = 0;
        foreach (var (vencimientoTramo, diasTramo) in tramosPorVencer)
        {
            if (vencimientoTramo <= today.AddDays(config.AlertDays)) proximos += diasTramo;
            if (vencimientoTramo <= today.AddDays(config.CriticalDays)) criticos += diasTramo;
            if (proximaFecha is null || vencimientoTramo < proximaFecha) proximaFecha = vencimientoTramo;
        }

        // Orden por año; los ajustes del mismo año quedan justo debajo de los períodos originales.
        var periodosOrdenados = periodos
            .OrderBy(item => item.Anio)
            .ThenBy(item => item.EsAjuste ? 1 : 0)
            .ThenBy(item => item.Inicio)
            .Select(item => item.Dto)
            .ToList();

        var solicitudesQuery = db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == targetEmployeeId
                && request.RequiereAuditoria != true);

        // Solo las solicitudes cuya fecha de inicio cae dentro del ingreso vigente del trabajador:
        // así se descarta el ruido de los reingresos (códigos de empleado reutilizados). Se
        // muestran todos los estados (aprobada, rechazada, solicitada, …).
        if (employee.HireDate is { } hireDate)
        {
            solicitudesQuery = solicitudesQuery.Where(request => request.StartDate >= hireDate);
        }

        var solicitudes = await solicitudesQuery
            .OrderByDescending(request => request.StartDate)
            .Select(request => new VacationRequestDto(
                request.VacationId,
                request.EmployeeId,
                employee.FullName,
                employee.Email,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.WorkingDays,
                request.Status,
                request.VacationTypeId,
                request.RequestedAt,
                request.ApprovedAt,
                request.RequiereAuditoria ?? false,
                request.FechaDeteccionAnulacion))
            .ToListAsync(cancellationToken);

        // Auditoría (FIFO): filas del Historial Corregido (C4) del último lote consolidado.
        // Es la composición exacta del saldo: ganadas, tomadas, vencidas, truncas, acumuladas y saldo.
        var ledger = await GetLedgerAuditRowsAsync(db, targetEmployeeId, cancellationToken);

        // Las cuatro bolsas del colaborador salen del mismo balance que la grilla principal,
        // para que el modal y la planificación nunca muestren cifras distintas.
        var ledgerBalance = (await GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken))
            .FirstOrDefault(balance => balance.EmployeeId == targetEmployeeId);

        // El ledger maestro separa normal/trunca (dispensables) de la prioritaria (histórica).
        disponibles = esMaster
            ? vacations!.DiasNormales + vacations.DiasTruncas
            : vacations?.CurrentBalance ?? Math.Max(0, disponibles);
        vencidos = esMaster
            ? vacations!.DiasPrioritarios
            : vacations?.CajaBDisponible ?? vencidos;

        if (ledgerBalance is not null)
        {
            // Las cuatro bolsas se muestran sin solaparse: Disponibles es el saldo normal/trunco
            // que no vence dentro de la ventana de riesgo (lo que queda tras los tres primeros).
            disponibles = Math.Max(0, ledgerBalance.DaysPending - ledgerBalance.DiasPorVencer);
            proximos = ledgerBalance.DiasPorVencer;
            criticos = ledgerBalance.DaysCritico;
            vencidos = ledgerBalance.DaysVencido;
            acumulados = ledgerBalance.DiasAcumulados;
            proximaFecha = ledgerBalance.NextExpiration ?? proximaFecha;
        }

        return new VacationColaboradorResumenDto(
            employee.EmployeeId,
            employee.FullName,
            employee.Email,
            employee.Cargo,
            employee.Area,
            employee.HireDate,
            disponibles,
            proximos,
            proximaFecha,
            proximaFecha is { } fecha ? fecha.DayNumber - today.DayNumber : null,
            vencidos,
            Math.Max(0, disponibles - proximos),
            periodosOrdenados,
            solicitudes,
            criticos,
            criticos > 0 ? LevelCritico : proximos > 0 ? LevelAlerta : LevelNormal,
            vacations?.BukLegales,
            vacations?.BukLegalesVencidas,
            vacations?.CajaADisponible ?? disponibles,
            vacations?.CajaBDisponible ?? vencidos,
            vacations?.DescuadreCajaB,
            vacations?.DiasPrioritarios ?? 0,
            vacations?.DiasNormales ?? 0,
            vacations?.DiasTruncas ?? 0,
            vacations?.DiasHistoricosPrioritarios ?? 0,
            vacations?.PrioridadVencimiento,
            acumulados,
            ledger);
    }

    /// <summary>
    /// Filas de <c>Vacaciones_LedgerFinal</c> (C4) que componen el saldo del colaborador.
    /// Solo se lee el último lote consolidado para no duplicar la foto anterior.
    /// </summary>
    private static async Task<IReadOnlyList<VacationLedgerRowDto>> GetLedgerAuditRowsAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken)
    {
        var raw = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .Select(row => new
            {
                row.SourceLoteId,
                Row = new VacationLedgerRowDto(
                    row.Id,
                    row.Period,
                    row.BagType,
                    row.EarnedDays,
                    row.TakenDays,
                    row.ExpiredDays,
                    row.TruncatedDays,
                    row.AccumulatedDays,
                    row.PendingBalance,
                    row.MaxUseDate,
                    row.PeriodStartDate,
                    row.PeriodEndDate)
            })
            .ToListAsync(cancellationToken);

        if (raw.Count == 0) return [];

        // Solo el último lote consolidado: la foto anterior del Historial Corregido no se duplica.
        var lastLote = raw.Max(item => item.SourceLoteId ?? 0);

        return raw
            .Where(item => (item.SourceLoteId ?? 0) == lastLote)
            .Select(item => item.Row)
            .OrderBy(row => row.InicioPeriodo ?? DateOnly.MaxValue)
            .ThenBy(row => row.Periodo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Tipo, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<VacationPlanResult> PlanificarAsync(
        int bossEmployeeId,
        int targetEmployeeId,
        DateOnly start,
        DateOnly end,
        bool unrestricted,
        string? observaciones = null,
        string? createdByEmail = null,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        if (targetEmployeeId <= 0) return new VacationPlanResult(false, null, "Colaborador no válido.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!unrestricted)
        {
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (!employeeIds.Contains(targetEmployeeId)) return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
        }

        var today = clock.PeruToday();
        if (start < today) return new VacationPlanResult(false, null, "La fecha de inicio no puede ser anterior a hoy.");
        if (end < start) return new VacationPlanResult(false, null, "La fecha de fin no puede ser anterior al inicio.");
        if (end.DayNumber - start.DayNumber + 1 > 366) return new VacationPlanResult(false, null, "El rango no puede superar un año.");

        // Límite duro: los días del periodo que se regulariza se pierden después de su vencimiento.
        var limiteVencimiento = await PlanningLimitAsync(targetEmployeeId, cancellationToken);
        if (limiteVencimiento is { } fechaLimite && end > fechaLimite)
        {
            return new VacationPlanResult(false, null,
                $"No puedes planificar vacaciones después del {fechaLimite:dd/MM/yyyy} para este periodo. Los días se perderán.");
        }

        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.EmployeeId == targetEmployeeId && candidate.CompanyId == 2, cancellationToken);
        if (employee is null) return new VacationPlanResult(false, null, "El colaborador no existe en IBR Perú.");

        var conflict = await db.VacationRequests.AnyAsync(request => request.EmployeeId == targetEmployeeId
            && request.Status != "rejected" && request.RequiereAuditoria != true
            && request.StartDate <= end && request.EndDate >= start, cancellationToken);
        if (conflict) return new VacationPlanResult(false, null, "El colaborador ya tiene una solicitud en Buk que cruza esas fechas.");

        var planConflict = await db.VacationPlans.AnyAsync(plan => plan.EmployeeId == targetEmployeeId
            && plan.FechaInicioPropuesta <= end && plan.FechaFinPropuesta >= start, cancellationToken);
        if (planConflict) return new VacationPlanResult(false, null, "El colaborador ya tiene un plan que cruza esas fechas.");

        var notes = string.IsNullOrWhiteSpace(observaciones) ? null : observaciones.Trim();
        if (notes is { Length: > 500 }) return new VacationPlanResult(false, null, "Las observaciones no pueden superar 500 caracteres.");

        var now = clock.UtcStamp();
        var dias = end.DayNumber - start.DayNumber + 1;
        var plan = new VacationPlan
        {
            EmployeeId = targetEmployeeId,
            FechaInicioPropuesta = start,
            FechaFinPropuesta = end,
            DiasPropuestos = dias,
            Estado = VacationPlanStatus.Pendiente,
            Observaciones = notes,
            DesgloseBolsas = await DesgloseBolsasAsync(db, targetEmployeeId, start, dias, null, cancellationToken),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByEmail = string.IsNullOrWhiteSpace(createdByEmail) ? null : createdByEmail.Trim(),
            CreatedByEmployeeId = bossEmployeeId > 0 ? bossEmployeeId : null
        };
        db.VacationPlans.Add(plan);
        await db.SaveChangesAsync(cancellationToken);
        RefrescarSnapshotEnSegundoPlano(targetEmployeeId, start, end);

        return new VacationPlanResult(true, plan.Id);
    }

    /// <summary>
    /// Desglose FIFO de las cuatro bolsas (Vencida → Acumulada → Disponible → Adelantada) sobre el
    /// saldo actual del Historial Final (C4). Se descuentan primero los planes del colaborador que
    /// empiezan antes que este, de modo que cada plan señale la bolsa real de sus días y el motor
    /// del C4 no tenga que adivinar de dónde restar.
    /// </summary>
    private static async Task<string> DesgloseBolsasAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly start,
        decimal dias,
        int? excludePlanId,
        CancellationToken cancellationToken)
    {
        var ledgerRows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var diasPrevios = (await db.VacationPlans
            .AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId
                           && (excludePlanId == null || plan.Id != excludePlanId)
                           && plan.FechaInicioPropuesta < start)
            .Select(plan => plan.DiasPropuestos)
            .ToListAsync(cancellationToken)).Sum();

        var pool = new VacationBagPool(VacationBagFifo.FromLedger(ledgerRows));
        pool.Take(diasPrevios);
        return VacationBagFifo.ToJson(pool.Take(dias));
    }

    public async Task<VacationPlanResult> EliminarPlanAsync(int bossEmployeeId, int planId, bool unrestricted, CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var plan = await db.VacationPlans.FirstOrDefaultAsync(candidate => candidate.Id == planId, cancellationToken);
        if (plan is null) return new VacationPlanResult(false, null, "El plan ya no existe.");

        if (!unrestricted)
        {
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (!employeeIds.Contains(plan.EmployeeId)) return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
        }

        if (plan.Estado == VacationPlanStatus.Confirmado)
        {
            return new VacationPlanResult(false, null, "El plan ya está confirmado en Buk; no se puede eliminar desde el portal.");
        }

        db.VacationPlans.Remove(plan);
        await db.SaveChangesAsync(cancellationToken);
        RefrescarSnapshotEnSegundoPlano(plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta);
        return new VacationPlanResult(true, planId);
    }

    /// <summary>
    /// Un cambio local de planificación debe verse ya en los indicadores: dispara en segundo
    /// plano el recálculo quirúrgico del snapshot de ese empleado. Los meses afectados son los
    /// que abarca el plan más el mes en curso (el que muestra la vista). No usa <c>await</c> ni
    /// este <c>DbContext</c> (vive todo el circuito en Blazor Server): crea su propio scope.
    /// Los errores solo se registran — el plan ya quedó guardado — y el cron de las 05:00
    /// queda como red de seguridad.
    /// </summary>
    private void RefrescarSnapshotEnSegundoPlano(int employeeId, DateOnly desde, DateOnly hasta)
    {
        var hoy = clock.PeruToday();
        var meses = new List<(int Anio, int Mes)> { (hoy.Year, hoy.Month) };
        for (var inicio = new DateOnly(desde.Year, desde.Month, 1); inicio <= hasta; inicio = inicio.AddMonths(1))
        {
            var par = (inicio.Year, inicio.Month);
            if (!meses.Contains(par)) meses.Add(par);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var snapshots = scope.ServiceProvider.GetRequiredService<IIndicatorSnapshotService>();
                foreach (var (anio, mes) in meses)
                {
                    await snapshots.RecalcularEmpleadoAsync(employeeId, anio, mes);
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception,
                    "No se pudo refrescar el snapshot del empleado {EmployeeId} tras modificar su planificación.", employeeId);
            }
        });
    }

    /// <summary>
    /// Vencimiento que limita la planificación de un colaborador: la fecha más próxima entre los
    /// periodos con saldo FIFO. Si no hay periodos con vencimiento, no hay límite.
    /// </summary>
    private async Task<DateOnly?> PlanningLimitAsync(int employeeId, CancellationToken cancellationToken)
    {
        var vacations = await adminService.GetEmployeeVacationsAsync(employeeId, cancellationToken);
        var today = clock.PeruToday();

        return (vacations?.Periods ?? [])
            .Where(period => period.RemainingDays > 0 && period.ExpirationDate is { } expiration && expiration >= today)
            .OrderBy(period => period.ExpirationDate)
            .Select(period => period.ExpirationDate)
            .FirstOrDefault();
    }

    public async Task<VacationPlanResult> AjustarPlanASolicitudAsync(
        int bossEmployeeId,
        int planId,
        int vacationId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var plan = await db.VacationPlans.FirstOrDefaultAsync(candidate => candidate.Id == planId, cancellationToken);
        if (plan is null) return new VacationPlanResult(false, null, "El plan ya no existe.");

        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.VacationId == vacationId, cancellationToken);
        if (request is null) return new VacationPlanResult(false, null, "La solicitud ya no existe.");
        if (request.RequiereAuditoria == true) return new VacationPlanResult(false, null, "La solicitud fue borrada en Buk: requiere auditoría.");
        if (request.EmployeeId != plan.EmployeeId) return new VacationPlanResult(false, null, "La solicitud pertenece a otro colaborador.");

        if (!unrestricted)
        {
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (!employeeIds.Contains(plan.EmployeeId)) return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
        }

        var overlap = await db.VacationPlans.AnyAsync(candidate => candidate.Id != planId
            && candidate.EmployeeId == plan.EmployeeId
            && candidate.FechaInicioPropuesta <= request.EndDate
            && candidate.FechaFinPropuesta >= request.StartDate, cancellationToken);
        if (overlap) return new VacationPlanResult(false, null, "Al ajustar, el plan se cruzaría con otro plan del colaborador.");

        var inicioAnterior = plan.FechaInicioPropuesta;
        var finAnterior = plan.FechaFinPropuesta;
        plan.FechaInicioPropuesta = request.StartDate;
        plan.FechaFinPropuesta = request.EndDate;
        plan.DiasPropuestos = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
        plan.Estado = VacationPlanStatus.Confirmado;
        plan.DesgloseBolsas = await DesgloseBolsasAsync(
            db, plan.EmployeeId, request.StartDate, plan.DiasPropuestos, plan.Id, cancellationToken);
        plan.UpdatedAt = clock.UtcStamp();
        await db.SaveChangesAsync(cancellationToken);

        // El ajuste mueve el plan: se refrescan tanto los meses viejos como los nuevos.
        var desde = inicioAnterior < request.StartDate ? inicioAnterior : request.StartDate;
        var hasta = finAnterior > request.EndDate ? finAnterior : request.EndDate;
        RefrescarSnapshotEnSegundoPlano(plan.EmployeeId, desde, hasta);

        return new VacationPlanResult(true, plan.Id);
    }

    public async Task<VacationPlanResult> VincularSolicitudAMatrizAsync(
        int bossEmployeeId,
        int vacationId,
        bool unrestricted,
        string? createdByEmail = null,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var request = await db.VacationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.VacationId == vacationId, cancellationToken);
        if (request is null) return new VacationPlanResult(false, null, "La solicitud ya no existe.");
        if (request.RequiereAuditoria == true) return new VacationPlanResult(false, null, "La solicitud fue borrada en Buk: requiere auditoría.");
        if (request.Status == "rejected") return new VacationPlanResult(false, null, "La solicitud está rechazada en Buk.");

        if (!unrestricted)
        {
            var employeeIds = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            if (!employeeIds.Contains(request.EmployeeId)) return new VacationPlanResult(false, null, "El colaborador no está en tu equipo.");
        }

        var alreadyLinked = await db.VacationPlans.AnyAsync(candidate => candidate.EmployeeId == request.EmployeeId
            && candidate.FechaInicioPropuesta == request.StartDate
            && candidate.FechaFinPropuesta == request.EndDate, cancellationToken);
        if (alreadyLinked) return new VacationPlanResult(false, null, "Ya existe un plan con las mismas fechas de esa solicitud.");

        var now = clock.UtcStamp();
        var dias = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
        var plan = new VacationPlan
        {
            EmployeeId = request.EmployeeId,
            FechaInicioPropuesta = request.StartDate,
            FechaFinPropuesta = request.EndDate,
            DiasPropuestos = dias,
            Estado = VacationPlanStatus.Confirmado,
            DesgloseBolsas = await DesgloseBolsasAsync(db, request.EmployeeId, request.StartDate, dias, null, cancellationToken),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByEmail = string.IsNullOrWhiteSpace(createdByEmail) ? null : createdByEmail.Trim(),
            CreatedByEmployeeId = bossEmployeeId > 0 ? bossEmployeeId : null
        };
        db.VacationPlans.Add(plan);
        await db.SaveChangesAsync(cancellationToken);
        RefrescarSnapshotEnSegundoPlano(request.EmployeeId, request.StartDate, request.EndDate);

        return new VacationPlanResult(true, plan.Id);
    }

    public async Task<VacationMatrizDto> GetMatrizAsync(int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default)
    {
        var balances = await GetBalancesAsync(bossEmployeeId, unrestricted, cancellationToken);

        var now = clock.PeruToday();
        var firstMonth = new DateOnly(now.Year, now.Month, 1);
        var windowEnd = firstMonth.AddMonths(4).AddDays(-1);
        var culture = CultureInfo.GetCultureInfo("es-PE");
        var months = Enumerable.Range(0, 4).Select(offset =>
        {
            var start = firstMonth.AddMonths(offset);
            var name = culture.DateTimeFormat.GetMonthName(start.Month);
            return new VacationMatrizMonthDto(start.Year, start.Month, $"{char.ToUpper(name[0], culture)}{name[1..]} {start.Year}");
        }).ToList();

        if (balances.Count == 0) return new VacationMatrizDto(months, []);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employeeIds = balances.Select(balance => balance.EmployeeId).ToArray();

        // Datos de antigüedad y devengo anual: la matriz de devengo los usa para prorratear el
        // primer año y fijar el tope de acumulación. No intervienen en el FIFO ni el vencimiento.
        // Se reutiliza el equipo cacheado (mismos empleados y filtros) en vez de releer Empleados.
        var accrualEmployees = (await GetTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken))
            .ToDictionary(employee => employee.EmployeeId);

        // Auto-conciliación y auto-limpieza antes de pintar: toda solicitud vigente tiene su plan
        // exacto en verde y todo plan cuya solicitud fue borrada en Buk desaparece.
        await VacationPlanReconciler.ReconcileAsync(db, employeeIds, clock, cancellationToken);

        // Solicitudes reales de Buk (IDs positivos) vigentes desde el inicio de la ventana: se pintan las que caen en ella
        // y todas sirven para confirmar planes, aunque el plan sea posterior a la ventana visible.
        // Las borradas en Buk (RequiereAuditoria) no se cargan: no deben aparecer en la matriz ni confirmar planes.
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId)
                && request.VacationId > 0
                && request.Status != "rejected"
                && request.Status != "cancelled"
                && request.Status != "canceled"
                && request.RequiereAuditoria != true
                && request.EndDate >= firstMonth)
            .ToListAsync(cancellationToken);

        var plans = await db.VacationPlans
            .Include(plan => plan.CreatedByEmployee)
            .Where(plan => employeeIds.Contains(plan.EmployeeId) && plan.FechaFinPropuesta >= firstMonth)
            .ToListAsync(cancellationToken);

        // Planificados con fecha: solicitudes de Buk aún no aprobadas (aunque la fecha ya haya pasado:
        // quedaron consumidas de facto y solo falta la edición formal) y planes locales pendientes de
        // registrar en Buk. Se guardan como ítems (fin de goce, días) porque la cobertura exige que el
        // plan TERMINE antes o el mismo día del vencimiento del tramo: planificar después de la fecha
        // crítica no cubre el riesgo. No depende de la ventana visible y excluye borradas y aprobadas
        // (estas ya descuentan del saldo).
        var bukPlanItems = (await db.VacationRequests
                .AsNoTracking()
                .Where(request => employeeIds.Contains(request.EmployeeId) && request.VacationId > 0
                    && request.Status != "approved" && request.Status != "rejected"
                    && request.Status != "cancelled" && request.Status != "canceled"
                    && request.RequiereAuditoria != true)
                .Select(request => new { request.EmployeeId, request.EndDate, request.CalendarDays })
                .ToListAsync(cancellationToken))
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(item => item.EndDate)
                    .Select(item => (End: item.EndDate, Days: item.CalendarDays))
                    .ToList());

        // Los planes pendientes se cuentan en días calendario, igual que los vencimientos.
        var localPlanItems = plans
            .Where(plan => plan.Estado == VacationPlanStatus.Pendiente)
            .GroupBy(plan => plan.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(plan => plan.FechaFinPropuesta)
                    .Select(plan => (End: plan.FechaFinPropuesta,
                        Days: (decimal)(plan.FechaFinPropuesta.DayNumber - plan.FechaInicioPropuesta.DayNumber + 1)))
                    .ToList());

        // RESET 4 CAPAS: el riesgo por vencer sale de C4 (Vacaciones_LedgerFinal), no de la eliminada
        // Vacaciones_Periodos: bolsas Legales con saldo pendiente cuyo MaximoGoce cae antes de los
        // 6 meses. El embudo (SLA) sigue usando solo la ventana crítica (< 3 meses); los tramos de
        // 4-6 meses viajan clasificados como "alerta" para pintar su mes en AMARILLO, sin romper el
        // semáforo rojo. Los vencidos y acumulados no tienen tramo propio: se imputan al mes actual.
        var criticalLimit = now.AddMonths(3);
        var alertLimit = now.AddMonths(6);
        var c4RiskTranches = (await db.LedgerFinales
                .AsNoTracking()
                .Where(row => employeeIds.Contains(row.EmployeeId)
                              && row.BagType == VacationLedgerCategory.Legales
                              && row.PendingBalance > 0
                              && row.MaxUseDate != null)
                .Select(row => new { row.EmployeeId, row.MaxUseDate, row.PendingBalance })
                .ToListAsync(cancellationToken))
            .Where(row => row.MaxUseDate is { } fecha && fecha >= now && fecha < alertLimit)
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(row => row.MaxUseDate)
                    .Select(row => (Expiration: row.MaxUseDate!.Value,
                        Days: row.PendingBalance,
                        Level: row.MaxUseDate!.Value < criticalLimit ? LevelCritico : LevelAlerta))
                    .ToList());

        var rows = new List<VacationMatrizRowDto>();
        foreach (var balance in balances)
        {
            // Separación por antigüedad (regla del portal): quien aún no cumple el año está en su
            // primer periodo (Ganadas = 0, no tiene un periodo completo ganado) y NO entra en la
            // Matriz de Riesgo ni en la de Devengo: se gestiona en la Matriz de Adelantos.
            var seniorityEmployee = accrualEmployees.GetValueOrDefault(balance.EmployeeId);
            var esPrimerPeriodo = seniorityEmployee?.HireDate is { } hire && now < hire.AddYears(1);

            var blocks = BuildBlocks(
                requests.Where(request => request.EmployeeId == balance.EmployeeId && request.StartDate <= windowEnd).ToList(),
                plans.Where(plan => plan.EmployeeId == balance.EmployeeId && plan.FechaInicioPropuesta <= windowEnd).ToList());

            // Aprobadas y ya transcurridas: pasan a estado "gozado" (celeste) en lugar de ocultarse.
            // Se evalúa por tramo mensual: un plan que cruza de mes goza primero el tramo terminado.
            // El plan auto-conciliado permanece en la base para que el snapshot cuadre.
            blocks = SplitBlocksByMonth(blocks, firstMonth, windowEnd);
            blocks = [.. blocks
                .Select(block => block.Kind == "consolidado" && block.EndDate <= now ? block with { Kind = "gozado" } : block)];

            // Cobertura separada: lo que ya existe en Buk (solicitudes aún no aprobadas) y lo que
            // solo está como plan local. Las aprobadas ya las descontó el FIFO del saldo, así que no
            // cubren riesgo residual. Se prioriza Buk y luego los planes locales.
            var bukItems = bukPlanItems.GetValueOrDefault(balance.EmployeeId, []);
            var localItems = localPlanItems.GetValueOrDefault(balance.EmployeeId, []);

            // Tramos de riesgo del mes a mes: Vencidos y Acumulados van al MES ACTUAL (su fecha crítica
            // ya pasó: son riesgo inminente que debe resolverse ya) y los por vencer salen de C4 con su
            // MaximoGoce: en ROJO los críticos (< 3 meses) y en AMARILLO los "Altos" (4-6 meses).
            var overdueDays = balance.DaysVencido + balance.DiasAcumulados;
            var riskTranches = new List<(DateOnly Expiration, decimal Days, string Level)>();
            if (overdueDays > 0m)
            {
                riskTranches.Add((now, overdueDays, LevelCritico));
            }
            riskTranches.AddRange(c4RiskTranches.GetValueOrDefault(balance.EmployeeId, []));

            // Vencimiento que limita la planificación: el tramo de riesgo más próximo.
            var limitExpiration = riskTranches.Count > 0 ? riskTranches[0].Expiration : (DateOnly?)null;

            var merged = riskTranches
                .GroupBy(tranche => (tranche.Expiration.Year, tranche.Expiration.Month))
                .Select(group => new VacationMatrizExpirationDto(group.Key.Year, group.Key.Month, group.Sum(tranche => tranche.Days)))
                .ToList();

            // Cobertura FIFO con regla de fecha: un plan/solicitud solo cubre un tramo si su goce
            // TERMINA a más tardar el día del vencimiento (decisión de negocio: planificar después de
            // la fecha crítica no cubre). Buk primero, luego los planes locales; lo que sobra de cada
            // tramo es lo que sigue en riesgo.
            var bukCursor = 0;
            var localCursor = 0;
            var bukCoveredByMonth = new Dictionary<(int Year, int Month), decimal>();
            var coveredByMonth = new Dictionary<(int Year, int Month), decimal>();
            var tranchesByMonth = new Dictionary<(int Year, int Month), List<VacationMatrizRiskExpirationDto>>();
            // Acumulado del mes solo para la ventana alta (4-6 meses): la celda se pinta amarillo
            // con estos números; los críticos se derivan restando el total.
            var alertaByMonth = new Dictionary<(int Year, int Month), (decimal Expiring, decimal Covered, decimal Buk, decimal Remaining)>();

            foreach (var (expiration, days, level) in riskTranches)
            {
                var remaining = days;

                var bukCovered = TakeCoverage(bukItems, ref bukCursor, expiration, remaining);
                remaining -= bukCovered;

                var localCovered = TakeCoverage(localItems, ref localCursor, expiration, remaining);
                remaining -= localCovered;

                var key = (expiration.Year, expiration.Month);

                bukCoveredByMonth[key] = bukCoveredByMonth.GetValueOrDefault(key) + bukCovered;
                coveredByMonth[key] = coveredByMonth.GetValueOrDefault(key) + bukCovered + localCovered;

                if (!tranchesByMonth.TryGetValue(key, out var list))
                {
                    list = [];
                    tranchesByMonth[key] = list;
                }

                list.Add(new VacationMatrizRiskExpirationDto(expiration, days, remaining, level));

                if (level == LevelAlerta)
                {
                    var (alertExpiring, alertCovered, alertBuk, alertRemaining) = alertaByMonth.GetValueOrDefault(key);
                    alertaByMonth[key] = (alertExpiring + days,
                        alertCovered + bukCovered + localCovered,
                        alertBuk + bukCovered,
                        alertRemaining + remaining);
                }
            }

            // Días planificados (escalar del popover): SOLO los que realmente cubrieron un tramo de
            // riesgo con la regla estricta (goce termina ≤ vencimiento). Un plan posterior a la fecha
            // crítica no descuenta: el popup y el semáforo mensual cuentan la misma historia.
            // La cobertura de los tramos "Altos" (4-6 meses) se excluye: el SLA (PendientesPorPlanificar)
            // se mide solo contra Vencidos + Acumulados + Críticos, igual que la columna Prioridad.
            var alertPlanned = alertaByMonth.Values.Sum(entry => entry.Covered);
            var planned = Math.Max(0m, coveredByMonth.Values.Sum() - alertPlanned);

            var risks = months.Select(month =>
            {
                var key = (month.Year, month.Month);
                var tranches = tranchesByMonth.GetValueOrDefault(key) ?? [];
                var expiring = tranches.Sum(tranche => tranche.Days);
                var covered = coveredByMonth.GetValueOrDefault(key);
                var bukCovered = bukCoveredByMonth.GetValueOrDefault(key);
                var remaining = tranches.Sum(tranche => tranche.RemainingDays);
                var (alertExpiring, alertCovered, alertBuk, alertRemaining) = alertaByMonth.GetValueOrDefault(key);

                // Drill-down de la cabecera: quién tiene riesgo este mes y cómo va su cobertura.
                IReadOnlyList<VacationMatrizRiskDetailDto> details = expiring <= 0
                    ? []
                    : [new VacationMatrizRiskDetailDto(
                        balance.EmployeeId,
                        balance.FullName,
                        expiring,
                        (tranches.FirstOrDefault(tranche => tranche.RemainingDays > 0) ?? tranches[0]).Date,
                        covered,
                        bukCovered,
                        remaining,
                        tranches)];

                return new VacationMatrizMonthRiskDto(
                    month.Year, month.Month, expiring, covered, remaining, bukCovered, details,
                    alertExpiring, alertCovered, alertBuk, alertRemaining);
            }).ToList();

            rows.Add(new VacationMatrizRowDto(
                balance.EmployeeId, balance.FullName, balance.Email,
                balance.EmployeeId == bossEmployeeId,
                balance.DaysPending, balance.UpcomingExpiration ?? limitExpiration,
                balance.RequiresAudit, balance.HasActiveRequests,
                blocks, merged, planned,
                // SLA de la matriz: solo críticos (< 3 meses). Los "Altos" viajan en DaysAlerta:
                // pintan su mes en amarillo pero no rompen el semáforo rojo.
                balance.DaysCritico,
                limitExpiration,
                balance.Priority,
                risks,
                balance.DaysVencido,
                balance.DiasPrioritarios,
                balance.DiasHistoricosPrioritarios,
                balance.PrioridadVencimiento,
                balance.DiasAcumulados,
                balance.DaysAlerta,
                esPrimerPeriodo));
        }

        rows = [.. rows.OrderByDescending(row => row.IsBoss).ThenBy(row => row.FullName, StringComparer.CurrentCultureIgnoreCase)];

        // Matrices de Riesgo y Devengo: solo colaboradores con más de un periodo vacacional
        // (cumplieron el año). Los del primer periodo se construyen aparte, con su devengo
        // proporcional, en la Matriz de Adelantos. Solo lectura: nada de esto crea planificaciones.
        var accrualRows = BuildAccrualRows([.. rows.Where(row => !row.EsPrimerPeriodo)], accrualEmployees, months, now);
        var adelantoRows = await BuildAdelantoRowsAsync(db, rows, accrualEmployees, now, cancellationToken);
        return new VacationMatrizDto(months, rows, accrualRows, adelantoRows);
    }

    /// <summary>
    /// Consume días comprometidos para cubrir un tramo: solo cuentan los ítems cuyo goce termina a más
    /// tardar la fecha de vencimiento (regla de negocio: planificar DESPUÉS de la fecha crítica no
    /// cubre). Ítems y tramos vienen ordenados por fecha, así que un cursor recorre la lista sin
    /// reutilizar días; el sobrante de un ítem queda disponible para el siguiente vencimiento.
    /// </summary>
    private static decimal TakeCoverage(
        List<(DateOnly End, decimal Days)> items,
        ref int cursor,
        DateOnly expiration,
        decimal want)
    {
        var taken = 0m;
        while (cursor < items.Count && taken < want && items[cursor].End <= expiration)
        {
            var take = Math.Min(items[cursor].Days, want - taken);
            taken += take;
            items[cursor] = (items[cursor].End, items[cursor].Days - take);
            if (items[cursor].Days <= 0m)
            {
                cursor++;
            }
        }

        return taken;
    }

    /// <summary>
    /// Desglose FIFO de un plan propuesto sobre el Historial Corregido (C4), en el orden de consumo
    /// del motor: Vencidas (saldo purgado del convenio) → Acumuladas (convenio vigente) → Por Vencer
    /// (bolsas Legales que caducan en menos de 3 meses) → Disponibles/Truncas (el resto del saldo).
    /// Los días que exceden el saldo total se devuelven en <see cref="VacationPlanFifoBreakdownDto.DiasSinSaldo"/>.
    /// Solo lectura: no reserva ni descuenta nada.
    /// </summary>
    public async Task<VacationPlanFifoBreakdownDto> GetPlanFifoBreakdownAsync(
        int employeeId,
        decimal dias,
        CancellationToken cancellationToken = default)
    {
        var today = clock.PeruToday();
        var criticalLimit = today.AddMonths(3);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId)
            .Select(row => new { row.BagType, row.PendingBalance, row.AccumulatedDays, row.MaxUseDate })
            .ToListAsync(cancellationToken);

        var vencidas = rows
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => Math.Max(0m, row.PendingBalance - row.AccumulatedDays));
        var acumuladas = rows.Sum(row => Math.Max(0m, row.AccumulatedDays));
        var porVencer = rows
            .Where(row => row.BagType == VacationLedgerCategory.Legales
                          && row.PendingBalance > 0m
                          && row.MaxUseDate is { } fecha && fecha >= today && fecha < criticalLimit)
            .Sum(row => row.PendingBalance);
        var disponibles = Math.Max(0m,
            rows.Sum(row => Math.Max(0m, row.PendingBalance)) - vencidas - acumuladas - porVencer);

        var remaining = Math.Max(0m, dias);
        var useVencidas = Math.Min(vencidas, remaining);
        remaining -= useVencidas;
        var useAcumuladas = Math.Min(acumuladas, remaining);
        remaining -= useAcumuladas;
        var usePorVencer = Math.Min(porVencer, remaining);
        remaining -= usePorVencer;
        var useDisponibles = Math.Min(disponibles, remaining);
        remaining -= useDisponibles;

        return new VacationPlanFifoBreakdownDto(useVencidas, useAcumuladas, usePorVencer, useDisponibles, remaining);
    }

    /// <summary>
    /// Contexto del modal de planificación. Reutiliza la fila de la Matriz de Riesgo (misma fuente que
    /// el popover "Detalle de saldo") para los días por bolsa, y el Historial C4 solo para la fecha de
    /// vencimiento más próxima de cada bolsa. No descuenta nada.
    /// </summary>
    public async Task<VacationPlanContextDto?> GetPlanContextAsync(
        int bossEmployeeId,
        int targetEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        var matriz = await GetMatrizAsync(bossEmployeeId, unrestricted, cancellationToken);
        var row = matriz.Rows.FirstOrDefault(candidate => candidate.EmployeeId == targetEmployeeId);
        if (row is null) return null;

        var today = clock.PeruToday();
        var criticalLimit = today.AddMonths(3);
        var alertLimit = today.AddMonths(6);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var ledgerRows = await db.LedgerFinales.AsNoTracking()
            .Where(candidate => candidate.EmployeeId == targetEmployeeId)
            .Select(candidate => new { candidate.BagType, candidate.PendingBalance, candidate.AccumulatedDays, candidate.MaxUseDate })
            .ToListAsync(cancellationToken);

        static DateOnly? FirstDate(IEnumerable<DateOnly?> dates)
        {
            var values = dates.Where(date => date.HasValue).Select(date => date!.Value).ToList();
            return values.Count == 0 ? null : values.Min();
        }

        var vencidasDate = FirstDate(ledgerRows
            .Where(candidate => candidate.BagType == VacationLedgerCategory.LegalesVencidas
                                && Math.Max(0m, candidate.PendingBalance - candidate.AccumulatedDays) > 0m)
            .Select(candidate => candidate.MaxUseDate));
        var acumuladasDate = FirstDate(ledgerRows
            .Where(candidate => candidate.AccumulatedDays > 0m)
            .Select(candidate => candidate.MaxUseDate));
        var porVencerDate = FirstDate(ledgerRows
            .Where(candidate => candidate.BagType == VacationLedgerCategory.Legales
                                && candidate.PendingBalance > 0m
                                && candidate.MaxUseDate is { } fecha && fecha >= today && fecha < criticalLimit)
            .Select(candidate => candidate.MaxUseDate));
        var altoDate = FirstDate(ledgerRows
            .Where(candidate => candidate.BagType == VacationLedgerCategory.Legales
                                && candidate.PendingBalance > 0m
                                && candidate.MaxUseDate is { } fecha && fecha >= criticalLimit && fecha < alertLimit)
            .Select(candidate => candidate.MaxUseDate));

        IReadOnlyList<VacationPlanBucketDto> buckets =
        [
            new("vencidas", "Vencidas (Caja B)", row.DaysVencido, vencidasDate),
            new("acumuladas", "Acumuladas (Convenios)", row.DiasAcumulados, acumuladasDate),
            new("por_vencer", "Por vencer (< 3 meses)", row.DaysPorVencer, porVencerDate),
            new("alto", "Por vencer (4-6 meses)", row.DaysAlerta, altoDate),
            new("disponibles", "Disponibles / Truncas", row.DiasDisponibles, null)
        ];

        return new VacationPlanContextDto(
            buckets,
            row.DaysPlanned,
            row.DiasEnRiesgo,
            row.PendientesPorPlanificar,
            row.LimitExpiration,
            row.SaldoTotalBuk);
    }

    private const decimal DefaultAnnualVacationDays = 30m;

    /// <summary>Tope de acumulación definido por el negocio (regla del jefe).</summary>
    private const decimal AccrualCapDays = 30m;

    /// <summary>
    /// Matriz de devengo. El mes actual se calcula con devengo diario real
    /// (1/12 de día por día trabajado) y su saldo proyectado se ancla al saldo oficial de Buk,
    /// que ya incluye lo devengado y los días tomados a la fecha. Los meses futuros proyectan
    /// el mes completo (<c>días anuales / 12</c>) y descuentan los planes aún no aplicados.
    /// Los datos de Buk (FIFO y saldo) no se tocan.
    /// </summary>
    private static IReadOnlyList<VacationMatrizAccrualRowDto> BuildAccrualRows(
        IReadOnlyList<VacationMatrizRowDto> rows,
        IReadOnlyDictionary<int, Employee> employees,
        IReadOnlyList<VacationMatrizMonthDto> months,
        DateOnly today)
    {
        var result = new List<VacationMatrizAccrualRowDto>(rows.Count);

        foreach (var row in rows)
        {
            var employee = employees.GetValueOrDefault(row.EmployeeId);
            var annualDays = employee?.DiasVacacionesAnuales is > 0
                ? employee.DiasVacacionesAnuales.Value
                : DefaultAnnualVacationDays;
            var monthlyAccrual = RoundDays(annualDays / 12m);
            var hireDate = employee?.HireDate;
            var isProportional = hireDate is { } hire && today < hire.AddYears(1);
            var cells = new List<VacationMatrizAccrualCellDto>(months.Count);
            var currentBalance = RoundDays(row.DaysPending);
            // La bolsa prioritaria se consume antes que la normal; el excedente se mide solo
            // sobre la normal/trunca, nunca sobre el histórico ya descontado por Buk.
            var priorityPool = row.DiasPrioritarios;
            // Saldo de trabajo para los meses futuros. En el mes actual se ajusta restando los
            // planes pendientes, porque el saldo oficial de Buk todavía no los descuenta.
            var projectionBalance = currentBalance;

            foreach (var month in months)
            {
                var monthStart = new DateOnly(month.Year, month.Month, 1);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                var monthBlocks = row.Blocks
                    .Where(block => block.StartDate <= monthEnd && block.EndDate >= monthStart)
                    .ToList();

                var isCurrent = month.Year == today.Year && month.Month == today.Month;
                var earned = ComputeEarnedDays(employee, annualDays, monthStart, monthEnd, today);
                var taken = monthBlocks.Sum(block => block.CalendarDays);
                // Los días aprobados por Buk ya están restados del saldo FIFO: solo se proyecta
                // el descuento de lo que aún no descuenta (planes locales y solicitudes pendientes).
                var pendingTaken = monthBlocks.Where(IsPendingBlock).Sum(block => block.CalendarDays);
                var priorityConsumed = Math.Min(pendingTaken, priorityPool);
                priorityPool -= priorityConsumed;
                var pendingFromNormal = pendingTaken - priorityConsumed;

                decimal starting;
                decimal projected;

                if (isCurrent)
                {
                    // El saldo del mes actual es el saldo neto del ledger (normal/trunca). Ya
                    // incluye el devengo diario y los días tomados, así que no se vuelve a sumar.
                    starting = currentBalance;
                    projected = currentBalance;
                    projectionBalance = RoundDays(currentBalance - pendingFromNormal);
                }
                else
                {
                    starting = projectionBalance;
                    projected = RoundDays(projectionBalance + earned - pendingFromNormal);
                    projectionBalance = projected;
                }

                var need = RoundDays(Math.Max(0m, projected - AccrualCapDays));

                cells.Add(new VacationMatrizAccrualCellDto(
                    month.Year,
                    month.Month,
                    RoundDays(starting),
                    earned,
                    RoundDays(taken),
                    RoundDays(pendingTaken),
                    projected,
                    need,
                    isCurrent,
                    RoundDays(priorityConsumed)));
            }

            result.Add(new VacationMatrizAccrualRowDto(
                row.EmployeeId,
                row.FullName,
                row.Email,
                row.IsBoss,
                currentBalance,
                annualDays,
                monthlyAccrual,
                hireDate,
                isProportional,
                SeniorityLabel(hireDate, today),
                AccrualCapDays,
                cells,
                row.DiasPrioritarios,
                row.DiasHistoricosPrioritarios));
        }

        return result;
    }

    /// <summary>
    /// Matriz de Adelantos: los colaboradores en su primer periodo (aún no cumplen el año; en el
    /// maestro su campo Ganadas es 0 porque no tienen un periodo completo ganado). Truncos = devengo
    /// proporcional acumulado a la fecha, al mismo ritmo 1/12 de día por día trabajado que la Matriz
    /// de Devengo; Adelantadas = días cuyo goce ya terminó (todo consumo sin periodo completo es un
    /// adelanto); Proyectadas = planes y solicitudes pendientes de gozar en la ventana.
    /// Disponible = Truncos − Adelantadas − Proyectadas. Solo lectura: no crea ni modifica planes.
    /// </summary>
    private static async Task<IReadOnlyList<VacationMatrizAdelantoRowDto>> BuildAdelantoRowsAsync(
        IbrDbContext db,
        IReadOnlyList<VacationMatrizRowDto> rows,
        IReadOnlyDictionary<int, Employee> employees,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var firstPeriodRows = rows.Where(row => row.EsPrimerPeriodo).ToList();
        if (firstPeriodRows.Count == 0) return [];

        var firstIds = firstPeriodRows.Select(row => row.EmployeeId).ToArray();

        // Totales del maestro (C4): Ganadas = 0 confirma el primer periodo; Tomadas/Adelantadas
        // traen el consumo físico registrado en el Excel/Buk.
        var ledgerTotals = (await db.LedgerFinales
                .AsNoTracking()
                .Where(ledgerRow => firstIds.Contains(ledgerRow.EmployeeId))
                .GroupBy(ledgerRow => ledgerRow.EmployeeId)
                .Select(group => new
                {
                    EmployeeId = group.Key,
                    Ganadas = group.Sum(ledgerRow => ledgerRow.EarnedDays),
                    Tomadas = group.Sum(ledgerRow => ledgerRow.TakenDays),
                    Adelantadas = group.Sum(ledgerRow => ledgerRow.AdvancedDays)
                })
                .ToListAsync(cancellationToken))
            .ToDictionary(row => row.EmployeeId, row => (row.Ganadas, row.Tomadas, row.Adelantadas));

        // Días cuyo goce ya terminó según Buk (aunque el maestro aún no los refleje): se imputan
        // como adelanto porque el colaborador no tiene todavía un periodo completo ganado.
        var takenToDay = (await db.VacationRequests
                .AsNoTracking()
                .Where(request => firstIds.Contains(request.EmployeeId) && request.VacationId > 0
                    && request.Status != "rejected" && request.Status != "cancelled" && request.Status != "canceled"
                    && request.RequiereAuditoria != true && request.EndDate <= today)
                .Select(request => new { request.EmployeeId, request.CalendarDays })
                .ToListAsync(cancellationToken))
            .GroupBy(request => request.EmployeeId)
            .ToDictionary(group => group.Key, group => group.Sum(request => request.CalendarDays));

        var result = new List<VacationMatrizAdelantoRowDto>(firstPeriodRows.Count);
        foreach (var row in firstPeriodRows)
        {
            var employee = employees.GetValueOrDefault(row.EmployeeId);
            var hireDate = employee?.HireDate;
            var annualDays = employee?.DiasVacacionesAnuales is > 0
                ? employee.DiasVacacionesAnuales.Value
                : DefaultAnnualVacationDays;

            // Truncos: devengo proporcional del periodo en curso (desde el ingreso mientras no
            // se cumple el año). El cese recorta el tramo, igual que en ComputeEarnedDays.
            var truncos = 0m;
            if (hireDate is { } hire)
            {
                var periodEnd = employee?.FechaCese is { } cese && cese < today ? cese : today;
                if (periodEnd >= hire)
                {
                    var workedDays = periodEnd.DayNumber - hire.DayNumber + 1;
                    truncos = RoundDays(workedDays * annualDays / 360m);
                }
            }

            var totals = ledgerTotals.GetValueOrDefault(row.EmployeeId);
            var tomadas = Math.Max(totals.Tomadas, takenToDay.GetValueOrDefault(row.EmployeeId));
            // Sin periodo completo ganado, todo lo gozado es adelanto: el mayor entre lo que
            // separó el maestro (Adelantadas) y el consumo físico confirmado.
            var adelantadas = Math.Max(totals.Adelantadas, tomadas);

            // Proyecciones: bloques (planes locales y solicitudes) que aún no terminan de gozarse.
            var proyectadas = RoundDays(row.Blocks
                .Where(block => block.EndDate >= today)
                .Sum(block => block.CalendarDays));

            var disponible = RoundDays(truncos - adelantadas - proyectadas);

            result.Add(new VacationMatrizAdelantoRowDto(
                row.EmployeeId,
                row.FullName,
                row.Email,
                row.IsBoss,
                hireDate,
                SeniorityLabel(hireDate, today),
                RoundDays(totals.Ganadas),
                truncos,
                RoundDays(adelantadas),
                proyectadas,
                disponible));
        }

        return result;
    }

    /// <summary>
    /// Devengo del mes: 1/12 de día por día trabajado. En el mes actual solo cuenta hasta hoy;
    /// en meses pasados, los días trabajados en el mes; en meses futuros, el mes completo
    /// (<c>días anuales / 12</c>). El ingreso y el cese recortan el tramo.
    /// </summary>
    private static decimal ComputeEarnedDays(
        Employee? employee,
        decimal annualDays,
        DateOnly monthStart,
        DateOnly monthEnd,
        DateOnly today)
    {
        // Equivale a 1/12 de día por día trabajado cuando el devengo anual es 30 días.
        var dailyAccrual = annualDays / 360m;
        var start = monthStart;
        var end = monthEnd;

        if (employee?.HireDate is { } hire && hire > start) start = hire;
        if (employee?.FechaCese is { } cese && cese < end) end = cese;

        if (monthEnd < today)
        {
            if (end < start) return 0m;
            var workedDays = end.DayNumber - start.DayNumber + 1;
            return RoundDays(workedDays * dailyAccrual);
        }

        if (monthStart <= today && today <= monthEnd)
        {
            var currentEnd = today;
            if (employee?.FechaCese is { } ceseActual && ceseActual < currentEnd) currentEnd = ceseActual;
            if (currentEnd < start) return 0m;

            var workedDays = currentEnd.DayNumber - start.DayNumber + 1;
            return RoundDays(workedDays * dailyAccrual);
        }

        if (end < start) return 0m;

        var totalDays = monthEnd.DayNumber - monthStart.DayNumber + 1;
        var workedFutureDays = end.DayNumber - start.DayNumber + 1;
        return workedFutureDays >= totalDays
            ? RoundDays(annualDays / 12m)
            : RoundDays(workedFutureDays * dailyAccrual);
    }

    /// <summary>Bloque que todavía no descuenta el saldo FIFO: plan local o solicitud de Buk sin aprobar.</summary>
    private static bool IsPendingBlock(VacationMatrizBlockDto block) =>
        block.Kind is "plan" or "ejecutado"
        || (block.Kind == "consolidado"
            && !string.Equals(block.BukStatus, "approved", StringComparison.OrdinalIgnoreCase));

    private static string SeniorityLabel(DateOnly? hireDate, DateOnly today)
    {
        if (hireDate is not { } hire) return "Antigüedad no registrada";
        if (today < hire.AddYears(1)) return "Menos de 1 año (proporcional)";

        var years = today.Year - hire.Year;
        if (today < hire.AddYears(years)) years--;
        return years == 1 ? "1 año de antigüedad" : $"{years} años de antigüedad";
    }

    private static decimal RoundDays(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static bool MatchesPlan(VacationRequest request, VacationPlan plan) =>
        request.EmployeeId == plan.EmployeeId
        && request.StartDate == plan.FechaInicioPropuesta
        && request.EndDate == plan.FechaFinPropuesta
        && request.RequiereAuditoria != true;

    /// <summary>
    /// Bloques de la matriz con cuatro estados visuales:
    /// <c>plan</c> (azul punteado, el jefe lo planificó y aún no está en Buk),
    /// <c>ejecutado</c> (azul sólido, existe en Buk pero aún no está approved: submitted/pre_approved;
    /// no resta saldo en C4),
    /// <c>consolidado</c> (verde, approved en Buk) y
    /// <c>gozado</c> (celeste, consolidado cuyo goce ya terminó; lo marca GetMatrizAsync por tramo).
    /// La auto-conciliación ya dejó un plan exacto por cada solicitud vigente; el bloque de respaldo
    /// evita que una solicitud recién sincronizada aparezca como huérfana si el plan aún no se guardó.
    /// </summary>
    private static List<VacationMatrizBlockDto> BuildBlocks(List<VacationRequest> bukRequests, List<VacationPlan> plans)
    {
        var blocks = new List<VacationMatrizBlockDto>();
        var used = new HashSet<int>();

        // 1) Coincidencia exacta de fechas: el plan queda confirmado por la solicitud.
        var exact = new Dictionary<int, VacationRequest>();
        foreach (var plan in plans)
        {
            var request = bukRequests.FirstOrDefault(candidate => !used.Contains(candidate.VacationId) && MatchesPlan(candidate, plan));
            if (request is null) continue;
            exact[plan.Id] = request;
            used.Add(request.VacationId);
        }

        foreach (var plan in plans)
        {
            if (exact.TryGetValue(plan.Id, out var confirmed))
            {
                blocks.Add(PlanBlock(BlockKindFor(confirmed), plan, confirmed, confirmed));
                continue;
            }

            // Sin solicitud exacta: es un plan del jefe que todavía no existe en Buk.
            blocks.Add(PlanBlock("plan", plan, null, null));
        }

        // 2) Respaldo: una solicitud vigente sin plan se pinta directamente con su estado real.
        //    No se ofrece "Vincular": la siguiente pasada la persiste como plan auto-conciliado.
        blocks.AddRange(bukRequests
            .Where(request => !used.Contains(request.VacationId))
            .Select(request => new VacationMatrizBlockDto(
                BlockKindFor(request),
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                request.WorkingDays,
                request.VacationId,
                request.Status,
                request.RequestedAt,
                request.ApprovedAt,
                false,
                null,
                VacationPlanStatus.Confirmado,
                "Auto-conciliado desde Buk",
                null,
                "exacto",
                request.VacationId,
                request.StartDate,
                request.EndDate)));

        return [.. blocks.OrderBy(block => block.StartDate)];
    }

    /// <summary>
    /// Estado del bloque según la solicitud de Buk: estrictamente <c>approved</c> se confirma (verde);
    /// <c>submitted</c>/<c>pre_approved</c> (y cualquier estado sin aprobar) se pinta "ejecutado"
    /// (azul): existe en Buk pero no resta saldo en C4.
    /// </summary>
    private static string BlockKindFor(VacationRequest request) =>
        string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase) ? "consolidado" : "ejecutado";

    /// <summary>
    /// Parte cada bloque por mes: el bloque de junio de un plan 28/06–03/07 muestra 28–30/06 y
    /// 3 días, y el de julio 01–03/07 y 3 días. Los tramos conservan las fechas completas para el
    /// tooltip y <see cref="VacationMatrizBlockDto.SegmentCount"/> para dibujar el conector.
    /// </summary>
    private static List<VacationMatrizBlockDto> SplitBlocksByMonth(
        List<VacationMatrizBlockDto> blocks,
        DateOnly windowStart,
        DateOnly windowEnd)
    {
        var result = new List<VacationMatrizBlockDto>();

        foreach (var block in blocks)
        {
            var fullStart = block.StartDate;
            var fullEnd = block.EndDate;
            var start = fullStart < windowStart ? windowStart : fullStart;
            var end = fullEnd > windowEnd ? windowEnd : fullEnd;

            if (end < start) continue;

            var segments = new List<(DateOnly Start, DateOnly End)>();
            var month = new DateOnly(start.Year, start.Month, 1);

            while (month <= end)
            {
                var monthEnd = month.AddMonths(1).AddDays(-1);
                var segmentStart = start > month ? start : month;
                var segmentEnd = end < monthEnd ? end : monthEnd;

                if (segmentEnd >= segmentStart)
                {
                    segments.Add((segmentStart, segmentEnd));
                }

                month = month.AddMonths(1);
            }

            if (segments.Count <= 1 && start == fullStart && end == fullEnd)
            {
                result.Add(block);
                continue;
            }

            for (var index = 0; index < segments.Count; index++)
            {
                var (segmentStart, segmentEnd) = segments[index];

                result.Add(block with
                {
                    StartDate = segmentStart,
                    EndDate = segmentEnd,
                    CalendarDays = segmentEnd.DayNumber - segmentStart.DayNumber + 1,
                    WorkingDays = segmentEnd.DayNumber - segmentStart.DayNumber + 1,
                    FullStartDate = fullStart,
                    FullEndDate = fullEnd,
                    SegmentIndex = index + 1,
                    SegmentCount = segments.Count
                });
            }
        }

        return [.. result
            .OrderBy(block => block.StartDate)
            .ThenBy(block => block.PlanId)
            .ThenBy(block => block.VacationId)];
    }

    private static VacationMatrizBlockDto PlanBlock(
        string kind,
        VacationPlan plan,
        VacationRequest? source,
        VacationRequest? match)
    {
        var calendarDays = plan.FechaFinPropuesta.DayNumber - plan.FechaInicioPropuesta.DayNumber + 1;

        return new VacationMatrizBlockDto(
            kind,
            plan.FechaInicioPropuesta,
            plan.FechaFinPropuesta,
            source?.CalendarDays ?? calendarDays,
            source?.CalendarDays ?? calendarDays,
            source?.VacationId,
            source?.Status,
            source?.RequestedAt,
            source?.ApprovedAt,
            false,
            plan.Id,
            plan.Estado,
            plan.Observaciones,
            plan.CreatedByEmployee?.FullName ?? plan.CreatedByEmail,
            source is null ? null : "exacto",
            match?.VacationId,
            match?.StartDate,
            match?.EndDate);
    }

    private async Task<List<Employee>> GetTeamEmployeesAsync(IbrDbContext db, int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken)
    {
        // El CTE de jerarquía y la lectura del equipo se repiten en filtros, balances y matriz.
        var cacheKey = $"vacations:team:{TeamScopeKey(bossEmployeeId, unrestricted)}";
        if (cache.TryGetValue(cacheKey, out List<Employee>? cached) && cached is not null)
        {
            return cached;
        }

        var team = await LoadTeamEmployeesAsync(db, bossEmployeeId, unrestricted, cancellationToken);
        cache.Set(cacheKey, team, TeamCacheDuration);
        return team;
    }

    private static async Task<List<Employee>> LoadTeamEmployeesAsync(IbrDbContext db, int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken)
    {
        if (unrestricted)
        {
            return await db.Employees
                .AsNoTracking()
                .Where(employee => employee.CompanyId == 2 && employee.Status == "activo")
                .ToListAsync(cancellationToken);
        }

        var ids = await GetTeamEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
        if (ids.Count == 0) return [];

        return await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId) && employee.Status == "activo" && employee.CompanyId == 2)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Ids del árbol del jefe (subordinados activos transitivos + él mismo).
    /// El CTE vive en <see cref="TeamHierarchy"/> para compartirlo con los indicadores.
    /// </summary>
    private static Task<List<int>> GetTeamEmployeeIdsAsync(IbrDbContext db, int bossEmployeeId, CancellationToken cancellationToken) =>
        TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> IsInScopeAsync(
        int bossEmployeeId,
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        if (bossEmployeeId <= 0 || employeeId <= 0) return false;
        if (bossEmployeeId == employeeId) return true;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var team = await TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
        return team.Contains(employeeId);
    }

    /// <summary>
    /// Nivel del dashboard (Normal, Por Vencer, Crítico). Devuelve null cuando el colaborador solo tiene
    /// días vencidos: el dashboard no los muestra porque ya no hay saldo por planificar.
    /// </summary>
    private static string? PlanningRiskLevel(VacationBalanceDto balance) =>
        balance.DaysCritico > 0 ? LevelCritico
        : balance.DaysAlerta > 0 ? LevelAlerta
        : balance.DaysVencido > 0 ? null
        : LevelNormal;

    /// <summary>
    /// Calcula el balance del colaborador desde el Historial Corregido (C4): los días disponibles
    /// salen de <c>SaldoPendiente</c>, la prioridad se decide con la regla del peor caso
    /// (Regularización &gt; Crítico &gt; Alto &gt; Normal) y los vencimientos se clasifican en
    /// ventanas de 3 y 6 meses.
    /// </summary>
    private static VacationBalanceDto ComputeBalanceFromLedger(
        Employee employee,
        IReadOnlyList<VacationLedgerFinal> ledger,
        List<VacationRequest> requests,
        bool requiresAudit,
        IReadOnlyDictionary<int, string> bosses,
        DateOnly today)
    {
        var priorityRows = ledger
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var expiredNet = ledger
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
            .Sum(row => Math.Max(0m, row.ExpiredDays - row.AccumulatedDays));
        var priorityRemaining = priorityRows.Sum(row => Math.Max(0m, row.PendingBalance - row.AccumulatedDays));
        var expiredReal = priorityRows.Count > 0 ? priorityRemaining : expiredNet;
        var accumulated = ledger.Sum(row => row.AccumulatedDays);
        var totalPending = ledger.Sum(row => row.PendingBalance);

        var criticalLimit = today.AddMonths(3);
        var alertLimit = today.AddMonths(6);
        decimal critical = 0, alert = 0, futureExpiration = 0;
        DateOnly? nextExpiration = null;
        DateOnly? upcomingExpiration = null;

        foreach (var row in ledger.Where(row => row.PendingBalance > 0))
        {
            if (row.MaxUseDate is not { } expiration || expiration < today) continue;

            // El vencimiento del periodo siempre cuenta para la columna «Vencimiento».
            if (nextExpiration is null || expiration < nextExpiration) nextExpiration = expiration;
            if (expiration <= alertLimit && (upcomingExpiration is null || expiration < upcomingExpiration))
            {
                upcomingExpiration = expiration;
            }

            // La bolsa prioritaria ya se informa como Vencidos (o Acumulados por convenio):
            // sus días no se vuelven a contar en «Por Vencer» para no duplicar el riesgo.
            if (string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            futureExpiration += row.PendingBalance;

            if (expiration < criticalLimit)
            {
                critical += row.PendingBalance;
            }
            else if (expiration <= alertLimit)
            {
                alert += row.PendingBalance;
            }
        }

        var soonToExpire = critical + alert;
        var priority = expiredReal > 0m
            ? LevelRegularizacion
            : accumulated > 0m || critical > 0m
                ? LevelCritico
                : alert > 0m ? LevelAlto : LevelNormal;
        var riskLevel = expiredReal > 0m
            ? LevelVencido
            : accumulated > 0m || critical > 0m ? LevelCritico
            : alert > 0m ? LevelAlerta : LevelNormal;

        var diasPrioritarios = priorityRows.Count > 0
            ? priorityRows.Sum(row => row.PendingBalance + row.AccumulatedDays)
            : expiredReal;
        var diasNormales = ledger
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.PendingBalance);
        var diasTruncas = ledger
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.TruncatedDays);
        var historicosPrioritarios = priorityRows.Sum(row => row.EarnedDays);
        var prioridadVencimiento = priorityRows
            .Where(row => row.PendingBalance + row.AccumulatedDays > 0 && row.MaxUseDate is not null)
            .Select(row => row.MaxUseDate)
            .Min();

        var preApprovedDays = requests
            .Where(request => request.Status == "pre_approved")
            .Sum(request => request.CalendarDays);
        var approvedDays = requests
            .Where(request => request.Status == "approved")
            .Sum(request => request.CalendarDays);
        var daysToNextExpiration = nextExpiration is { } next
            ? Math.Max(0, next.DayNumber - today.DayNumber)
            : (int?)null;

        return new VacationBalanceDto(
            employee.EmployeeId,
            employee.FullName,
            employee.Email,
            employee.BossId,
            employee.BossId is { } bossId ? bosses.GetValueOrDefault(bossId) : null,
            ledger.Sum(row => row.EarnedDays),
            Math.Max(0m, totalPending - diasPrioritarios),
            expiredReal,
            critical,
            alert,
            soonToExpire,
            nextExpiration,
            riskLevel,
            preApprovedDays,
            approvedDays,
            requiresAudit,
            upcomingExpiration,
            priority,
            daysToNextExpiration,
            futureExpiration,
            diasPrioritarios,
            diasNormales,
            diasTruncas,
            historicosPrioritarios,
            prioridadVencimiento,
            accumulated);
    }

    private static VacationBalanceDto ComputeBalance(
        Employee employee,
        List<VacationPeriod> periods,
        List<VacationRequest> requests,
        bool requiresAudit,
        IReadOnlyDictionary<int, string> bosses,
        int alertDays,
        int criticalDays,
        DateOnly today,
        IReadOnlyDictionary<int, VacationDefinition>? definitions = null,
        bool enableRegularizacion = true,
        DateOnly? cutoff = null,
        bool hasMasterLedger = false)
    {
        // Ledger maestro: tres bolsas. La prioritaria se consume primero y no se mezcla con la
        // normal; el total histórico se conserva solo para la nota de reconciliación.
        var fifo = VacationFifoEngine.Compute(periods, requests, definitions, today, cutoff, hasMasterLedger);
        var masterRows = fifo.Periods
            .Where(row => !row.EsAjuste
                          && string.Equals(row.Period.Origin, VacationPeriodOrigin.Master, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var diasPrioritarios = masterRows
            .Where(row => row.EsVencida || string.Equals(row.Period.BagType, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Remaining);
        var diasNormales = masterRows
            .Where(row => !row.EsVencida && string.Equals(row.Period.BagType, VacationBagType.Normal, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Remaining);
        var diasTruncas = masterRows
            .Where(row => string.Equals(row.Period.BagType, VacationBagType.Truncated, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Remaining);
        var historicosPrioritarios = masterRows
            .Where(row => row.EsVencida || string.Equals(row.Period.BagType, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Period.EarnedDays);
        var prioridadVence = masterRows
            .Where(row => (row.EsVencida || string.Equals(row.Period.BagType, VacationBagType.Priority, StringComparison.OrdinalIgnoreCase))
                          && row.Remaining > 0)
            .Select(row => VacationFifoEngine.EffectiveExpiration(row.Period))
            .Where(date => date is not null)
            .Min();

        // La bolsa prioritaria del ledger manda; sin ledger se conserva la Caja B de Buk.
        var vencido = hasMasterLedger
            ? diasPrioritarios
            : employee.SaldoLegalesVencidasBuk ?? fifo.VencidaNet;
        // El saldo de gestión es normal + trunca; la prioritaria se informa aparte.
        var pending = hasMasterLedger
            ? diasNormales + diasTruncas
            : employee.SaldoActualBuk ?? fifo.NormalNet;
        var preApprovedDays = requests
            .Where(request => request.Status == "pre_approved"
                              && (hasMasterLedger || !VacationFifoEngine.IsVencidaRequest(request, definitions)))
            .Sum(request => request.CalendarDays);

        decimal critico = 0, alerta = 0, futureExpirationDays = 0;
        DateOnly? nextExpiration = null;
        DateOnly? upcomingExpiration = null;
        DateOnly? nextFutureExpiration = null;

        // "Próx. a Vencer" y las alertas se calculan sobre el saldo normal/trunca del ledger;
        // la histórica prioritaria no se proyecta como vencimiento futuro.
        var upcomingRows = fifo.Periods
            .Where(row => !row.EsVencida && !row.EsAjuste)
            .Select(row => (Expiration: VacationFifoEngine.EffectiveExpiration(row.Period),
                Days: hasMasterLedger ? row.Remaining : row.Period.EarnedDays))
            .ToList();
        var upcomingPool = hasMasterLedger ? diasNormales + diasTruncas : employee.SaldoActualBuk;

        foreach (var (expiration, days) in UpcomingTranches(upcomingRows, upcomingPool, today))
        {
            // Saldo que vencerá más adelante, aunque todavía esté fuera de la ventana de alerta.
            futureExpirationDays += days;

            if (expiration <= today.AddDays(criticalDays))
            {
                critico += days;
            }
            else if (expiration <= today.AddDays(alertDays))
            {
                alerta += days;
            }

            if (nextExpiration is null || expiration < nextExpiration)
            {
                nextExpiration = expiration;
            }

            // Para la prioridad solo cuenta lo que aún no venció.
            if (nextFutureExpiration is null || expiration < nextFutureExpiration)
            {
                nextFutureExpiration = expiration;
            }

            if (expiration <= today.AddDays(alertDays)
                && (upcomingExpiration is null || expiration < upcomingExpiration))
            {
                upcomingExpiration = expiration;
            }
        }

        var level = vencido > 0 ? LevelVencido : critico > 0 ? LevelCritico : alerta > 0 ? LevelAlerta : LevelNormal;
        var priority = PriorityLevel(vencido, nextFutureExpiration, today, enableRegularizacion);
        // Días hasta el próximo vencimiento real del saldo, aunque caiga fuera de la ventana de alerta:
        // un "Alto" (4–6 meses) sí tiene fecha; lo que no tiene es días dentro de la ventana.
        var daysToNextExpiration = nextExpiration is { } proximo
            ? Math.Max(0, proximo.DayNumber - today.DayNumber)
            : (int?)null;

        return new VacationBalanceDto(
            employee.EmployeeId,
            employee.FullName,
            employee.Email,
            employee.BossId,
            employee.BossId is { } bossId ? bosses.GetValueOrDefault(bossId) : null,
            fifo.Generated,
            pending,
            vencido,
            critico,
            alerta,
            critico + alerta,
            nextExpiration,
            level,
            preApprovedDays,
             fifo.Consumed,
             requiresAudit,
             upcomingExpiration,
             priority,
             daysToNextExpiration,
             futureExpirationDays,
             diasPrioritarios,
             diasNormales,
             diasTruncas,
             historicosPrioritarios,
             prioridadVence);
    }

    /// <summary>
    /// Tramos del Saldo Restante Real de Buk para los periodos que aún no vencen:
    /// <list type="bullet">
    /// <item>Con <c>SaldoActualBuk</c>: base = total oficial − devengos vigentes sin vencimiento
    /// (truncas, administrativos). Se reparte desde el vencimiento más próximo; si la base
    /// excede la suma de devengos, el excedente se atribuye al más próximo.</item>
    /// <item>Sin stock: los <c>EarnedDays</c> crudos de cada periodo vigente (comportamiento
    /// del feed, antes de que existan los saldos sincronizados).</item>
    /// </list>
    /// Los periodos normales ya vencidos (transferidos a Def-16) quedan fuera: la Caja B se
    /// informa aparte y nunca como vencimiento futuro. El remanente del FIFO local no interviene.
    /// </summary>
    private static List<(DateOnly Expiration, decimal Days)> UpcomingTranches(
        IReadOnlyList<(DateOnly? Expiration, decimal Earned)> normalRows,
        decimal? saldoActualBuk,
        DateOnly today)
    {
        var usable = normalRows.Where(row => row.Earned > 0).ToList();
        var dated = usable
            .Where(row => row.Expiration is { } expiration && expiration >= today)
            .OrderBy(row => row.Expiration!.Value)
            .ToList();
        var noExpirationDays = usable.Where(row => row.Expiration is null).Sum(row => row.Earned);

        var pool = saldoActualBuk is { } total
            ? Math.Max(0, total - noExpirationDays)
            : dated.Sum(row => row.Earned);

        var tranches = new List<(DateOnly, decimal)>();
        foreach (var row in dated)
        {
            if (pool <= 0) break;
            var take = Math.Min(row.Earned, pool);
            pool -= take;
            tranches.Add((row.Expiration!.Value, take));
        }

        if (pool > 0 && tranches.Count > 0)
        {
            var (nearestDate, nearestDays) = tranches[0];
            tranches[0] = (nearestDate, nearestDays + pool);
        }

        return tranches;
    }

    /// <summary>
    /// Prioridad del colaborador con la regla del peor caso:
    /// 1) días vencidos → <c>regularizacion</c>;
    /// 2) días por vencer en menos de 3 meses (o acumulados) → <c>critico</c>;
    /// 3) días por vencer entre 3 y 6 meses → <c>alto</c>;
    /// 4) cualquier otro caso → <c>normal</c>.
    /// </summary>
    private static string PriorityLevel(decimal vencido, DateOnly? nextExpiration, DateOnly today, bool enableRegularizacion)
    {
        if (vencido > 0 && enableRegularizacion) return LevelRegularizacion;

        if (nextExpiration is { } expiration)
        {
            var months = MonthsBetween(today, expiration);
            if (months <= 3) return LevelCritico;
            if (months <= 6) return LevelAlto;
        }

        return LevelNormal;
    }

    /// <summary>Meses calendario entre dos fechas, descontando el día cuando aún no se cumple.</summary>
    private static int MonthsBetween(DateOnly from, DateOnly to)
    {
        var months = (to.Year - from.Year) * 12 + (to.Month - from.Month);
        if (to.Day < from.Day) months--;
        return Math.Max(0, months);
    }
}
