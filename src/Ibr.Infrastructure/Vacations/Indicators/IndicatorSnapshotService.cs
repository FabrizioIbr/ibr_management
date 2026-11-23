using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Ibr.Infrastructure.Vacations.Indicators;

/// <summary>
/// Calcula el embudo de planificación y lo guarda como foto mensual. No expone DTOs de UI:
/// el snapshot es el contrato con la vista y el histórico. Crea un DbContext por operación
/// (fábrica): la vista de indicadores y el recálculo en segundo plano conviven en el circuito.
/// </summary>
internal sealed class IndicatorSnapshotService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IVacationSettingsService settings) : IIndicatorSnapshotService
{
    /// <summary>Empresa cuyos colaboradores entran al indicador.</summary>
    private const int CompanyId = 2;

    /// <summary>
    /// Filas por transacción. Guardar miles de snapshots en un solo <c>SaveChanges</c> mantiene
    /// bloqueadas las tablas todo el cálculo; lotes de 100 liberan los bloqueos entre tandas.
    /// </summary>
    private const int SaveBatchSize = 100;

    /// <summary>Primer mes con indicadores: antes de noviembre 2026 el sistema no tiene serie útil.</summary>
    internal static readonly YearMonth PrimerMes = new(2026, 11);

    public async Task<SnapshotResult> CaptureAsync(int anio, int mes, SnapshotMode mode, CancellationToken cancellationToken = default)
    {
        if (anio is < 2000 or > 2100) throw new ArgumentOutOfRangeException(nameof(anio));
        if (mes is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(mes));

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var reportMonth = new YearMonth(anio, mes);
        var today = clock.PeruToday();
        var cerrado = reportMonth < YearMonth.Of(today);

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == CompanyId && employee.Status == "activo")
            .Select(employee => new { employee.EmployeeId, employee.AreaId, employee.CargoId, employee.BossId })
            .ToListAsync(cancellationToken);

        var employeeIds = employees.Select(employee => employee.EmployeeId).ToArray();
        if (employeeIds.Length == 0) return new SnapshotResult(anio, mes, 0, 0, 0, cerrado);

        // RESET 4 CAPAS: Vacaciones_Periodos eliminada; el snapshot se calcula sin desglose de
        // periodos (saldo = 0 hasta recablear el embudo sobre C1/C3/C4). Evita consultar tablas muertas.
        var periods = new List<VacationPeriod>();

        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        // El snapshot NO reconcilia planes: el sync de Buk ya dejó Planificacion_Vacaciones alineada.
        // Leer y calcular sin escribir en la tabla de planes evita bloquear la Matriz cuando el
        // usuario la tiene abierta. Si Buk no corrió, el snapshot refleja el último estado conocido.
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => employeeIds.Contains(plan.EmployeeId))
            .ToListAsync(cancellationToken);

        // Las solicitudes borradas en Buk (RequiereAuditoria) no cuentan para el embudo, igual que en la matriz.
        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId) && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);

        var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
        var masterEmployeeIds = new HashSet<int>(); // Vacaciones_MasterState eliminada (reset 4 capas)

        var existing = await db.IndicatorSnapshots
            .Where(snapshot => snapshot.Anio == (short)anio && snapshot.Mes == (byte)mes)
            .ToDictionaryAsync(snapshot => snapshot.EmployeeId, cancellationToken);

        var periodsByEmployee = periods.GroupBy(period => period.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());
        var plansByEmployee = plans.GroupBy(plan => plan.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());
        var requestsByEmployee = requests.GroupBy(request => request.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());

        var capturados = 0;
        var goceNormal = 0;
        var omitidos = 0;
        var pendientes = 0;
        var capturedAt = clock.UtcStamp();

        foreach (var employee in employees)
        {
            var employeePlans = plansByEmployee.GetValueOrDefault(employee.EmployeeId, []);
            var employeeRequests = requestsByEmployee.GetValueOrDefault(employee.EmployeeId, []);

            if (existing.TryGetValue(employee.EmployeeId, out var snapshot))
            {
                // Un mes cerrado es histórico: solo se reescribe con recálculo explícito.
                if (snapshot.Cerrado && mode != SnapshotMode.Recalculo)
                {
                    omitidos++;
                    continue;
                }
            }
            else
            {
                snapshot = new IndicatorSnapshot
                {
                    Anio = (short)anio,
                    Mes = (byte)mes,
                    EmployeeId = employee.EmployeeId
                };
                db.IndicatorSnapshots.Add(snapshot);
            }

            var entry = IndicatorFunnelCalculator.Compute(BuildInput(
                reportMonth,
                today,
                periodsByEmployee.GetValueOrDefault(employee.EmployeeId, []),
                employeePlans,
                employeeRequests,
                definitions,
                settings.Current.AlertDays,
                cutoff,
                masterEmployeeIds.Contains(employee.EmployeeId)));

            // Sin riesgo y sin movimiento no aporta información: no se guarda una fila vacía por mes.
            if (snapshot.SnapshotId == 0 && SinDatos(entry))
            {
                db.IndicatorSnapshots.Remove(snapshot);
                omitidos++;
                continue;
            }

            AplicarEntrada(snapshot, employee.AreaId, employee.CargoId, employee.BossId, entry, cerrado, capturedAt, mode);

            capturados++;
            pendientes++;
            if (entry.EsGoceNormal) goceNormal++;

            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                // No se limpia el ChangeTracker: `existing` sigue apuntando a snapshots de
                // colaboradores que aún no se procesan y quedarían desligados del contexto.
                pendientes = 0;
            }
        }

        if (pendientes > 0 || db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new SnapshotResult(anio, mes, capturados, goceNormal, omitidos, cerrado);
    }

    public async Task<bool> RecalcularEmpleadoAsync(int employeeId, int anio, int mes, CancellationToken cancellationToken = default)
    {
        if (anio is < 2000 or > 2100) throw new ArgumentOutOfRangeException(nameof(anio));
        if (mes is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(mes));

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var reportMonth = new YearMonth(anio, mes);
        if (reportMonth < PrimerMes) return false;

        var today = clock.PeruToday();
        var cerrado = reportMonth < YearMonth.Of(today);

        // Solo empleados de la empresa del portal y activos: mismo universo que CaptureAsync.
        var employee = await db.Employees
            .AsNoTracking()
            .Where(candidate => candidate.EmployeeId == employeeId
                && candidate.CompanyId == CompanyId && candidate.Status == "activo")
            .Select(candidate => new { candidate.EmployeeId, candidate.AreaId, candidate.CargoId, candidate.BossId })
            .FirstOrDefaultAsync(cancellationToken);
        if (employee is null) return false;

        // RESET 4 CAPAS: Vacaciones_Periodos eliminada; sin desglose de periodos en el recálculo.
        var periods = new List<VacationPeriod>();

        var definitions = await db.VacationDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);

        // Sin reconciliación: el plan que dispara este recálculo ya lo guardó VacationTeamService.
        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);

        var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
        var hasMasterLedger = false; // Vacaciones_MasterState eliminada (reset 4 capas)

        var snapshot = await db.IndicatorSnapshots
            .FirstOrDefaultAsync(candidate => candidate.Anio == (short)anio
                && candidate.Mes == (byte)mes && candidate.EmployeeId == employeeId, cancellationToken);
        var isNew = snapshot is null;
        if (snapshot is null)
        {
            snapshot = new IndicatorSnapshot
            {
                Anio = (short)anio,
                Mes = (byte)mes,
                EmployeeId = employeeId
            };
            db.IndicatorSnapshots.Add(snapshot);
        }

        var entry = IndicatorFunnelCalculator.Compute(BuildInput(
            reportMonth,
            today,
            periods,
            plans,
            requests,
            definitions,
            settings.Current.AlertDays,
            cutoff,
            hasMasterLedger));

        // Misma regla que el barrido: no se inventan filas vacías.
        if (isNew && SinDatos(entry))
        {
            db.IndicatorSnapshots.Remove(snapshot);
            return false;
        }

        AplicarEntrada(snapshot, employee.AreaId, employee.CargoId, employee.BossId, entry, cerrado, clock.UtcStamp(), SnapshotMode.Recalculo);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Foto sin información: ni riesgo, ni saldo disponible, ni movimiento gestionado.</summary>
    private static bool SinDatos(FunnelEntry entry) =>
        entry.TotalRiesgo <= 0 && entry.SinVencimiento <= 0
        && entry.PlanificadoTotal + entry.RegistradoTotal + entry.EjecutadoTotal <= 0;

    private static void AplicarEntrada(
        IndicatorSnapshot snapshot,
        int? areaId,
        int? cargoId,
        int? bossEmployeeId,
        FunnelEntry entry,
        bool cerrado,
        DateTime capturedAt,
        SnapshotMode mode)
    {
        // Foto organizacional: el área o el jefe cambian con el tiempo y el histórico debe seguir filtrándose.
        snapshot.AreaId = areaId;
        snapshot.CargoId = cargoId;
        snapshot.BossEmployeeId = bossEmployeeId;
        snapshot.DiasNecesarios = entry.Necesario;
        snapshot.DiasPlanificados = entry.Planificado;
        snapshot.DiasRegistrados = entry.Registrado;
        snapshot.DiasEjecutados = entry.Ejecutado;
        snapshot.DiasPlanificadosTotal = entry.PlanificadoTotal;
        snapshot.DiasRegistradosTotal = entry.RegistradoTotal;
        snapshot.DiasEjecutadosTotal = entry.EjecutadoTotal;
        snapshot.DiasCortadosPorVencimiento = entry.CortadoPorVencimiento;
        snapshot.DiasRegistradosSinPlan = entry.RegistradoSinPlan;
        // Disponible = saldo total − riesgo. Así DiasNecesarios + DiasSinVencimiento
        // representa la torta completa de la gestión general.
        snapshot.DiasSinVencimiento = entry.SinVencimiento;
        // Riesgo remanente del mes: días del horizonte que todavía no tienen plan.
        snapshot.SaldoDisponible = entry.Remanente;
        snapshot.PlanesTotal = entry.PlanesTotal;
        snapshot.PlanesExactos = entry.PlanesExactos;
        snapshot.PlanesParciales = entry.PlanesParciales;
        snapshot.PlanesPendientes = entry.PlanesPendientes;
        snapshot.SolicitudesRegistradas = entry.SolicitudesRegistradas;
        snapshot.EsGoceNormal = entry.EsGoceNormal;
        snapshot.Cerrado = cerrado;
        snapshot.FechaCierre = cerrado ? capturedAt : null;
        snapshot.OrigenCalculo = mode switch
        {
            SnapshotMode.Recalculo => "manual",
            _ => "cron"
        };
        snapshot.ActualizadoEn = capturedAt;
    }

    public async Task<VacationIndicatorsDto> GetAsync(
        IndicatorQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();

        // La serie no tiene sentido antes de noviembre 2026: se recorta el mes pedido y el selector.
        var requested = new YearMonth(query.Anio, query.Mes);
        if (requested < PrimerMes) requested = PrimerMes;

        // Alcance: Admin/RRHH ve todo; un jefe solo su árbol (mismo CTE que la matriz).
        var snapshots = db.IndicatorSnapshots.AsNoTracking();
        if (!unrestricted)
        {
            var teamIds = await TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            snapshots = snapshots.Where(snapshot => teamIds.Contains(snapshot.EmployeeId));
        }

        var monthRows = await snapshots
            .Select(snapshot => new { snapshot.Anio, snapshot.Mes, snapshot.Cerrado })
            .Distinct()
            .ToListAsync(cancellationToken);

        // El selector conserva todo el historial desde el primer mes y agrega tres meses hacia
        // adelante. Así, cuando llega diciembre 2026, aparece marzo 2027 sin borrar los anteriores.
        var currentMonth = YearMonth.Of(today);
        var lastSnapshotMonth = monthRows.Count == 0
            ? currentMonth
            : monthRows.Select(row => new YearMonth(row.Anio, row.Mes)).Max();
        var lastVisibleMonth = lastSnapshotMonth > currentMonth ? lastSnapshotMonth : currentMonth;
        var rangeEnd = lastVisibleMonth.AddMonths(3);

        var options = new List<IndicatorMonthOption>();
        for (var month = PrimerMes; month <= rangeEnd; month = month.AddMonths(1))
        {
            var cerrado = monthRows.Any(row => row.Anio == month.Year && row.Mes == month.Month && row.Cerrado);
            options.Add(new IndicatorMonthOption(month.Year, month.Month, MonthLabel(month.Year, month.Month), cerrado));
        }

        options = [.. options
            .OrderByDescending(option => option.Anio)
            .ThenByDescending(option => option.Mes)];

        var data = await snapshots
            .Where(snapshot => snapshot.Anio == (short)requested.Year && snapshot.Mes == (byte)requested.Month)
            .Select(snapshot => new
            {
                snapshot.EmployeeId,
                snapshot.Employee.FullName,
                snapshot.Employee.Email,
                Area = snapshot.Employee.Area != null ? snapshot.Employee.Area.Name : null,
                Cargo = snapshot.Employee.Cargo != null ? snapshot.Employee.Cargo.Name : null,
                snapshot.DiasNecesarios,
                snapshot.DiasPlanificados,
                snapshot.DiasRegistrados,
                snapshot.DiasEjecutados,
                snapshot.DiasPlanificadosTotal,
                snapshot.DiasRegistradosTotal,
                snapshot.DiasEjecutadosTotal,
                snapshot.DiasCortadosPorVencimiento,
                snapshot.DiasRegistradosSinPlan,
                snapshot.DiasSinVencimiento,
                snapshot.EsGoceNormal,
                snapshot.Cerrado,
                snapshot.ActualizadoEn
            })
            .ToListAsync(cancellationToken);

        var rows = data
            .Select(row => new IndicatorEmployeeRowDto(
                row.EmployeeId,
                row.FullName,
                row.Email,
                row.Area,
                row.Cargo,
                row.DiasNecesarios,
                row.DiasPlanificados,
                row.DiasRegistrados,
                row.DiasEjecutados,
                row.DiasPlanificadosTotal,
                row.DiasRegistradosTotal,
                row.DiasEjecutadosTotal,
                row.DiasCortadosPorVencimiento,
                row.DiasRegistradosSinPlan,
                row.EsGoceNormal,
                row.DiasSinVencimiento))
            .OrderByDescending(row => row.Necesario)
            .ThenBy(row => row.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // Embudo de riesgo: solo quienes tienen días que vencen en el mes.
        var riskRows = rows.Where(row => row.Necesario > 0).ToList();
        var goceRows = rows.Where(row => row.EsGoceNormal).ToList();

        var totals = new IndicatorTotalsDto(
            riskRows.Sum(row => row.Necesario),
            riskRows.Sum(row => row.Planificado),
            riskRows.Sum(row => row.Registrado),
            riskRows.Sum(row => row.Ejecutado),
            // Gestión general: todos los colaboradores, con o sin riesgo.
            rows.Sum(row => row.PlanificadoTotal),
            rows.Sum(row => row.RegistradoTotal),
            rows.Sum(row => row.EjecutadoTotal),
            riskRows.Sum(row => row.CortadoPorVencimiento),
            riskRows.Sum(row => row.RegistradoSinPlan),
            riskRows.Count,
            // Días disponibles del equipo: saldo sin vencimiento de todos, con o sin riesgo.
            rows.Sum(row => row.SinVencimiento));

        var goce = new GoceNormalSummaryDto(
            goceRows.Sum(row => row.PlanificadoTotal),
            goceRows.Sum(row => row.EjecutadoTotal),
            goceRows.Count);

        // Riesgo de meses posteriores: explica por qué un colaborador con saldo no aparece en
        // el embudo del mes. Se excluyen quienes sí tienen riesgo en el mes consultado y se
        // conserva el vencimiento más cercano de cada colaborador.
        var currentRiskIds = riskRows.Select(row => row.EmployeeId).ToHashSet();
        var futureCutoff = requested.AddMonths(12);
        var futureCandidates = await snapshots
            .Where(snapshot => snapshot.DiasNecesarios > 0
                               && (snapshot.Anio > requested.Year
                                   || (snapshot.Anio == requested.Year && snapshot.Mes > requested.Month)))
            .Select(snapshot => new
            {
                snapshot.EmployeeId,
                snapshot.Employee.FullName,
                snapshot.Anio,
                snapshot.Mes,
                snapshot.DiasNecesarios
            })
            .ToListAsync(cancellationToken);

        var futureRisk = futureCandidates
            .Where(row => !currentRiskIds.Contains(row.EmployeeId))
            .Select(row => new
            {
                row.EmployeeId,
                row.FullName,
                Month = new YearMonth(row.Anio, row.Mes),
                row.DiasNecesarios
            })
            .Where(row => row.Month <= futureCutoff)
            .GroupBy(row => row.EmployeeId)
            .Select(group => group.OrderBy(row => row.Month).First())
            .OrderBy(row => row.Month)
            .ThenBy(row => row.FullName, StringComparer.CurrentCultureIgnoreCase)
            .Select(row => new FutureRiskItemDto(
                row.EmployeeId,
                row.FullName,
                row.Month.Year,
                row.Month.Month,
                row.DiasNecesarios))
            .ToList();

        return new VacationIndicatorsDto(
            requested.Year,
            requested.Month,
            data.Count > 0 && data[0].Cerrado,
            data.Count == 0 ? null : data.Max(row => row.ActualizadoEn),
            data.Count > 0,
            options,
            rows,
            totals,
            goce)
        {
            FutureRisk = futureRisk
        };
    }

    public async Task<IndicatorProjectionDto> GetProjectionAsync(
        IndicatorRangeQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default)
    {
        var from = new YearMonth(query.Desde.Year, query.Desde.Month);
        var to = new YearMonth(query.Hasta.Year, query.Hasta.Month);
        if (to < from) (from, to) = (to, from);

        if (to < PrimerMes)
        {
            return new IndicatorProjectionDto(query.Desde, query.Hasta, [], []);
        }

        if (from < PrimerMes) from = PrimerMes;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // Alcance: mismo criterio que GetAsync; la jerarquía se resuelve antes de leer snapshots.
        var snapshots = db.IndicatorSnapshots.AsNoTracking();
        if (!unrestricted)
        {
            var teamIds = await TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            snapshots = snapshots.Where(snapshot => teamIds.Contains(snapshot.EmployeeId));
        }

        // Una sola consulta para todo el rango. Trae empleado, área y las tres métricas del snapshot.
        var data = await snapshots
            .Where(snapshot => (snapshot.Anio > from.Year || (snapshot.Anio == from.Year && snapshot.Mes >= from.Month))
                               && (snapshot.Anio < to.Year || (snapshot.Anio == to.Year && snapshot.Mes <= to.Month)))
            .Select(snapshot => new
            {
                snapshot.EmployeeId,
                snapshot.Employee.FullName,
                snapshot.Employee.Email,
                Area = snapshot.Employee.Area != null ? snapshot.Employee.Area.Name : null,
                snapshot.Anio,
                snapshot.Mes,
                snapshot.DiasNecesarios,
                snapshot.DiasPlanificados,
                snapshot.DiasRegistrados,
                snapshot.DiasPlanificadosTotal,
                snapshot.DiasRegistradosTotal,
                snapshot.DiasEjecutadosTotal
            })
            .ToListAsync(cancellationToken);

        var months = new List<YearMonth>();
        for (var month = from; month <= to; month = month.AddMonths(1)) months.Add(month);

        var monthTotals = months
            .Select(month =>
            {
                var monthRows = data.Where(row => row.Anio == month.Year && row.Mes == month.Month).ToList();
                return new IndicatorProjectionMonthDto(
                    month.Year,
                    month.Month,
                    MonthLabel(month.Year, month.Month),
                    monthRows.Sum(row => row.DiasNecesarios),
                    monthRows.Sum(row => row.DiasPlanificados),
                    monthRows.Sum(row => row.DiasRegistrados),
                    monthRows.Sum(row => row.DiasPlanificadosTotal),
                    monthRows.Sum(row => row.DiasRegistradosTotal),
                    monthRows.Sum(row => row.DiasEjecutadosTotal));
            })
            .ToList();

        var rows = data
            .GroupBy(row => row.EmployeeId)
            .Select(group =>
            {
                var first = group.First();
                var byMonth = group
                    .GroupBy(row => new YearMonth(row.Anio, row.Mes))
                    .ToDictionary(month => month.Key, month => month.First());

                var cells = months
                    .Select(month => byMonth.TryGetValue(month, out var cell)
                        ? new IndicatorProjectionCellDto(
                            month.Year,
                            month.Month,
                            cell.DiasNecesarios,
                            cell.DiasPlanificados,
                            cell.DiasRegistrados,
                            cell.DiasPlanificadosTotal,
                            cell.DiasRegistradosTotal,
                            cell.DiasEjecutadosTotal)
                        : new IndicatorProjectionCellDto(month.Year, month.Month, 0, 0, 0, 0, 0, 0))
                    .ToList();

                return new IndicatorProjectionRowDto(first.EmployeeId, first.FullName, first.Email, first.Area, cells);
            })
            .OrderByDescending(row => row.TotalNecesario)
            .ThenBy(row => row.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new IndicatorProjectionDto(
            from.FirstDay,
            to.FirstDay.AddMonths(1).AddDays(-1),
            monthTotals,
            rows);
    }

    public async Task<IReadOnlyList<SnapshotResult>> CapturePendingAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();
        var currentMonth = YearMonth.Of(today);
        var results = new List<SnapshotResult>
        {
            await CaptureAsync(currentMonth.Year, currentMonth.Month, SnapshotMode.Diario, cancellationToken)
        };

        // Meses anteriores sin foto cerrada: si el cron no corrió el último día, se reconstruyen
        // con el histórico que ya está en la base (idempotente: un cerrado no se reescribe).
        var closed = await db.IndicatorSnapshots
            .AsNoTracking()
            .Where(snapshot => snapshot.Cerrado)
            .Select(snapshot => new { snapshot.Anio, snapshot.Mes })
            .Distinct()
            .ToListAsync(cancellationToken);

        // RESET 4 CAPAS: sin Vacaciones_Periodos no hay serie histórica que reconstruir por backfill;
        // el barrido del mes en curso (arriba) sigue funcionando.
        DateOnly? firstPeriod = null;

        if (firstPeriod is { } start)
        {
            // Relleno acotado a un año: evita recorrer una década de periodos en la primera corrida.
            var backfillFrom = currentMonth.AddMonths(-12);

            for (var month = YearMonth.Of(start); month < currentMonth; month = month.AddMonths(1))
            {
                if (month < PrimerMes) continue;
                if (month < backfillFrom) continue;
                if (closed.Any(row => row.Anio == month.Year && row.Mes == month.Month)) continue;
                results.Add(await CaptureAsync(month.Year, month.Month, SnapshotMode.Cierre, cancellationToken));
            }
        }

        return results;
    }

    private static FunnelInput BuildInput(
        YearMonth reportMonth,
        DateOnly today,
        IReadOnlyList<VacationPeriod> periods,
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        int horizonDays,
        DateOnly? cutoff = null,
        bool hasMasterLedger = false)
    {
        var reportStart = reportMonth.FirstDay;

        // Solo la Caja A (legales) entra al embudo. La Caja B (Def-16 / legales vencidas) ya no
        // es saldo planificable y sus solicitudes no deben consumir la cadena normal.
        var normalRequests = requests
            .Where(request => !VacationFifoEngine.IsVencidaRequest(request, definitions))
            .ToList();

        // El saldo del período se mide con el FIFO al INICIO del mes: se descuenta lo gozado antes
        // (solicitudes aprobadas que ya terminaron). Los ajustes negativos se informan aparte y no
        // se inventan días en los periodos reales.
        var priorRequests = normalRequests
            .Where(request => request.Status == "approved" && request.EndDate < reportStart)
            .ToList();

        var fifo = VacationFifoEngine.Compute(periods, priorRequests, definitions, reportStart, cutoff, hasMasterLedger);
        var slices = fifo.Periods
            .Where(row => !row.EsVencida && !row.EsAjuste && row.Remaining > 0)
            .Where(row => VacationFifoEngine.EffectiveExpiration(row.Period) is null
                          || VacationFifoEngine.EffectiveExpiration(row.Period) >= reportStart)
            .Select(row => new FifoSlice(row.Remaining, VacationFifoEngine.EffectiveExpiration(row.Period)))
            .ToList();

        // El "Ejecutado" del indicador sale de la misma trazabilidad que la auditoría:
        // no se vuelve a repartir la solicitud contra el saldo.
        var traceFifo = VacationFifoEngine.Compute(
            periods,
            normalRequests.Where(request => request.Status == "approved").ToList(),
            definitions,
            today,
            cutoff,
            hasMasterLedger);
        var allocations = traceFifo.Allocations
            .Where(allocation => allocation.Request is { } request
                                 && request.EndDate >= reportStart
                                 && request.StartDate <= today)
            .Select(allocation => new FunnelAllocation(
                allocation.Request!.VacationId,
                allocation.StartDate,
                allocation.EndDate,
                VacationFifoEngine.EffectiveExpiration(allocation.Period),
                allocation.Days))
            .ToList();

        var funnelRequests = normalRequests
            .Where(request => request.Status != "rejected")
            .Select(request =>
            {
                var plan = FindPlan(plans, request);
                return new FunnelRequest(
                    request.VacationId,
                    request.StartDate,
                    request.EndDate,
                    request.Status,
                    request.RequestedAt ?? request.CreatedAt ?? DateTime.MinValue,
                    plan is not null && plan.FechaInicioPropuesta == request.StartDate && plan.FechaFinPropuesta == request.EndDate,
                    plan?.Id);
            })
            .ToList();

        var funnelPlans = plans
            .Select(plan => new FunnelPlan(
                plan.Id,
                plan.FechaInicioPropuesta,
                plan.FechaFinPropuesta,
                plan.CreatedAt ?? plan.UpdatedAt ?? DateTime.MinValue))
            .ToList();

        return new FunnelInput(reportMonth, today, slices, funnelPlans, funnelRequests, horizonDays, allocations);
    }

    /// <summary>Plan del mismo colaborador que solapa con la solicitud (exacto o parcial).</summary>
    private static VacationPlan? FindPlan(IReadOnlyList<VacationPlan> plans, VacationRequest request) =>
        plans.FirstOrDefault(plan => plan.FechaInicioPropuesta == request.StartDate && plan.FechaFinPropuesta == request.EndDate)
        ?? plans.FirstOrDefault(plan => plan.FechaInicioPropuesta <= request.EndDate && plan.FechaFinPropuesta >= request.StartDate);

    /// <summary>«Noviembre 2026» en español.</summary>
    private static string MonthLabel(int anio, int mes)
    {
        var culture = CultureInfo.GetCultureInfo("es-PE");
        var name = culture.DateTimeFormat.GetMonthName(mes);
        return $"{char.ToUpper(name[0], culture)}{name[1..]} {anio}";
    }
}
