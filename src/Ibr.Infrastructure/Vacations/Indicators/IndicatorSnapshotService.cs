using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    IVacationSettingsService settings,
    IExpiredDaysPolicyService? policyService = null,
    IPlanningLedgerReader? planningLedgerReader = null,
    IVacationDefinitionCache? definitionCache = null,
    ILogger<IndicatorSnapshotService>? logger = null,
    IOptions<IndicatorCaptureOptions>? captureOptions = null) : IIndicatorSnapshotService
{
    /// <summary>Empresa cuyos colaboradores entran al indicador.</summary>
    private const int CompanyId = 2;

    /// <summary>
    /// Filas por transacción. Guardar miles de snapshots en un solo <c>SaveChanges</c> mantiene
    /// bloqueadas las tablas todo el cálculo; lotes de 100 liberan los bloqueos entre tandas.
    /// </summary>
    private const int SaveBatchSize = 100;

    /// <summary>Primer mes válido de indicadores: diciembre 2026. Noviembre queda como legado.</summary>
    internal static readonly YearMonth PrimerMes = new(2026, 12);

    public async Task<SnapshotResult> CaptureAsync(
        int anio,
        int mes,
        SnapshotMode mode,
        CancellationToken cancellationToken = default,
        DateOnly? captureDate = null,
        bool allowOffSchedule = false,
        DateOnly? photoDate = null,
        DateOnly? scheduledDate = null,
        short? captureVersion = null)
    {
        if (anio is < 2000 or > 2100) throw new ArgumentOutOfRangeException(nameof(anio));
        if (mes is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(mes));

        // SqlServerRetryingExecutionStrategy no admite transacciones iniciadas por el usuario.
        // Toda la unidad (transacción, applock, lecturas, escrituras y commit) se ejecuta dentro
        // de la estrategia, con un DbContext nuevo por intento para evitar estado residual.
        await using var strategyDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var attemptDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await CaptureCoreAsync(attemptDb, anio, mes, mode, captureDate, allowOffSchedule, photoDate, scheduledDate, cancellationToken, captureVersion);
        });
    }

    private async Task<IndicatorFactContext> LoadFactsAsync(
        IbrDbContext db,
        CancellationToken cancellationToken)
    {
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.CompanyId == CompanyId)
            .Select(employee => new EmployeeFact(employee.EmployeeId, employee.AreaId,
                employee.CargoId, employee.HireDate, employee.BossIdMap ?? employee.BossId,
                employee.Status == "activo"))
            .ToListAsync(cancellationToken);
        var employeeIds = employees.Select(employee => employee.EmployeeId).ToArray();
        var planningLedger = await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
            .LoadAsync(db, employeeIds, clock.PeruToday(), cancellationToken);
        var definitions = definitionCache is not null
            ? await definitionCache.GetAsync(cancellationToken)
            : await db.VacationDefinitions.AsNoTracking()
                .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
        var plans = await db.VacationPlans.AsNoTracking()
            .Where(plan => employeeIds.Contains(plan.EmployeeId))
            .ToListAsync(cancellationToken);
        var requests = await db.VacationRequests.AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId) && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);
        var effectiveGoce = await VacationEffectiveAssignments.LoadAsync(
            db, employeeIds, cancellationToken, goceOnly: true);
        var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
        return new IndicatorFactContext(employees, planningLedger.Rows, plans, requests,
            definitions, cutoff, planningLedger, effectiveGoce);
    }

    private async Task<SnapshotResult> CaptureWithFactsAsync(
        int anio,
        int mes,
        SnapshotMode mode,
        DateOnly? captureDate,
        bool allowOffSchedule,
        DateOnly? photoDate,
        DateOnly? scheduledDate,
        IndicatorFactContext facts,
        CancellationToken cancellationToken)
    {
        await using var strategyDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var attemptDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await CaptureCoreAsync(attemptDb, anio, mes, mode, captureDate, allowOffSchedule,
                photoDate, scheduledDate, cancellationToken, facts: facts);
        });
    }

    private async Task<SnapshotResult> CaptureCoreAsync(
        IbrDbContext db,
        int anio,
        int mes,
        SnapshotMode mode,
        DateOnly? captureDate,
        bool allowOffSchedule,
        DateOnly? photoDate,
        DateOnly? scheduledDateOverride,
        CancellationToken cancellationToken,
        short? captureVersionOverride = null,
        IndicatorFactContext? facts = null)
    {
        var reportMonth = new YearMonth(anio, mes);
        if (reportMonth < PrimerMes)
        {
            logger?.LogInformation("Captura omitida: ciclo={Cycle}, motivo={Reason}.", $"{anio:D4}-{mes:D2}", "ciclo_anterior_a_inicio_v2");
            return new SnapshotResult(anio, mes, 0, 0, 0, false, "ciclo_anterior_a_inicio_v2");
        }

        var today = captureDate ?? clock.PeruToday();
        var milestone = ResolveMilestone(mode);
        var calculationVersion = (short)(mode is SnapshotMode.Apertura or SnapshotMode.CierreCiclo
            or SnapshotMode.AvanceCiclo or SnapshotMode.SeguimientoCiclo ? 2 : 1);
        var capturaVersion = captureVersionOverride ?? 1;
        var scheduledDate = scheduledDateOverride ?? ScheduledDate(reportMonth, mode, photoDate);
        var effectivePhotoDate = mode == SnapshotMode.SeguimientoCiclo ? photoDate ?? today : (DateOnly?)null;
        using var captureScope = logger?.BeginScope(new Dictionary<string, object?>
        {
            ["IndicatorMode"] = mode.ToString(), ["IndicatorCycle"] = $"{anio:D4}-{mes:D2}",
            ["IndicatorMilestone"] = milestone, ["CalculationVersion"] = calculationVersion,
            ["EffectiveCaptureDate"] = today, ["ScheduledCaptureDate"] = scheduledDate,
            ["AllowOffSchedule"] = allowOffSchedule
        });
        logger?.LogInformation("Inicio de captura Indicadores: modo={Mode}, ciclo={Cycle}, hito={Milestone}, versión={Version}, fechaEfectiva={EffectiveDate}, fechaProgramada={ScheduledDate}, fueraCalendario={AllowOffSchedule}.",
            mode, $"{anio:D4}-{mes:D2}", milestone, calculationVersion, today, scheduledDate, allowOffSchedule);
        // Las capturas oficiales automáticas solo ocurren en su fecha (con 1 día de tolerancia).
        // La apertura manual puede usar la fecha efectiva de ejecución sin esperar al día 5.
        if (!allowOffSchedule && calculationVersion == 2 && mode != SnapshotMode.AvanceCiclo
            && (today < scheduledDate || today > scheduledDate.AddDays(1)))
        {
            logger?.LogWarning("Captura omitida por calendario: ciclo={Cycle}, hito={Milestone}, fechaEfectiva={EffectiveDate}, fechaProgramada={ScheduledDate}.", $"{anio:D4}-{mes:D2}", milestone, today, scheduledDate);
            return new SnapshotResult(anio, mes, 0, 0, 0, false, "fuera_de_calendario");
        }
        await using var officialCaptureTransaction = calculationVersion == 2 && mode != SnapshotMode.AvanceCiclo
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (officialCaptureTransaction is not null && db.Database.IsSqlServer())
        {
            var resource = $"Indicadores:{anio:D4}-{mes:D2}:{milestone}:v{calculationVersion}";
            await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=30000; IF @r < 0 THROW 51094, 'No se pudo obtener el bloqueo de captura de Indicadores.', 1;", cancellationToken);
        }
        var currentMonth = YearMonth.Of(today);
        var cerrado = mode == SnapshotMode.CierreCiclo || (calculationVersion == 1 && reportMonth < currentMonth);
        var policy = ResolvePolicy(reportMonth, cancellationToken);

        // El cierre y el avance usan la necesidad congelada por la apertura del mismo ciclo.
        var usesFrozenBaseline = mode is SnapshotMode.CierreCiclo or SnapshotMode.AvanceCiclo or SnapshotMode.SeguimientoCiclo;
        var officialFollowup = mode is SnapshotMode.CierreCiclo or SnapshotMode.SeguimientoCiclo;
        var baselineManifest = usesFrozenBaseline
            ? await db.IndicatorCaptureManifests.AsNoTracking().Where(x =>
                    x.Anio == anio && x.Mes == mes && x.CicloHito == "apertura" && x.VersionCalculo == 2
                    && x.Finalizada && x.Estado != "Incompleta"
                    && x.FilasCapturadas + x.UniversoIndeterminado + x.UniversoExcluidoJustificado == x.UniversoEsperado)
                .OrderByDescending(x => x.CapturaVersion)
                .FirstOrDefaultAsync(cancellationToken)
            : null;
        var frozenCaptureVersion = baselineManifest?.CapturaVersion;
        var frozenEmployeeIds = usesFrozenBaseline && frozenCaptureVersion is { } baselineVersion
            ? await db.IndicatorSnapshots.AsNoTracking()
                .Where(snapshot => snapshot.Anio == (short)anio && snapshot.Mes == (byte)mes
                    && snapshot.CicloHito == "apertura" && snapshot.VersionCalculo == 2
                    && snapshot.CapturaVersion == baselineVersion)
                .Select(snapshot => snapshot.EmployeeId).ToArrayAsync(cancellationToken)
            : null;
        if (usesFrozenBaseline && frozenEmployeeIds is null)
        {
            // Sin apertura del ciclo no hay obligación que cerrar ni avance que reportar.
            logger?.LogInformation("Captura omitida: ciclo={Cycle}, hito={Milestone}, motivo={Reason}.", $"{anio:D4}-{mes:D2}", milestone, "linea_base_no_encontrada");
            return new SnapshotResult(anio, mes, 0, 0, 0, cerrado, "linea_base_no_encontrada");
        }

        IReadOnlyList<EmployeeFact> employees;
        if (facts is not null)
        {
            employees = facts.Employees
                .Where(employee => frozenEmployeeIds == null
                    ? employee.IsActive
                    : frozenEmployeeIds.Contains(employee.EmployeeId))
                .ToList();
        }
        else
        {
            employees = await db.Employees
                .AsNoTracking()
                .Where(employee => employee.CompanyId == CompanyId
                    && (frozenEmployeeIds == null
                        ? employee.Status == "activo"
                        : frozenEmployeeIds.Contains(employee.EmployeeId)))
                .Select(employee => new EmployeeFact(employee.EmployeeId, employee.AreaId,
                    employee.CargoId, employee.HireDate, employee.BossIdMap ?? employee.BossId,
                    employee.Status == "activo"))
                .ToListAsync(cancellationToken);
        }

        var futureHireExclusions = calculationVersion == 2 && mode == SnapshotMode.Apertura
            ? employees.Where(employee => employee.HireDate is { } hireDate && hireDate > today).ToList()
            : [];
        if (futureHireExclusions.Count > 0)
        {
            var excludedIds = futureHireExclusions.Select(employee => employee.EmployeeId).ToHashSet();
            employees = employees.Where(employee => !excludedIds.Contains(employee.EmployeeId)).ToList();
        }

        var employeeIds = employees.Select(employee => employee.EmployeeId).ToArray();
        logger?.LogInformation("Universo Indicadores seleccionado: ciclo={Cycle}, hito={Milestone}, companyId={CompanyId}, universoEsperado={Universe}, empleados={EmployeeIds}.", $"{anio:D4}-{mes:D2}", milestone, CompanyId, employeeIds.Length, employeeIds);
        if (employeeIds.Length == 0 && calculationVersion == 1)
        {
            logger?.LogInformation("Captura omitida: ciclo={Cycle}, hito={Milestone}, motivo={Reason}.", $"{anio:D4}-{mes:D2}", milestone, "universo_v1_vacio");
            return new SnapshotResult(anio, mes, 0, 0, 0, cerrado, "universo_v1_vacio");
        }

        // El saldo vigente sale de Vacaciones_LedgerFinal: es la única fuente completa después del corte.
        var planningLedger = facts?.PlanningLedger
            ?? await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
                .LoadAsync(db, employeeIds, today, cancellationToken);
        var ledger = facts?.Ledger ?? planningLedger.Rows;

        var definitions = facts?.Definitions ?? (definitionCache is not null
            ? await definitionCache.GetAsync(cancellationToken)
            : await db.VacationDefinitions
                .AsNoTracking()
                .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken));

        // El snapshot NO reconcilia planes: el sync de Buk ya dejó Planificacion_Vacaciones alineada.
        // Leer y calcular sin escribir en la tabla de planes evita bloquear la Matriz cuando el
        // usuario la tiene abierta. Si Buk no corrió, el snapshot refleja el último estado conocido.
        var plans = facts?.Plans ?? await db.VacationPlans
            .AsNoTracking()
            .Where(plan => employeeIds.Contains(plan.EmployeeId))
            .ToListAsync(cancellationToken);

        // Las solicitudes borradas en Buk (RequiereAuditoria) no cuentan para el embudo, igual que en la matriz.
        var requests = facts?.Requests ?? await db.VacationRequests
            .AsNoTracking()
            .Where(request => employeeIds.Contains(request.EmployeeId) && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);

        var effectiveGoceAssignments = facts?.EffectiveGoceAssignments
            ?? await VacationEffectiveAssignments.LoadAsync(db, employeeIds, cancellationToken, goceOnly: true);
        var effectiveGoceByEmployee = effectiveGoceAssignments
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationEffectiveAssignmentRow>)group.ToList());

        var cutoff = facts?.Cutoff ?? await VacationMasterCutoff.GetAsync(db, cancellationToken);
        var masterEmployeeIds = new HashSet<int>(); // Vacaciones_MasterState eliminada (reset 4 capas)

        var existing = await db.IndicatorSnapshots
            .Where(snapshot => snapshot.Anio == (short)anio && snapshot.Mes == (byte)mes
                               && snapshot.CicloHito == milestone && snapshot.VersionCalculo == calculationVersion
                               && snapshot.CapturaVersion == capturaVersion
                               && snapshot.FechaFotografia == effectivePhotoDate)
            .ToDictionaryAsync(snapshot => snapshot.EmployeeId, cancellationToken);

        var completedCapture = await db.IndicatorCaptureManifests.AsNoTracking().FirstOrDefaultAsync(x =>
            x.Anio == anio && x.Mes == mes && x.CicloHito == milestone && x.VersionCalculo == calculationVersion
            && x.CapturaVersion == capturaVersion
            && x.FechaFotografia == effectivePhotoDate
            && x.Finalizada, cancellationToken);
        if (completedCapture is not null)
            return new SnapshotResult(anio, mes, 0, 0, 0, cerrado, "captura_ya_finalizada");

        var frozenNeed = usesFrozenBaseline
            ? await db.IndicatorSnapshots.AsNoTracking()
                .Where(snapshot => snapshot.Anio == (short)anio && snapshot.Mes == (byte)mes
                && snapshot.CicloHito == "apertura" && snapshot.VersionCalculo == 2
                && snapshot.CapturaVersion == frozenCaptureVersion)
                .ToDictionaryAsync(snapshot => snapshot.EmployeeId,
                    snapshot => (snapshot.DiasNecesarios, snapshot.DiasNecesariosVencidos, snapshot.DiasNecesariosPorVencer,
                        snapshot.DiasNecesariosTransicion),
                    cancellationToken)
            : new Dictionary<int, (decimal DiasNecesarios, decimal DiasNecesariosVencidos, decimal DiasNecesariosPorVencer, decimal DiasNecesariosTransicion)>();

        var goalPolicy = mode == SnapshotMode.Apertura
            ? await db.IndicatorGoalPolicies.AsNoTracking()
                .Where(x => x.VigenteDesde <= reportMonth.FirstDay)
                .OrderByDescending(x => x.VigenteDesde)
                .FirstOrDefaultAsync(cancellationToken)
            : null;
        var goals = baselineManifest is not null
            ? (baselineManifest.ObjetivoPlanificacion, baselineManifest.ObjetivoRegistroBuk, baselineManifest.ObjetivoGoce)
            : goalPolicy is not null
                ? (goalPolicy.ObjetivoPlanificacion, goalPolicy.ObjetivoRegistroBuk, goalPolicy.ObjetivoGoce)
                : (100m, 95m, 50m);
        if (usesFrozenBaseline && (baselineManifest is null
            || frozenEmployeeIds!.Length != baselineManifest.FilasCapturadas
            || baselineManifest.FilasCapturadas + baselineManifest.UniversoIndeterminado
                + baselineManifest.UniversoExcluidoJustificado != baselineManifest.UniversoEsperado))
        {
            logger?.LogError("Captura omitida: ciclo={Cycle}, hito={Milestone}, motivo=linea_base_incompleta, snapshots={Snapshots}, filas={Rows}, esperados={Expected}.", $"{anio:D4}-{mes:D2}", milestone, frozenEmployeeIds!.Length, baselineManifest?.FilasCapturadas, baselineManifest?.UniversoEsperado);
            return new SnapshotResult(anio, mes, 0, 0, 0, cerrado, "linea_base_incompleta");
        }
        if (officialFollowup
            && (frozenNeed.Count != baselineManifest!.FilasCapturadas
                || employees.Any(employee => !frozenNeed.ContainsKey(employee.EmployeeId))))
        {
            // Fail closed: un hito oficial no sustituye la necesidad congelada por un cálculo del día.
            logger?.LogError("Captura omitida: ciclo={Cycle}, hito={Milestone}, motivo=empleados_fuera_de_linea_base, universo={Universe}, necesidadBase={BaselineCount}.", $"{anio:D4}-{mes:D2}", milestone, employees.Count, frozenNeed.Count);
            return new SnapshotResult(anio, mes, 0, 0, employees.Count, cerrado, "empleados_fuera_de_linea_base");
        }

        var frozenSnapshotIds = usesFrozenBaseline
            ? await db.IndicatorSnapshots.AsNoTracking()
                .Where(snapshot => snapshot.Anio == (short)anio && snapshot.Mes == (byte)mes
                    && snapshot.CicloHito == "apertura" && snapshot.VersionCalculo == 2
                    && snapshot.CapturaVersion == frozenCaptureVersion)
                .Select(snapshot => snapshot.SnapshotId).ToArrayAsync(cancellationToken)
            : [];
        var frozenDetailByEmployee = usesFrozenBaseline
            ? await db.IndicatorSnapshotNeedDetails.AsNoTracking()
                .Where(detail => frozenSnapshotIds.Contains(detail.SnapshotId))
                .ToListAsync(cancellationToken)
            : [];
        if (officialFollowup)
        {
            var detailTotals = frozenDetailByEmployee.GroupBy(x => x.EmployeeId)
                .ToDictionary(group => group.Key, group => group.Sum(x => x.DiasNecesarios));
            if (frozenNeed.Any(pair => Math.Abs(pair.Value.DiasNecesarios - detailTotals.GetValueOrDefault(pair.Key)) > 0.00005m))
            {
                logger?.LogError("Captura omitida: ciclo={Cycle}, hito={Milestone}, motivo=detalle_linea_base_inconsistente.", $"{anio:D4}-{mes:D2}", milestone);
                return new SnapshotResult(anio, mes, 0, 0, employees.Count, cerrado, "detalle_linea_base_inconsistente");
            }
        }

        IndicatorCaptureManifest? manifest = null;
        if (mode is SnapshotMode.Apertura or SnapshotMode.CierreCiclo or SnapshotMode.SeguimientoCiclo)
        {
            var manifestScheduledDate = scheduledDate;
            manifest = new IndicatorCaptureManifest
            {
                Anio = (short)anio, Mes = (byte)mes, CicloHito = milestone, VersionCalculo = calculationVersion,
                CapturaVersion = capturaVersion,
                FechaFotografia = effectivePhotoDate,
                InicioHorizonte = reportMonth.FirstDay, FinHorizonte = reportMonth.FirstDay.AddMonths(3).AddDays(-1),
                FechaProgramada = manifestScheduledDate, FechaReferencia = today,
                ObjetivoPlanificacion = goals.Item1, ObjetivoRegistroBuk = goals.Item2, ObjetivoGoce = goals.Item3,
                Estado = today > manifestScheduledDate ? "Tardia" : "EnCurso",
                UniversoEsperado = baselineManifest?.UniversoEsperado ?? employees.Count,
                FilasCapturadas = 0, Finalizada = false
            };
            db.IndicatorCaptureManifests.Add(manifest);
        }

        var needDetailsPending = new List<(IndicatorSnapshot Snapshot, IndicatorNeedBreakdown Need, string Classification, decimal Days)>();
        var frozenSlicesByEmployee = frozenDetailByEmployee
            .GroupBy(detail => detail.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<FifoSlice>)group
                .GroupBy(x => new { x.LedgerId, x.Periodo, x.Bolsa, x.FechaVencimiento, x.VinculoLaboralId, x.EarningPeriodId })
                .Select(g => new FifoSlice(g.Sum(x => x.DiasNecesarios), g.Key.FechaVencimiento,
                    AlwaysRisk: g.Any(x => x.Clasificacion == "vencido"), IgnoreExpirationCutoff: true,
                    Period: g.Key.Periodo, BagType: g.Key.Bolsa, LedgerId: g.Key.LedgerId,
                    EmploymentLinkId: g.Key.VinculoLaboralId, EarningPeriodId: g.Key.EarningPeriodId)).ToList());

        var ledgerByEmployee = ledger
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationLedgerFinal>)group.ToList());
        var plansByEmployee = plans.GroupBy(plan => plan.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());
        var requestsByEmployee = requests.GroupBy(request => request.EmployeeId).ToDictionary(group => group.Key, group => group.ToList());

        // El lector sigue siendo estricto para planificación. Indicadores no detiene el universo:
        // una inconsistencia individual se publica como excepci�n provisional y los dem�s se eval�an.
        var exceptionDrafts = new List<ExceptionDraft>();
        var futureHireExclusionDrafts = futureHireExclusions.Select(employee => new ExceptionDraft(
            employee.EmployeeId, null, false, "IngresoFuturo", "ingreso_posterior_fecha_referencia",
            null, null, null, null, null, null)).ToList();
        var blockedForCapture = new HashSet<int>();
        if (calculationVersion == 2 && planningLedger.BlockedEmployees.Count > 0)
        {
            foreach (var employee in employees.Where(item => planningLedger.BlockedEmployees.Contains(item.EmployeeId)))
            {
                var employeeLedger = ledgerByEmployee.GetValueOrDefault(employee.EmployeeId, []);
                var frozenNeedDays = usesFrozenBaseline
                    ? frozenNeed.GetValueOrDefault(employee.EmployeeId).DiasNecesarios
                    : 0m;
                var reason = frozenNeedDays > 0m
                    ? "obligacion_critica_afectada"
                    : "obligacion_en_horizonte_indeterminable";
                exceptionDrafts.Add(new ExceptionDraft(
                    employee.EmployeeId, frozenNeedDays > 0m ? frozenNeedDays : null, true,
                    "ObligacionAfectada", reason,
                    employeeLedger.FirstOrDefault()?.VinculoLaboralId,
                    employeeLedger.FirstOrDefault()?.EarningPeriodId,
                    employeeLedger.FirstOrDefault()?.Period,
                    employeeLedger.FirstOrDefault()?.BagType,
                    employeeLedger.FirstOrDefault()?.MaxUseDate,
                    employeeLedger.FirstOrDefault() is { } row
                        ? IndicatorNeedProjector.BuildKey(employee.EmployeeId, row.VinculoLaboralId,
                            row.EarningPeriodId, row.Period, row.BagType, row.MaxUseDate ?? today, row.Id)
                        : null));
                blockedForCapture.Add(employee.EmployeeId);
            }

            if (exceptionDrafts.Count > 0)
                logger?.LogWarning("Captura Indicadores provisional: excepciones por colaborador. Ciclo={Cycle}, empleados={Employees}.",
                    $"{anio:D4}-{mes:D2}", exceptionDrafts);
        }

        var capturados = 0;
        var goceNormal = 0;
        var omitidos = 0;
        var insertados = 0;
        var actualizados = 0;
        decimal necesidadAcumulada = 0;
        var pendientes = 0;
        var capturedAt = clock.UtcStamp();

        foreach (var employee in employees)
        {
            if (blockedForCapture.Contains(employee.EmployeeId))
            {
                omitidos++;
                continue;
            }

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
                actualizados++;
            }
            else
            {
                snapshot = new IndicatorSnapshot
                {
                    Anio = (short)anio,
                    Mes = (byte)mes,
                    EmployeeId = employee.EmployeeId,
                    CicloHito = milestone,
                    VersionCalculo = calculationVersion,
                    CapturaVersion = capturaVersion,
                    FechaFotografia = effectivePhotoDate
                };
                db.IndicatorSnapshots.Add(snapshot);
                insertados++;
            }

            var employeeLedger = ledgerByEmployee.GetValueOrDefault(employee.EmployeeId, []);
            var prepared = BuildInput(
                reportMonth,
                today,
                employeeLedger,
                employeePlans,
                employeeRequests,
                definitions,
                settings.Current.AlertDays,
                policy,
                cutoff,
                masterEmployeeIds.Contains(employee.EmployeeId),
                effectiveGoceByEmployee.GetValueOrDefault(employee.EmployeeId, []),
                useEffectiveGoceForExecution: calculationVersion == 2);
            if (frozenSlicesByEmployee.TryGetValue(employee.EmployeeId, out var frozenSlices))
            {
                var baselineDate = baselineManifest!.FechaReferencia;
                var horizonStart = reportMonth.FirstDay;
                var horizonEnd = horizonStart.AddMonths(3).AddDays(-1);
                var nonFrozen = prepared.Input.Slices.Where(slice => slice.IsProtectedAccumulation
                    || slice.Expiration is not { } expiry
                    || !(expiry < baselineDate || (expiry >= baselineDate && expiry < horizonStart)
                         || (expiry >= horizonStart && expiry <= horizonEnd)));
                prepared = prepared with { Input = prepared.Input with { Slices = nonFrozen.Concat(frozenSlices).ToList(),
                    NeedReferenceDate = baselineDate } };
            }
            else if (baselineManifest is not null)
            {
                // Una baseline sin renglones de necesidad significa cero: no rescatar saldo corriente.
                var baselineDate = baselineManifest.FechaReferencia;
                var horizonStart = reportMonth.FirstDay;
                var horizonEnd = horizonStart.AddMonths(3).AddDays(-1);
                var nonFrozen = prepared.Input.Slices.Where(slice => slice.IsProtectedAccumulation
                    || slice.Expiration is not { } expiry
                    || !(expiry < baselineDate || (expiry >= baselineDate && expiry < horizonStart)
                         || (expiry >= horizonStart && expiry <= horizonEnd)));
                prepared = prepared with { Input = prepared.Input with { Slices = nonFrozen.ToList(), NeedReferenceDate = baselineDate } };
            }
            var official = mode is SnapshotMode.Apertura or SnapshotMode.CierreCiclo or SnapshotMode.AvanceCiclo;
            // La apertura V2 reconstruye el saldo al inicio del ciclo con el goce contabilizado
            // desde esa fecha. Seguimientos/cierres conservan la necesidad congelada existente.
            var rawEntry = IndicatorFunnelCalculator.Compute(prepared.Input);
            var reconstructOpening = mode == SnapshotMode.Apertura || (!official && !usesFrozenBaseline);
            var reconstructedEntry = reconstructOpening
                ? IndicatorFunnelCalculator.Compute(prepared.Input with
                {
                    Slices = RestoreAccountedGoceSlices(prepared.Input.Slices,
                        prepared.AccountedGoceRiskBreakdown)
                })
                : rawEntry;
            var entry = reconstructOpening
                ? ApplyOpeningNeed(reconstructedEntry, reportMonth, currentMonth, today,
                    prepared.NewEarnedRisk, prepared.NewEarnedRiskSlices)
                : reconstructedEntry;
            if (frozenNeed.TryGetValue(employee.EmployeeId, out var baselineNeed))
            {
                entry = FreezeCycleNeed(entry, baselineNeed);
            }
            var necesidadDiasGanados = official
                ? rawEntry.SaldoElegible
                : OpeningDiasGanadosNeed(rawEntry, reportMonth, currentMonth, prepared.NewEarnedTotal);
            necesidadAcumulada += entry.Necesario;
            logger?.LogDebug("Necesidad calculada por empleado: cycle={Cycle}, employeeId={EmployeeId}, vencido={Overdue}, porVencer={Upcoming}, transicion={Transition}, total={Need}, obligations={Obligations}.",
                $"{anio:D4}-{mes:D2}", employee.EmployeeId, entry.NecesarioVencido, entry.NecesarioPorVencer,
                entry.NecesarioTransicion, entry.Necesario, entry.NeedBreakdown.Count);

            // La ventana de 4 meses debe existir aunque el colaborador no tenga movimiento:
            // el jefe necesita ver los meses completos y distinguir el cero real de un mes ausente.
            AplicarEntrada(snapshot, employee.AreaId, employee.CargoId, employee.BossId, entry,
                cerrado || mode == SnapshotMode.CierreCiclo,
                capturedAt, mode,
                saldoRiesgo: rawEntry.Necesario,
                necesidadDiasGanados: necesidadDiasGanados,
                saldoDiasGanados: rawEntry.SaldoElegible,
                policy: policy,
                diasExcluidosPolitica: prepared.ExcludedPolicy,
                diasTruncosExcluidos: prepared.ExcludedTruncas);
            snapshot.CicloHito = milestone;
            snapshot.VersionCalculo = calculationVersion;
            snapshot.CapturaVersion = capturaVersion;
            snapshot.EsProvisional = exceptionDrafts.Count > 0;
            snapshot.FechaFotografia = effectivePhotoDate;
            snapshot.FechaReferencia = milestone == "operativo" ? null : today;

            if (manifest is not null && milestone == "apertura")
            {
                foreach (var need in entry.NeedBreakdown)
                {
                    if (need.OverdueDays > 0) needDetailsPending.Add((snapshot, need, "vencido", need.OverdueDays));
                    if (need.UpcomingDays > 0) needDetailsPending.Add((snapshot, need, "por-vencer", need.UpcomingDays));
                }
            }

            capturados++;
            pendientes++;
            if (entry.EsGoceNormal) goceNormal++;

            if (pendientes >= SaveBatchSize)
            {
                await db.SaveChangesAsync(cancellationToken);
                await PersistNeedDetailsAsync(db, needDetailsPending, reportMonth.FirstDay,
                    reportMonth.FirstDay.AddMonths(3).AddDays(-1), cancellationToken);
                // No se limpia el ChangeTracker: `existing` sigue apuntando a snapshots de
                // colaboradores que aún no se procesan y quedarían desligados del contexto.
                pendientes = 0;
            }
        }

        if (pendientes > 0 || db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        await PersistNeedDetailsAsync(db, needDetailsPending, reportMonth.FirstDay,
            reportMonth.FirstDay.AddMonths(3).AddDays(-1), cancellationToken);

        if (manifest is not null)
        {
            manifest.FilasCapturadas = await db.IndicatorSnapshots.AsNoTracking().CountAsync(x =>
                x.Anio == (short)anio && x.Mes == (byte)mes && x.CicloHito == milestone
                && x.VersionCalculo == calculationVersion && x.CapturaVersion == capturaVersion
                && x.FechaFotografia == effectivePhotoDate, cancellationToken);
            manifest.FechaCapturaUtc = capturedAt;
            manifest.UniversoEvaluado = manifest.FilasCapturadas;
            manifest.UniversoIndeterminado = (baselineManifest?.UniversoIndeterminado ?? 0)
                + exceptionDrafts.Count;
            manifest.UniversoExcluidoJustificado = baselineManifest?.UniversoExcluidoJustificado ?? 0;
            manifest.Finalizada = manifest.FilasCapturadas + manifest.UniversoIndeterminado + manifest.UniversoExcluidoJustificado
                == manifest.UniversoEsperado;
            manifest.Estado = !manifest.Finalizada ? "Incompleta"
                : manifest.UniversoIndeterminado > 0 || manifest.UniversoExcluidoJustificado > 0 ? "ConExcepciones"
                : today > manifest.FechaProgramada ? "Tardia" : "Capturada";
            if (!manifest.Finalizada)
                throw new InvalidOperationException($"Captura Indicadores incompleta: {manifest.FilasCapturadas}+{manifest.UniversoIndeterminado}/{manifest.UniversoEsperado}.");
            await db.SaveChangesAsync(cancellationToken);
            logger?.LogInformation("Manifiesto Indicadores finalizado: manifestId={ManifestId}, ciclo={Cycle}, hito={Milestone}, universoEsperado={Universe}, evaluado={Evaluated}, indeterminado={Indeterminate}, detallesNecesidad={NeedDetails}, fechaReferencia={ReferenceDate}, fechaEfectivaUtc={CapturedAt}, estado={Status}.", manifest.CaptureId, $"{anio:D4}-{mes:D2}", milestone, manifest.UniversoEsperado, manifest.UniversoEvaluado, manifest.UniversoIndeterminado, needDetailsPending.Count, today, capturedAt, manifest.Estado);
        }

        await PersistExceptionsAsync(db, manifest, anio, mes, milestone, calculationVersion,
            capturaVersion, effectivePhotoDate, exceptionDrafts.Concat(futureHireExclusionDrafts).ToList(),
            capturedAt, cancellationToken);

        logger?.LogInformation("Resultado de cálculo Indicadores: ciclo={Cycle}, hito={Milestone}, universo={Universe}, necesidadAcumulada={Need}, filasProcesadas={Processed}, omitidos={Omitted}, excepciones={Exceptions}, filasDetalle={NeedDetailRows}.",
            $"{anio:D4}-{mes:D2}", milestone, employees.Count, necesidadAcumulada, capturados, omitidos, exceptionDrafts.Count, needDetailsPending.Count);

        if (officialCaptureTransaction is not null)
        {
            await officialCaptureTransaction.CommitAsync(cancellationToken);
        }

        return new SnapshotResult(anio, mes, capturados, goceNormal, omitidos, cerrado, null,
            insertados, actualizados, capturados, exceptionDrafts.Count, 0, exceptionDrafts.Count > 0);
    }

    public async Task<bool> RecalcularEmpleadoAsync(
        int employeeId,
        int anio,
        int mes,
        CancellationToken cancellationToken = default,
        bool overwriteClosed = false)
    {
        var results = await RecalcularEmpleadoMesesCoreAsync(
            employeeId, [(anio, mes)], cancellationToken, overwriteClosed, continueOnMonthFailure: false);
        return results[0];
    }

    public async Task<int> ResolveEmployeeExceptionsAsync(
        int employeeId,
        string resolvedBy,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var official = await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
            .LoadAsync(db, [employeeId], clock.PeruToday(), cancellationToken);
        if (official.BlockedEmployees.Contains(employeeId)) return 0;
        var exceptions = await db.IndicatorCaptureExceptions
            .Where(row => row.EmployeeId == employeeId && row.Estado != "Resuelta")
            .ToListAsync(cancellationToken);
        if (exceptions.Count == 0) return 0;
        var resolvedAt = clock.UtcStamp();
        foreach (var exception in exceptions)
        {
            exception.Estado = "Resuelta";
            exception.ResueltoEnUtc = resolvedAt;
            exception.ResueltoPor = string.IsNullOrWhiteSpace(resolvedBy) ? "Remuneraciones" : resolvedBy.Trim();
        }
        await db.SaveChangesAsync(cancellationToken);
        return exceptions.Count;
    }

    public Task<IReadOnlyList<bool>> RecalcularEmpleadoMesesAsync(
        int employeeId,
        IReadOnlyList<(int Anio, int Mes)> meses,
        CancellationToken cancellationToken = default,
        bool overwriteClosed = false) =>
        RecalcularEmpleadoMesesCoreAsync(employeeId, meses, cancellationToken, overwriteClosed,
            continueOnMonthFailure: true);

    private async Task<IReadOnlyList<bool>> RecalcularEmpleadoMesesCoreAsync(
        int employeeId,
        IReadOnlyList<(int Anio, int Mes)> meses,
        CancellationToken cancellationToken,
        bool overwriteClosed,
        bool continueOnMonthFailure)
    {
        ArgumentNullException.ThrowIfNull(meses);
        foreach (var (anio, mes) in meses)
        {
            if (anio is < 2000 or > 2100) throw new ArgumentOutOfRangeException(nameof(meses));
            if (mes is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(meses));
        }
        if (meses.Count == 0) return Array.Empty<bool>();

        var results = new bool[meses.Count];
        var reportMonths = meses.Select(month => new YearMonth(month.Anio, month.Mes)).ToArray();
        if (reportMonths.All(month => month < PrimerMes)) return results;

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();
        var currentMonth = YearMonth.Of(today);
        var employee = await db.Employees.AsNoTracking()
            .Where(candidate => candidate.EmployeeId == employeeId
                && candidate.CompanyId == CompanyId && candidate.Status == "activo")
            .Select(candidate => new { candidate.EmployeeId, candidate.AreaId, candidate.CargoId, BossId = candidate.BossIdMap ?? candidate.BossId })
            .FirstOrDefaultAsync(cancellationToken);
        if (employee is null) return results;

        var requestedKeys = reportMonths.Where(month => month >= PrimerMes)
            .Select(month => (Anio: (short)month.Year, Mes: (byte)month.Month)).Distinct().ToArray();
        var years = requestedKeys.Select(key => key.Anio).Distinct().ToArray();
        var monthsOfYear = requestedKeys.Select(key => key.Mes).Distinct().ToArray();
        var existingSnapshots = await db.IndicatorSnapshots.AsNoTracking()
            .Where(candidate => candidate.EmployeeId == employeeId
                && candidate.CicloHito == "operativo" && candidate.VersionCalculo == 1
                && years.Contains(candidate.Anio) && monthsOfYear.Contains(candidate.Mes))
            .ToListAsync(cancellationToken);
        var closedKeys = existingSnapshots.Where(snapshot => snapshot.Cerrado)
            .Select(snapshot => (snapshot.Anio, snapshot.Mes)).ToHashSet();
        var eligibleIndexes = Enumerable.Range(0, meses.Count)
            .Where(index => reportMonths[index] >= PrimerMes
                && (overwriteClosed || !closedKeys.Contains(((short)reportMonths[index].Year, (byte)reportMonths[index].Month))))
            .ToArray();
        if (eligibleIndexes.Length == 0) return results;

        // Read employee facts once for the entire affected month set.
        var plans = await db.VacationPlans.AsNoTracking()
            .Where(plan => plan.EmployeeId == employeeId).ToListAsync(cancellationToken);
        var requests = await db.VacationRequests.AsNoTracking()
            .Where(request => request.EmployeeId == employeeId && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);
        var effectiveGoce = await VacationEffectiveAssignments.LoadAsync(
            db, [employeeId], cancellationToken, goceOnly: true);
        var planningLedger = await (planningLedgerReader ?? new OfficialV2PlanningLedgerReader(clock))
            .LoadAsync(db, [employeeId], today, requests, cancellationToken);
        if (planningLedger.BlockedEmployees.Contains(employeeId)) return results;
        var ledger = planningLedger.Rows;
        var definitions = definitionCache is not null
            ? await definitionCache.GetAsync(cancellationToken)
            : await db.VacationDefinitions.AsNoTracking()
                .ToDictionaryAsync(definition => definition.DefinitionId, cancellationToken);
        var cutoff = await VacationMasterCutoff.GetAsync(db, cancellationToken);
        const bool hasMasterLedger = false;

        foreach (var index in eligibleIndexes)
        {
            var reportMonth = reportMonths[index];
            var anio = meses[index].Anio;
            var mes = meses[index].Mes;
            var cerrado = reportMonth < currentMonth;
            try
            {
                var snapshot = await db.IndicatorSnapshots.FirstOrDefaultAsync(candidate =>
                    candidate.Anio == (short)anio && candidate.Mes == (byte)mes
                    && candidate.EmployeeId == employeeId && candidate.CicloHito == "operativo"
                    && candidate.VersionCalculo == 1, cancellationToken);
                if (snapshot is { Cerrado: true } && !overwriteClosed) continue;

                var isNew = snapshot is null;
                if (snapshot is null)
                {
                    snapshot = new IndicatorSnapshot
                    {
                        Anio = (short)anio, Mes = (byte)mes, EmployeeId = employeeId,
                        CicloHito = "operativo", VersionCalculo = 1
                    };
                    db.IndicatorSnapshots.Add(snapshot);
                }

                var policy = ResolvePolicy(reportMonth, cancellationToken);
                var prepared = BuildInput(reportMonth, today, ledger, plans, requests, definitions,
                    settings.Current.AlertDays, policy, cutoff, hasMasterLedger, effectiveGoce);
                var rawEntry = IndicatorFunnelCalculator.Compute(prepared.Input);
                var reconstructedEntry = IndicatorFunnelCalculator.Compute(prepared.Input with
                {
                    Slices = RestoreAccountedGoceSlices(prepared.Input.Slices,
                        prepared.AccountedGoceRiskBreakdown)
                });
                var entry = ApplyOpeningNeed(reconstructedEntry, reportMonth, currentMonth, today,
                    prepared.NewEarnedRisk, prepared.NewEarnedRiskSlices);
                var necesidadDiasGanados = OpeningDiasGanadosNeed(rawEntry, reportMonth, currentMonth, prepared.NewEarnedTotal);
                if (isNew && SinDatos(entry) && rawEntry.SaldoElegible <= 0m)
                {
                    db.Entry(snapshot).State = EntityState.Detached;
                    continue;
                }

                AplicarEntrada(snapshot, employee.AreaId, employee.CargoId, employee.BossId, entry, cerrado,
                    clock.UtcStamp(), SnapshotMode.Recalculo,
                    saldoRiesgo: rawEntry.Necesario, necesidadDiasGanados: necesidadDiasGanados,
                    saldoDiasGanados: rawEntry.SaldoElegible, policy: policy,
                    diasExcluidosPolitica: prepared.ExcludedPolicy, diasTruncosExcluidos: prepared.ExcludedTruncas);
                await db.SaveChangesAsync(cancellationToken);
                results[index] = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (!continueOnMonthFailure) throw;
                logger?.LogError(exception,
                    "No se pudo recalcular snapshot del empleado {EmployeeId} para {Anio}-{Mes}; se contin�a con el resto del rango.",
                    employeeId, anio, mes);
                db.ChangeTracker.Clear();
            }
        }
        return results;
    }
    /// <summary>
    /// Para un mes ya iniciado (cerrado o en curso), la necesidad de riesgo es el saldo que
    /// había al inicio: el riesgo actual más el goce efectivo ya aplicado, menos los días
    /// ganados que aparecieron durante el mes. No se suman planes ni solicitudes futuras.
    /// Los meses futuros muestran el saldo vigente sin actividad que todavía no ha ocurrido.
    /// </summary>
    private static FunnelEntry ApplyOpeningNeed(
        FunnelEntry entry,
        YearMonth reportMonth,
        YearMonth currentMonth,
        DateOnly today,
        decimal newEarnedRisk,
        IReadOnlyList<FifoSlice> newEarnedRiskSlices)
    {
        if (reportMonth > currentMonth) return entry;
        var earnedNeed = NeedBreakdownFromSlices(newEarnedRiskSlices, reportMonth, today);
        return entry with
        {
            Necesario = Math.Max(0m, entry.Necesario - newEarnedRisk),
            NecesarioVencido = Math.Max(0m, entry.NecesarioVencido - earnedNeed.Sum(item => item.OverdueDays)),
            NecesarioPorVencer = Math.Max(0m, entry.NecesarioPorVencer - earnedNeed.Sum(item => item.UpcomingDays)),
            NecesarioTransicion = Math.Max(0m, entry.NecesarioTransicion - earnedNeed.Sum(item => item.TransitionDays)),
            NeedBreakdown = MergeNeedBreakdown(entry.NeedBreakdown, [], earnedNeed)
        };
    }

    private static IReadOnlyList<FifoSlice> RestoreAccountedGoceSlices(
        IReadOnlyList<FifoSlice> slices,
        IReadOnlyList<IndicatorNeedBreakdown> accountedGoceRisk)
    {
        if (accountedGoceRisk.Count == 0) return slices;

        var restored = accountedGoceRisk
            .Select(item => new FifoSlice(
                item.OverdueDays + item.UpcomingDays + item.TransitionDays,
                item.Expiration,
                AlwaysRisk: item.OverdueDays > 0m,
                Period: item.Period,
                BagType: item.BagType,
                LedgerId: item.LedgerId,
                EmploymentLinkId: item.EmploymentLinkId,
                EarningPeriodId: item.EarningPeriodId))
            .Where(slice => slice.Days > 0m)
            .ToList();
        return restored.Count == 0 ? slices : slices.Concat(restored).ToList();
    }

    private static IReadOnlyList<IndicatorNeedBreakdown> NeedBreakdownFromSlices(
        IEnumerable<FifoSlice> slices,
        YearMonth reportMonth,
        DateOnly referenceDate)
    {
        var start = reportMonth.FirstDay;
        var horizonEnd = start.AddMonths(3).AddDays(-1);
        return slices
            .Where(slice => slice.Days > 0m && slice.LedgerId is not null && slice.Expiration is not null)
            .GroupBy(slice => new
            {
                slice.LedgerId,
                Period = slice.Period ?? string.Empty,
                BagType = slice.BagType ?? string.Empty,
                slice.EmploymentLinkId,
                slice.EarningPeriodId,
                Expiration = slice.Expiration!.Value
            })
            .Select(group => new IndicatorNeedBreakdown(
                group.Key.LedgerId!.Value,
                group.Key.Period,
                group.Key.BagType,
                group.Key.EmploymentLinkId,
                group.Key.EarningPeriodId,
                group.Key.Expiration,
                group.Key.Expiration < referenceDate ? group.Sum(slice => slice.Days) : 0m,
                group.Key.Expiration >= start && group.Key.Expiration <= horizonEnd ? group.Sum(slice => slice.Days) : 0m,
                group.Key.Expiration >= referenceDate && group.Key.Expiration < start ? group.Sum(slice => slice.Days) : 0m))
            .Where(item => item.OverdueDays + item.UpcomingDays + item.TransitionDays > 0m)
            .ToList();
    }

    private static IReadOnlyList<IndicatorNeedBreakdown> MergeNeedBreakdown(
        IReadOnlyList<IndicatorNeedBreakdown> current,
        IReadOnlyList<IndicatorNeedBreakdown> additions,
        IReadOnlyList<IndicatorNeedBreakdown> deductions)
    {
        var merged = current.ToDictionary(NeedBreakdownKey);
        foreach (var item in additions)
        {
            var key = NeedBreakdownKey(item);
            var previous = merged.GetValueOrDefault(key) ?? item with { OverdueDays = 0m, UpcomingDays = 0m, TransitionDays = 0m };
            merged[key] = previous with
            {
                OverdueDays = previous.OverdueDays + item.OverdueDays,
                UpcomingDays = previous.UpcomingDays + item.UpcomingDays,
                TransitionDays = previous.TransitionDays + item.TransitionDays
            };
        }
        foreach (var item in deductions)
        {
            var key = NeedBreakdownKey(item);
            if (!merged.TryGetValue(key, out var previous)) continue;
            merged[key] = previous with
            {
                OverdueDays = Math.Max(0m, previous.OverdueDays - item.OverdueDays),
                UpcomingDays = Math.Max(0m, previous.UpcomingDays - item.UpcomingDays),
                TransitionDays = Math.Max(0m, previous.TransitionDays - item.TransitionDays)
            };
        }
        return merged.Values
            .Where(item => item.OverdueDays + item.UpcomingDays + item.TransitionDays > 0m)
            .OrderBy(item => item.Expiration)
            .ThenBy(item => item.LedgerId)
            .ToList();
    }

    private static (int LedgerId, string Period, string Bag, string? Link, string? Earning, DateOnly Expiration) NeedBreakdownKey(
        IndicatorNeedBreakdown item) =>
        (item.LedgerId, item.Period, item.BagType, item.EmploymentLinkId, item.EarningPeriodId, item.Expiration);

    /// <summary>
    /// Apertura de días ganados: saldo elegible actual + goce efectivo aplicado, menos los
    /// días ganados nuevos del mes. No usa el antiguo tope de 30 días ni suma planes.
    /// </summary>
    private static decimal OpeningDiasGanadosNeed(
        FunnelEntry entry,
        YearMonth reportMonth,
        YearMonth currentMonth,
        decimal newEarnedTotal)
    {
        if (reportMonth > currentMonth) return entry.SaldoElegible;
        return Math.Max(0m, entry.SaldoElegible + entry.EjecutadoTotal - newEarnedTotal);
    }

    /// <summary>
    /// Cobertura única del riesgo derivada del snapshot: <c>Necesario − Remanente</c>
    /// (<c>SaldoDisponible</c>). Es la misma necesidad y universo que el embudo. Para snapshots
    /// antiguos (anteriores al cálculo por unión) se usa como piso la mayor etapa conocida, para no
    /// subreportar cobertura mientras el cron los recalcula.
    /// </summary>
    internal static decimal ResolveCoverageRiesgo(
        decimal necesario,
        decimal saldoDisponible,
        decimal planificado,
        decimal registrado)
    {
        if (necesario <= 0m) return 0m;

        var fromRemanente = necesario - saldoDisponible;
        var legacyFloor = Math.Max(planificado, registrado);
        return Math.Clamp(Math.Max(fromRemanente, legacyFloor), 0m, necesario);
    }

    /// <summary>Foto sin información: ni riesgo, ni saldo disponible, ni movimiento gestionado.</summary>
    private static bool SinDatos(FunnelEntry entry) =>
        entry.TotalRiesgo <= 0 && entry.SinVencimiento <= 0
        && entry.PlanificadoTotal + entry.RegistradoTotal + entry.EjecutadoTotal <= 0;

    private static FunnelEntry FreezeCycleNeed(
        FunnelEntry entry,
        (decimal DiasNecesarios, decimal DiasNecesariosVencidos, decimal DiasNecesariosPorVencer, decimal DiasNecesariosTransicion) baseline)
    {
        var need = baseline.DiasNecesarios;
        var planned = Math.Min(Math.Max(0m, need), entry.Planificado);
        var registered = Math.Min(Math.Max(0m, need), entry.Registrado);
        var coverage = Math.Min(Math.Max(0m, need), entry.CoberturaRiesgo);
        return entry with
        {
            Necesario = need,
            NecesarioVencido = baseline.DiasNecesariosVencidos,
            NecesarioPorVencer = baseline.DiasNecesariosPorVencer,
            NecesarioTransicion = baseline.DiasNecesariosTransicion,
            CoberturaVencidos = Math.Min(baseline.DiasNecesariosVencidos, entry.CoberturaVencidos),
            CoberturaPorVencer = Math.Min(baseline.DiasNecesariosPorVencer, entry.CoberturaPorVencer),
            Planificado = planned,
            Registrado = registered,
            CoberturaRiesgo = coverage
        };
    }

    private static void AplicarEntrada(
        IndicatorSnapshot snapshot,
        int? areaId,
        int? cargoId,
        int? bossEmployeeId,
        FunnelEntry entry,
        bool cerrado,
        DateTime capturedAt,
        SnapshotMode mode,
        decimal saldoRiesgo,
        decimal necesidadDiasGanados,
        decimal saldoDiasGanados,
        ExpiredDaysPolicy policy,
        decimal diasExcluidosPolitica,
        decimal diasTruncosExcluidos)
    {
        // Foto organizacional: el área o el jefe cambian con el tiempo y el histórico debe seguir filtrándose.
        snapshot.AreaId = areaId;
        snapshot.CargoId = cargoId;
        snapshot.BossEmployeeId = bossEmployeeId;
        snapshot.DiasNecesarios = entry.Necesario;
        snapshot.DiasNecesariosVencidos = entry.NecesarioVencido;
        snapshot.DiasNecesariosPorVencer = entry.NecesarioPorVencer;
        snapshot.DiasNecesariosTransicion = entry.NecesarioTransicion;
        snapshot.DiasNecesariosOperativoCarry = entry.NecesarioOperativoCarry;
        snapshot.DiasCubiertosVencidos = entry.CoberturaVencidos;
        snapshot.DiasCubiertosPorVencer = entry.CoberturaPorVencer;
        snapshot.DiasNecesariosDevengo = necesidadDiasGanados;
        snapshot.DiasSaldoRiesgo = saldoRiesgo;
        snapshot.DiasSaldoDevengo = saldoDiasGanados;
        snapshot.PoliticaVencidos = policy == ExpiredDaysPolicy.Freeze
            ? IndicatorPolicyCode.Freeze
            : IndicatorPolicyCode.Carry;
        snapshot.DiasExcluidosPolitica = Math.Max(0m, diasExcluidosPolitica);
        snapshot.DiasTruncosExcluidos = Math.Max(0m, diasTruncosExcluidos);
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

    private static string ResolveMilestone(SnapshotMode mode) => mode switch
    {
        SnapshotMode.Apertura => "apertura",
        SnapshotMode.CierreCiclo => "cierre",
        SnapshotMode.AvanceCiclo => "avance",
        SnapshotMode.SeguimientoCiclo => "seguimiento",
        SnapshotMode.LineaBase => "linea-base",
        SnapshotMode.CierrePlanificacion => "planificacion",
        SnapshotMode.CierreBuk => "buk",
        SnapshotMode.Definitiva => "definitiva",
        _ => "operativo"
    };

    public async Task<VacationIndicatorsDto> GetAsync(
        IndicatorQuery query,
        int bossEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default,
        bool summaryOnly = false)
    {
        var readTimer = System.Diagnostics.Stopwatch.StartNew();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var today = clock.PeruToday();

        // La serie no tiene sentido antes de diciembre 2026: se recorta el ciclo pedido y el selector.
        var requested = new YearMonth(query.Anio, query.Mes);
        if (requested < PrimerMes) requested = PrimerMes;

        var cycleView = !string.Equals(query.CicloHito, "operativo", StringComparison.OrdinalIgnoreCase);
        if (cycleView)
        {
            var hasRequestedCycle = await db.IndicatorCaptureManifests.AsNoTracking().AnyAsync(manifest =>
                manifest.Anio == requested.Year && manifest.Mes == requested.Month
                && manifest.CicloHito == "apertura" && manifest.VersionCalculo == 2
                && manifest.Finalizada && manifest.Estado != "Incompleta"
                && manifest.FilasCapturadas + manifest.UniversoIndeterminado + manifest.UniversoExcluidoJustificado == manifest.UniversoEsperado,
                cancellationToken);
            if (!hasRequestedCycle)
            {
                var latestCycle = await db.IndicatorCaptureManifests.AsNoTracking()
                    .Where(manifest => manifest.CicloHito == "apertura" && manifest.VersionCalculo == 2
                        && manifest.Finalizada && manifest.Estado != "Incompleta"
                        && manifest.FilasCapturadas + manifest.UniversoIndeterminado + manifest.UniversoExcluidoJustificado == manifest.UniversoEsperado)
                    .OrderByDescending(manifest => manifest.Anio)
                    .ThenByDescending(manifest => manifest.Mes)
                    .ThenByDescending(manifest => manifest.CapturaVersion)
                    .Select(manifest => new { manifest.Anio, manifest.Mes })
                    .FirstOrDefaultAsync(cancellationToken);
                if (latestCycle is not null)
                    requested = new YearMonth(latestCycle.Anio, latestCycle.Mes);
            }
        }
        var requestedHito = query.CicloHito;
        var cycleClosed = false;
        if (cycleView)
        {
            var openingManifest = await db.IndicatorCaptureManifests.AsNoTracking()
                .Where(x => x.Anio == requested.Year && x.Mes == requested.Month && x.CicloHito == "apertura"
                    && x.VersionCalculo == 2 && x.Finalizada && x.Estado != "Incompleta"
                    && x.FilasCapturadas + x.UniversoIndeterminado + x.UniversoExcluidoJustificado == x.UniversoEsperado)
                .OrderByDescending(x => x.CapturaVersion)
                .FirstOrDefaultAsync(cancellationToken);
            var closureManifest = await db.IndicatorCaptureManifests.AsNoTracking()
                .Where(x => x.Anio == requested.Year && x.Mes == requested.Month && x.CicloHito == "cierre"
                    && x.VersionCalculo == 2 && x.Finalizada && x.Estado != "Incompleta"
                    && x.FilasCapturadas + x.UniversoIndeterminado + x.UniversoExcluidoJustificado == x.UniversoEsperado)
                .OrderByDescending(x => x.CapturaVersion)
                .FirstOrDefaultAsync(cancellationToken);
            cycleClosed = closureManifest is not null
                && (openingManifest is null || closureManifest.FechaCapturaUtc >= openingManifest.FechaCapturaUtc);

            if (string.Equals(requestedHito, "ciclo", StringComparison.OrdinalIgnoreCase))
            {
                if (cycleClosed)
                    requestedHito = "cierre";
                else
                {
                    var latest = await db.IndicatorCaptureManifests.AsNoTracking()
                        .Where(manifest => manifest.Anio == requested.Year && manifest.Mes == requested.Month
                            && manifest.CicloHito == "seguimiento" && manifest.VersionCalculo == 2
                            && manifest.Finalizada && manifest.Estado != "Incompleta"
                            && manifest.FilasCapturadas + manifest.UniversoIndeterminado + manifest.UniversoExcluidoJustificado == manifest.UniversoEsperado
                            && (openingManifest == null || manifest.FechaCapturaUtc >= openingManifest.FechaCapturaUtc))
                        .OrderByDescending(manifest => manifest.FechaCapturaUtc)
                        .ThenByDescending(manifest => manifest.CapturaVersion)
                        .Select(manifest => new { manifest.CicloHito, manifest.FechaFotografia })
                        .FirstOrDefaultAsync(cancellationToken);
                    requestedHito = latest?.CicloHito ?? "apertura";
                    if (latest is not null && query.FechaFotografia is null)
                        query = query with { FechaFotografia = latest.FechaFotografia };
                }
            }
        }

        // Alcance: Admin/RRHH ve todo; un jefe solo su árbol (mismo CTE que la matriz).
        var requestedVersion = requestedHito == "operativo" ? (short)1 : (short)2;
        var versionQuery = db.IndicatorSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.Anio == (short)requested.Year && snapshot.Mes == (byte)requested.Month
                && snapshot.CicloHito == requestedHito && snapshot.VersionCalculo == requestedVersion);
        if (cycleView)
            versionQuery = versionQuery.Where(snapshot => snapshot.FechaFotografia == query.FechaFotografia);
        short? latestCaptureVersion;
        if (cycleView && requestedHito != "avance")
        {
            var validManifests = db.IndicatorCaptureManifests.AsNoTracking()
                .Where(manifest => manifest.Anio == requested.Year && manifest.Mes == requested.Month
                    && manifest.CicloHito == requestedHito && manifest.VersionCalculo == 2
                    && manifest.Finalizada && manifest.Estado != "Incompleta"
                    && manifest.FilasCapturadas + manifest.UniversoIndeterminado + manifest.UniversoExcluidoJustificado == manifest.UniversoEsperado);
            if (requestedHito == "seguimiento")
                validManifests = validManifests.Where(manifest => manifest.FechaFotografia == query.FechaFotografia);
            latestCaptureVersion = await validManifests.MaxAsync(manifest => (short?)manifest.CapturaVersion, cancellationToken);
        }
        else
        {
            latestCaptureVersion = await versionQuery.MaxAsync(snapshot => (short?)snapshot.CapturaVersion, cancellationToken);
        }
        var snapshots = latestCaptureVersion is { } captureVersion
            ? versionQuery.Where(snapshot => snapshot.CapturaVersion == captureVersion)
            : versionQuery.Where(_ => false);
        IReadOnlyCollection<int>? scopedEmployeeIds = null;
        if (!unrestricted)
        {
            var teamIds = await TeamHierarchy.GetEmployeeIdsAsync(db, bossEmployeeId, cancellationToken);
            scopedEmployeeIds = teamIds;
            snapshots = snapshots.Where(snapshot => teamIds.Contains(snapshot.EmployeeId));
        }

        List<(int Anio, int Mes, bool Cerrado)> monthRows = [];
        if (!cycleView)
        {
            var monthRowsQuery = await snapshots
                .Select(snapshot => new { snapshot.Anio, snapshot.Mes, snapshot.Cerrado })
                .Distinct()
                .ToListAsync(cancellationToken);
            monthRows = monthRowsQuery.Select(row => ((int)row.Anio, (int)row.Mes, row.Cerrado)).ToList();
        }

        // En la vista de ciclo el selector son los ciclos abiertos (mes inicial del horizonte),
        // no los hitos intermedios retirados.
        List<IndicatorMonthOption> options;
        if (cycleView)
        {
            var cycleStarts = await db.IndicatorCaptureManifests.AsNoTracking()
                .Where(manifest => manifest.CicloHito == "apertura" && manifest.VersionCalculo == 2
                    && manifest.Finalizada && manifest.Estado != "Incompleta"
                    && manifest.FilasCapturadas + manifest.UniversoIndeterminado + manifest.UniversoExcluidoJustificado == manifest.UniversoEsperado)
                .Select(manifest => new { manifest.Anio, manifest.Mes })
                .Distinct()
                .ToListAsync(cancellationToken);
            var closedCycles = (await db.IndicatorCaptureManifests.AsNoTracking()
                .Where(x => x.CicloHito == "cierre" && x.VersionCalculo == 2 && x.Finalizada)
                .Select(x => new { x.Anio, x.Mes })
                .ToListAsync(cancellationToken))
                .Select(x => ((int)x.Anio, (int)x.Mes))
                .ToHashSet();

            options = cycleStarts
                .Select(item => new YearMonth(item.Anio, item.Mes))
                .OrderByDescending(cycle => cycle)
                .Select(cycle => new IndicatorMonthOption(
                    cycle.Year,
                    cycle.Month,
                    IndicatorCycleCalendar.Etiqueta(cycle.FirstDay),
                    closedCycles.Contains((cycle.Year, cycle.Month)),
                    HasData: true))
                .ToList();
        }
        else
        {
            var currentMonth = YearMonth.Of(today);
            var lastSnapshotMonth = monthRows.Count == 0
                ? currentMonth
                : monthRows.Select(row => new YearMonth(row.Anio, row.Mes)).Max();
            var lastVisibleMonth = lastSnapshotMonth > currentMonth ? lastSnapshotMonth : currentMonth;
            var rangeEnd = lastVisibleMonth.AddMonths(3);

            options = new List<IndicatorMonthOption>();
            for (var month = PrimerMes; month <= rangeEnd; month = month.AddMonths(1))
            {
                var monthRowsForOption = monthRows.Where(row => row.Anio == month.Year && row.Mes == month.Month).ToList();
                var cerrado = monthRowsForOption.Any(row => row.Cerrado);
                options.Add(new IndicatorMonthOption(
                    month.Year, month.Month, MonthLabel(month.Year, month.Month), cerrado,
                    HasData: monthRowsForOption.Count > 0));
            }

            options = [.. options
                .OrderByDescending(option => option.Anio)
                .ThenByDescending(option => option.Mes)];
        }

        var snapshotRowsTimer = System.Diagnostics.Stopwatch.StartNew();
        var dataRows = await snapshots
            .Where(snapshot => snapshot.Anio == (short)requested.Year && snapshot.Mes == (byte)requested.Month)
            .Select(snapshot => new
            {
                snapshot.SnapshotId,
                snapshot.EmployeeId,
                snapshot.CicloHito,
                snapshot.VersionCalculo,
                snapshot.Employee.FullName,
                snapshot.Employee.Email,
                Area = snapshot.Employee.Area != null ? snapshot.Employee.Area.Name : null,
                Cargo = snapshot.Employee.Cargo != null ? snapshot.Employee.Cargo.Name : null,
                snapshot.DiasNecesarios,
                snapshot.DiasNecesariosOperativoCarry,
                snapshot.DiasNecesariosVencidos,
                snapshot.DiasNecesariosPorVencer,
                snapshot.DiasCubiertosVencidos,
                snapshot.DiasCubiertosPorVencer,
                snapshot.DiasNecesariosDevengo,
                snapshot.DiasSaldoRiesgo,
                snapshot.DiasSaldoDevengo,
                snapshot.DiasPlanificados,
                snapshot.DiasRegistrados,
                snapshot.DiasEjecutados,
                snapshot.DiasPlanificadosTotal,
                snapshot.DiasRegistradosTotal,
                snapshot.DiasEjecutadosTotal,
                snapshot.DiasCortadosPorVencimiento,
                snapshot.DiasRegistradosSinPlan,
                snapshot.DiasSinVencimiento,
                snapshot.SaldoDisponible,
                snapshot.EsGoceNormal,
                snapshot.Cerrado,
                snapshot.ActualizadoEn
            })
            .ToListAsync(cancellationToken);
        logger?.LogInformation("Indicadores lectura: snapshot_rows_ms={ElapsedMs}; filas={Rows}; unrestricted={Unrestricted}.", snapshotRowsTimer.ElapsedMilliseconds, dataRows.Count, unrestricted);

        var data = dataRows.ToList();

        List<IndicatorCaptureManifest> manifestRows;
        List<IndicatorCycleMilestoneDto> milestones = [];
        List<IndicatorCycleHistoryDto> cycleHistory = [];
        if (summaryOnly)
        {
            var manifestHitos = requestedHito == "apertura" ? new[] { "apertura" } : [requestedHito, "apertura"];
            manifestRows = await db.IndicatorCaptureManifests.AsNoTracking()
                .Where(item => item.Anio == requested.Year && item.Mes == requested.Month
                    && item.VersionCalculo == 2 && manifestHitos.Contains(item.CicloHito))
                .ToListAsync(cancellationToken);
        }
        else
        {
        var cycleSnapshots = db.IndicatorSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.Anio == (short)requested.Year && snapshot.Mes == (byte)requested.Month
                               && snapshot.VersionCalculo == 2 && snapshot.CicloHito != "operativo")
            .Select(snapshot => new
            {
                snapshot.EmployeeId,
                snapshot.CicloHito,
                snapshot.CapturaVersion,
                snapshot.FechaFotografia,
                snapshot.FechaReferencia,
                snapshot.DiasNecesarios,
                snapshot.SaldoDisponible,
                snapshot.DiasRegistrados,
                snapshot.ActualizadoEn
            })
            .AsQueryable();
        if (scopedEmployeeIds is not null)
            cycleSnapshots = cycleSnapshots.Where(snapshot => scopedEmployeeIds.Contains(snapshot.EmployeeId));
        var milestoneRows = await cycleSnapshots.ToListAsync(cancellationToken);
        var latestMilestoneVersion = milestoneRows.GroupBy(row => row.CicloHito)
            .ToDictionary(group => group.Key, group => group.Max(row => row.CapturaVersion));
        milestoneRows = milestoneRows
            .Where(row => row.CapturaVersion == latestMilestoneVersion[row.CicloHito])
            .ToList();
        manifestRows = await db.IndicatorCaptureManifests.AsNoTracking()
            .Where(x => x.Anio == requested.Year && x.Mes == requested.Month && x.VersionCalculo == 2)
            .ToListAsync(cancellationToken);
        milestones = new[]
        {
            (Code: "apertura", Label: "Apertura de ciclo", Mode: SnapshotMode.Apertura),
            (Code: "seguimiento", Label: "Seguimiento mensual", Mode: SnapshotMode.SeguimientoCiclo),
            (Code: "cierre", Label: "Cierre de ciclo", Mode: SnapshotMode.CierreCiclo)
        }.Select(spec =>
        {
            var rows = milestoneRows.Where(row => row.CicloHito == spec.Code
                && (spec.Code != "seguimiento" || row.FechaFotografia == query.FechaFotografia)).ToList();
            var aperturaRows = milestoneRows.Where(row => row.CicloHito == "apertura").ToList();
            var manifest = manifestRows.Where(row => row.CicloHito == spec.Code)
                .OrderByDescending(row => row.FechaFotografia ?? DateOnly.MinValue)
                .ThenByDescending(row => row.CapturaVersion)
                .FirstOrDefault(row => spec.Code != "seguimiento" || row.FechaFotografia == query.FechaFotografia);
            var scheduled = manifest?.FechaProgramada ?? ScheduledDate(requested, spec.Mode);
            var state = manifest is null
                ? today <= scheduled ? "Pendiente" : "No disponible"
                : !manifest.Finalizada ? "Incompleta" : manifest.Estado;
            var need = aperturaRows.Sum(row => row.DiasNecesarios);
            return new IndicatorCycleMilestoneDto(
                spec.Code,
                spec.Label,
                manifest?.FechaReferencia ?? (rows.Count == 0 ? null : rows.Max(row => row.FechaReferencia)),
                need,
                rows.Sum(row => Math.Clamp(row.DiasNecesarios - row.SaldoDisponible, 0m, row.DiasNecesarios)),
                rows.Sum(row => row.DiasRegistrados),
                manifest?.Finalizada == true,
                scheduled,
                manifest?.FechaCapturaUtc,
                state);
        }).ToList();

        var cycleHistoryQuery = db.IndicatorSnapshots.AsNoTracking()
                .Where(snapshot => snapshot.CicloHito == "apertura" && snapshot.VersionCalculo == 2);
        if (scopedEmployeeIds is not null)
            cycleHistoryQuery = cycleHistoryQuery.Where(snapshot => scopedEmployeeIds.Contains(snapshot.EmployeeId));
        var cycleHistoryRows = (await cycleHistoryQuery
                .Select(snapshot => new { snapshot.Anio, snapshot.Mes, snapshot.CapturaVersion, snapshot.DiasNecesarios })
                .ToListAsync(cancellationToken))
            .GroupBy(snapshot => new { snapshot.Anio, snapshot.Mes })
            .Select(group =>
            {
                var latest = group.Max(row => row.CapturaVersion);
                return new
                {
                    group.Key.Anio,
                    group.Key.Mes,
                    Necesidad = group.Where(row => row.CapturaVersion == latest).Sum(row => row.DiasNecesarios)
                };
            })
            .ToList();
        var closedHistory = (await db.IndicatorCaptureManifests.AsNoTracking()
            .Where(x => x.CicloHito == "cierre" && x.VersionCalculo == 2 && x.Finalizada)
            .Select(x => new { x.Anio, x.Mes })
            .ToListAsync(cancellationToken))
            .Select(x => (x.Anio, x.Mes))
            .ToHashSet();
        cycleHistory = cycleHistoryRows
            .Select(row =>
            {
                var inicio = new DateOnly(row.Anio, row.Mes, 1);
                return new IndicatorCycleHistoryDto(
                    row.Anio,
                    row.Mes,
                    IndicatorCycleCalendar.Etiqueta(inicio),
                    row.Necesidad,
                    closedHistory.Contains((row.Anio, row.Mes)));
            })
            .OrderByDescending(row => row.Anio)
            .ThenByDescending(row => row.Mes)
            .ToList();
        }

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
                row.DiasSinVencimiento,
                row.DiasNecesariosDevengo,
                row.DiasSaldoRiesgo,
                row.DiasSaldoDevengo,
                CoberturaRiesgo: ResolveCoverageRiesgo(
                    row.DiasNecesarios, row.SaldoDisponible, row.DiasPlanificados, row.DiasRegistrados),
                NecesarioVencido: row.DiasNecesariosVencidos,
                NecesarioPorVencer: row.DiasNecesariosPorVencer,
                CoberturaVencidos: row.DiasCubiertosVencidos,
                CoberturaPorVencer: row.DiasCubiertosPorVencer,
                NecesarioOperativoCarry: row.DiasNecesariosOperativoCarry))
            .OrderByDescending(row => row.Necesario)
            .ThenBy(row => row.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // La estructura organizacional es vigente (no forma parte de la captura). Se carga en
        // bloque desde el maestro para enriquecer las filas del ciclo sin consultas N+1.
        var organizationTimer = System.Diagnostics.Stopwatch.StartNew();
        var rowEmployeeIds = rows.Select(row => row.EmployeeId).ToArray();
        if (rowEmployeeIds.Length > 0)
        {
            var organization = await db.Employees.AsNoTracking()
                .Where(employee => rowEmployeeIds.Contains(employee.EmployeeId))
                .Select(employee => new
                {
                    employee.EmployeeId,
                    employee.Company!.Name,
                    Departamento = employee.Departamento ?? (employee.Area == null ? null : employee.Area.DepartmentName),
                    Area = employee.Area == null ? null : employee.Area.Name,
                    Cargo = employee.Cargo == null ? null : employee.Cargo.Name,
                    BossId = employee.BossIdMap ?? employee.BossId
                })
                .ToListAsync(cancellationToken);
            var bossIds = organization.Where(item => item.BossId.HasValue)
                .Select(item => item.BossId!.Value).Distinct().ToArray();
            var bossNames = await db.Employees.AsNoTracking()
                .Where(employee => bossIds.Contains(employee.EmployeeId))
                .Select(employee => new { employee.EmployeeId, employee.FullName })
                .ToDictionaryAsync(item => item.EmployeeId, item => item.FullName, cancellationToken);
            var organizationByEmployee = organization.ToDictionary(item => item.EmployeeId);
            rows = rows.Select(row => organizationByEmployee.TryGetValue(row.EmployeeId, out var org)
                    ? row with
                    {
                        Empresa = org.Name,
                        Departamento = org.Departamento,
                        Area = org.Area ?? row.Area,
                        Cargo = org.Cargo ?? row.Cargo,
                        JefeEmployeeId = org.BossId,
                        Jefe = org.BossId is { } bossId && bossNames.TryGetValue(bossId, out var bossName)
                            ? bossName
                            : null
                    }
                    : row)
                .ToList();
        }
        logger?.LogInformation("Indicadores lectura: enriquecimiento_organizacional_ms={ElapsedMs}; empleados={Employees}.",
            organizationTimer.ElapsedMilliseconds, rowEmployeeIds.Length);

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
            rows.Sum(row => row.SinVencimiento),
            rows.Sum(row => row.NecesidadDiasGanados),
            rows.Sum(row => row.SaldoRiesgo),
            rows.Sum(row => row.SaldoDiasGanados),
            CoberturaRiesgo: riskRows.Sum(row => row.CoberturaRiesgo))
        {
            NecesarioVencido = riskRows.Sum(row => row.NecesarioVencido),
            NecesarioPorVencer = riskRows.Sum(row => row.NecesarioPorVencer),
            CoberturaVencidos = riskRows.Sum(row => row.CoberturaVencidos),
            CoberturaPorVencer = riskRows.Sum(row => row.CoberturaPorVencer),
            NecesarioOperativoCarry = rows.Sum(row => row.NecesarioOperativoCarry)
        };

        var goce = new GoceNormalSummaryDto(
            goceRows.Sum(row => row.PlanificadoTotal),
            goceRows.Sum(row => row.EjecutadoTotal),
            goceRows.Count);

        // Riesgo de meses posteriores: explica por qué un colaborador con saldo no aparece en
        // el embudo del mes. Se excluyen quienes sí tienen riesgo en el mes consultado y se
        // conserva el vencimiento más cercano de cada colaborador.
        var selectedManifest = manifestRows
            .Where(row => row.CicloHito == requestedHito
                && row.Finalizada && row.Estado != "Incompleta"
                && row.FilasCapturadas + row.UniversoIndeterminado + row.UniversoExcluidoJustificado == row.UniversoEsperado
                && (row.FechaFotografia == query.FechaFotografia || !query.FechaFotografia.HasValue))
            .OrderByDescending(row => row.CapturaVersion)
            .FirstOrDefault();
        var selectedCaptureVersion = selectedManifest?.CapturaVersion ?? 1;
        var openingCaptureVersion = manifestRows.Where(row => row.CicloHito == "apertura")
            .Where(row => row.Finalizada && row.Estado != "Incompleta"
                && row.FilasCapturadas + row.UniversoIndeterminado + row.UniversoExcluidoJustificado == row.UniversoEsperado)
            .OrderByDescending(row => row.CapturaVersion)
            .Select(row => (short?)row.CapturaVersion)
            .FirstOrDefault() ?? selectedCaptureVersion;
        List<FutureRiskItemDto> futureRisk = [];
        List<IndicatorCaptureExceptionDto> exceptions = [];
        var futureHireEmployees = 0;
        var excludedEmployees = 0;
        var indeterminateEmployees = 0;
        if (!summaryOnly)
        {
        var currentRiskIds = riskRows.Select(row => row.EmployeeId).ToHashSet();
        var futureCutoff = requested.AddMonths(12);
        var futureCandidatesQuery = db.IndicatorSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.CicloHito == "operativo" && snapshot.VersionCalculo == 1)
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
            });
        if (scopedEmployeeIds is not null)
            futureCandidatesQuery = futureCandidatesQuery.Where(row => scopedEmployeeIds.Contains(row.EmployeeId));
        var futureCandidates = await futureCandidatesQuery.ToListAsync(cancellationToken);

        futureRisk = futureCandidates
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
        }
        else
        {
            var employeeBySnapshot = data.ToDictionary(row => row.SnapshotId,
                row => (row.EmployeeId, row.FullName));
            var selectedSnapshotIds = data.Select(row => row.SnapshotId).ToArray();
            if (selectedSnapshotIds.Length > 0)
            {
                var needDetailsTimer = System.Diagnostics.Stopwatch.StartNew();
                var needDetails = await db.IndicatorSnapshotNeedDetails.AsNoTracking()
                    .Where(detail => selectedSnapshotIds.Contains(detail.SnapshotId) && detail.DiasNecesarios > 0)
                    .Select(detail => new { detail.SnapshotId, detail.FechaVencimiento, detail.DiasNecesarios })
                    .ToListAsync(cancellationToken);
                futureRisk = needDetails
                    .Where(detail => employeeBySnapshot.ContainsKey(detail.SnapshotId))
                    .GroupBy(detail => new
                    {
                        employeeBySnapshot[detail.SnapshotId].EmployeeId,
                        employeeBySnapshot[detail.SnapshotId].FullName,
                        Year = detail.FechaVencimiento.Year,
                        Month = detail.FechaVencimiento.Month
                    })
                    .Select(group => new FutureRiskItemDto(group.Key.EmployeeId, group.Key.FullName,
                        group.Key.Year, group.Key.Month, group.Sum(row => row.DiasNecesarios)))
                    .OrderBy(row => row.Anio).ThenBy(row => row.Mes).ThenBy(row => row.FullName)
                    .ToList();
                logger?.LogInformation("Indicadores resumen: detalle_vencimientos_ms={ElapsedMs}; filas={Rows}.",
                    needDetailsTimer.ElapsedMilliseconds, needDetails.Count);
            }
        }

        if (!summaryOnly)
        {
        var exceptionMilestones = cycleView && requestedHito != "apertura"
            ? new[] { requestedHito, "apertura" }
            : [requestedHito];
        var exceptionsQuery = db.IndicatorCaptureExceptions.AsNoTracking()
            .Where(row => row.Anio == (short)requested.Year && row.Mes == (byte)requested.Month
                && exceptionMilestones.Contains(row.CicloHito)
                && row.CapturaVersion == (row.CicloHito == "apertura" ? openingCaptureVersion : selectedCaptureVersion)
                && (row.CicloHito == "apertura"
                    ? row.FechaFotografia == null
                    : row.FechaFotografia == query.FechaFotografia)
                && row.Estado != "Resuelta");
        if (scopedEmployeeIds is not null)
            exceptionsQuery = exceptionsQuery.Where(row => scopedEmployeeIds.Contains(row.EmployeeId));
        exceptions = await exceptionsQuery
            .OrderBy(row => row.EmployeeId)
            .Select(row => new IndicatorCaptureExceptionDto(
                row.ExceptionId, row.EmployeeId, row.Employee.FullName, row.TipoExcepcion,
                row.Estado, row.Motivo, row.DiasConocidos, row.DiasIndeterminados,
                row.Periodo, row.Bolsa, row.FechaVencimiento))
            .ToListAsync(cancellationToken);
        futureHireEmployees = exceptions.Where(row => row.TipoExcepcion == "IngresoFuturo")
            .Select(row => row.EmployeeId).Distinct().Count();
        excludedEmployees = exceptions.Where(row => row.TipoExcepcion == "ExclusionDependencia")
            .Select(row => row.EmployeeId).Distinct().Count();
        indeterminateEmployees = exceptions.Where(row => row.TipoExcepcion is not ("ExclusionDependencia" or "IngresoFuturo"))
            .Select(row => row.EmployeeId).Distinct().Count();
        }
        var hasSelectedPhoto = data.Count > 0 || selectedManifest?.Finalizada == true;
        var photos = manifestRows
            .OrderByDescending(row => row.FechaCapturaUtc)
            .Select(row => new IndicatorPhotoOption(
                PhotoKey(row.CicloHito, row.FechaFotografia),
                $"{PhotoLabel(row.CicloHito)} · {row.FechaFotografia?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "Fecha de apertura"}",
                row.CicloHito, row.FechaFotografia, row.FechaProgramada, row.FechaReferencia,
                row.FechaCapturaUtc, row.Estado, row.Finalizada))
            .ToList();
        var baselineManifestForGoals = manifestRows
            .Where(row => row.CicloHito == "apertura" && row.Finalizada && row.Estado != "Incompleta"
                && row.FilasCapturadas + row.UniversoIndeterminado + row.UniversoExcluidoJustificado == row.UniversoEsperado)
            .OrderByDescending(row => row.CapturaVersion)
            .FirstOrDefault();
        var goalsDto = baselineManifestForGoals is null
            ? new IndicatorGoalsDto(new DateOnly(requested.Year, requested.Month, 1), 100m, 95m, 50m)
            : new IndicatorGoalsDto(new DateOnly(requested.Year, requested.Month, 1),
                baselineManifestForGoals.ObjetivoPlanificacion, baselineManifestForGoals.ObjetivoRegistroBuk,
                baselineManifestForGoals.ObjetivoGoce);
        var result = new VacationIndicatorsDto(
            requested.Year,
            requested.Month,
            data.Count > 0 && data[0].Cerrado,
            data.Count == 0 ? selectedManifest?.FechaCapturaUtc : data.Max(row => row.ActualizadoEn),
            hasSelectedPhoto,
            options,
            rows,
            totals,
            goce)
        {
            FutureRisk = futureRisk,
            CycleMilestones = milestones,
            CycleHistory = cycleHistory,
            Fotografias = photos,
            FotografiaSeleccionada = PhotoKey(requestedHito, query.FechaFotografia),
            Objetivos = goalsDto,
            CycleView = cycleView,
            CycleClosed = cycleClosed,
            IngresosFuturosExcluidos = futureHireEmployees,
            UniversoEsperado = selectedManifest is { UniversoEsperado: > 0 }
                ? unrestricted ? selectedManifest.UniversoEsperado : data.Count + indeterminateEmployees
                : selectedManifest?.FilasCapturadas ?? data.Count + indeterminateEmployees,
            UniversoEvaluado = selectedManifest is { UniversoEvaluado: > 0 }
                ? unrestricted ? selectedManifest.UniversoEvaluado : data.Count
                : selectedManifest?.FilasCapturadas ?? data.Count,
            UniversoIndeterminado = unrestricted ? selectedManifest?.UniversoIndeterminado ?? indeterminateEmployees : indeterminateEmployees,
            UniversoExcluidoJustificado = unrestricted
                ? selectedManifest?.UniversoExcluidoJustificado ?? excludedEmployees
                : excludedEmployees,
            EsProvisional = unrestricted
                ? selectedManifest?.UniversoIndeterminado > 0 || selectedManifest?.UniversoExcluidoJustificado > 0
                    || exceptions.Any(row => row.TipoExcepcion != "IngresoFuturo")
                : indeterminateEmployees > 0 || excludedEmployees > 0,
            Excepciones = exceptions
        };
        logger?.LogInformation("Indicadores lectura completada: ciclo={Cycle}; empleados={Employees}; total_ms={ElapsedMs}; hitos={Milestones}; excepciones={Exceptions}.",
            $"{requested.Year:D4}-{requested.Month:D2}", result.Rows.Count, readTimer.ElapsedMilliseconds, result.CycleMilestones.Count, result.Excepciones.Count);
        return result;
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
        var dataRows = await snapshots
            .Where(snapshot => snapshot.CicloHito == "cierre" && snapshot.VersionCalculo == 2)
            .Where(snapshot => (snapshot.Anio > from.Year || (snapshot.Anio == from.Year && snapshot.Mes >= from.Month))
                               && (snapshot.Anio < to.Year || (snapshot.Anio == to.Year && snapshot.Mes <= to.Month)))
            .Select(snapshot => new
            {
                snapshot.EmployeeId,
                snapshot.CicloHito,
                snapshot.VersionCalculo,
                snapshot.Employee.FullName,
                snapshot.Employee.Email,
                Area = snapshot.Employee.Area != null ? snapshot.Employee.Area.Name : null,
                snapshot.Anio,
                snapshot.Mes,
                snapshot.DiasNecesarios,
                snapshot.DiasNecesariosDevengo,
                snapshot.DiasSaldoRiesgo,
                snapshot.DiasSaldoDevengo,
                snapshot.DiasPlanificados,
                snapshot.DiasRegistrados,
                snapshot.DiasPlanificadosTotal,
                snapshot.DiasRegistradosTotal,
                snapshot.DiasEjecutadosTotal,
                snapshot.SaldoDisponible,
                snapshot.ActualizadoEn
            })
            .ToListAsync(cancellationToken);

        var data = dataRows.ToList();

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
                    monthRows.Sum(row => row.DiasEjecutadosTotal),
                    monthRows.Sum(row => row.DiasNecesariosDevengo),
                    monthRows.Sum(row => row.DiasSaldoRiesgo),
                    monthRows.Sum(row => row.DiasSaldoDevengo),
                    CoberturaRiesgo: monthRows.Sum(row => ResolveCoverageRiesgo(
                        row.DiasNecesarios, row.SaldoDisponible, row.DiasPlanificados, row.DiasRegistrados)));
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
                            cell.DiasEjecutadosTotal,
                            cell.DiasNecesariosDevengo,
                            cell.DiasSaldoRiesgo,
                            cell.DiasSaldoDevengo,
                            CoberturaRiesgo: ResolveCoverageRiesgo(
                                cell.DiasNecesarios, cell.SaldoDisponible, cell.DiasPlanificados, cell.DiasRegistrados))
                        : new IndicatorProjectionCellDto(month.Year, month.Month, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))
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

    public async Task<IReadOnlyList<SnapshotResult>> CapturePendingAsync(
        CancellationToken cancellationToken = default,
        bool manual = false)
    {
        var today = clock.PeruToday();
        var currentMonth = YearMonth.Of(today);
        var results = new List<SnapshotResult>();
        IndicatorFactContext facts;
        await using (var factDb = await dbContextFactory.CreateDbContextAsync(cancellationToken))
            facts = await LoadFactsAsync(factDb, cancellationToken);

        if (manual)
        {
            var openCycles = await GetOpenCyclesAsync(cancellationToken);
            foreach (var cycle in openCycles)
            {
                logger?.LogInformation("Trigger Manual actualiza avance: ciclo={Cycle}, fechaEfectiva={EffectiveDate}.", cycle, today);
                results.Add(await CaptureWithFactsAsync(cycle.Year, cycle.Month, SnapshotMode.AvanceCiclo,
                    captureDate: today, allowOffSchedule: false, photoDate: null, scheduledDate: null,
                    facts: facts, cancellationToken: cancellationToken));
            }

        }

        var open = await GetOpenCyclesAsync(cancellationToken);
        var monthlyPhotoDue = today.Day >= 5;
        var scheduledPhotoDate = new DateOnly(today.Year, today.Month, 5);
        if (!manual && monthlyPhotoDue)
        {
            // Cada ciclo se sigue de forma independiente. El cierre ocurre solo después de
            // terminar el tercer mes; una apertura posterior nunca lo cierra anticipadamente.
            foreach (var cycle in open)
            {
                var horizonEnd = IndicatorCycleCalendar.FinHorizonte(cycle.FirstDay);
                var closeDate = horizonEnd.AddMonths(1);
                closeDate = new DateOnly(closeDate.Year, closeDate.Month, 5);
                if (today >= closeDate)
                {
                    results.Add(await CaptureWithFactsAsync(cycle.Year, cycle.Month, SnapshotMode.CierreCiclo,
                        captureDate: today, allowOffSchedule: today > closeDate.AddDays(1), photoDate: null,
                        scheduledDate: null, facts: facts, cancellationToken: cancellationToken));
                }
                else if (cycle != currentMonth && !await HasPhotoInMonthAsync(cycle, today, cancellationToken))
                {
                    results.Add(await CaptureWithFactsAsync(cycle.Year, cycle.Month, SnapshotMode.SeguimientoCiclo,
                        captureDate: today, allowOffSchedule: today > scheduledPhotoDate.AddDays(1),
                        photoDate: today, scheduledDate: scheduledPhotoDate, facts: facts,
                        cancellationToken: cancellationToken));
                }
            }

        }

        // Los avances diarios son reemplazables y no alteran línea base ni fotos oficiales.
        if (manual || !monthlyPhotoDue || results.Count == 0)
        {
            foreach (var cycle in await GetOpenCyclesAsync(cancellationToken))
                results.Add(await CaptureWithFactsAsync(cycle.Year, cycle.Month, SnapshotMode.AvanceCiclo,
                    captureDate: today, allowOffSchedule: false, photoDate: null, scheduledDate: null,
                    facts: facts, cancellationToken: cancellationToken));
        }

        // Mantiene V1 operativo para la matriz y consumidores legados; no participa en V2.
        // El interruptor permite retirarlo despu�s de validar equivalencia y consumidores.
        if (captureOptions?.Value.WriteLegacyOperationalSnapshots ?? true)
        {
            for (var offset = 0; offset < 4; offset++)
            {
                var month = currentMonth.AddMonths(offset);
                if (month < PrimerMes) continue;
                results.Add(await CaptureWithFactsAsync(month.Year, month.Month, SnapshotMode.Diario,
                    captureDate: null, allowOffSchedule: false, photoDate: null, scheduledDate: null,
                    facts: facts, cancellationToken: cancellationToken));
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<SnapshotResult>> CaptureOpeningPendingAsync(
        CancellationToken cancellationToken = default,
        bool manual = false)
    {
        var today = clock.PeruToday();
        var currentMonth = YearMonth.Of(today);
        if (currentMonth < YearMonth.Of(IndicatorCycleCalendar.PrimerCicloOficial)
            || (!manual && today.Day < 5)
            || await HasMilestoneAsync(currentMonth, "apertura", cancellationToken))
            return [];

        var scheduled = IndicatorCycleCalendar.FechaApertura(currentMonth.FirstDay);
        var late = today > scheduled.AddDays(1);
        logger?.LogInformation("Job Indicadores apertura: ciclo={Cycle}, fechaEfectiva={EffectiveDate}, fechaProgramada={ScheduledDate}, manual={Manual}.",
            currentMonth, today, scheduled, manual);
        return [await CaptureAsync(currentMonth.Year, currentMonth.Month, SnapshotMode.Apertura,
            cancellationToken, captureDate: today, allowOffSchedule: manual || late)];
    }

    private async Task<bool> HasMilestoneAsync(YearMonth cycle, string milestone, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.IndicatorCaptureManifests.AsNoTracking().AnyAsync(x =>
            x.Anio == cycle.Year && x.Mes == cycle.Month && x.CicloHito == milestone
            && x.VersionCalculo == 2 && x.Finalizada
            && x.Estado != "Incompleta"
            && x.FilasCapturadas + x.UniversoIndeterminado + x.UniversoExcluidoJustificado == x.UniversoEsperado,
            cancellationToken);
    }

    private async Task<bool> HasPhotoInMonthAsync(YearMonth cycle, DateOnly month, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.IndicatorCaptureManifests.AsNoTracking().AnyAsync(x =>
            x.Anio == cycle.Year && x.Mes == cycle.Month && x.CicloHito == "seguimiento"
            && x.VersionCalculo == 2 && x.Finalizada
            && x.FechaFotografia.HasValue
            && x.FechaFotografia.Value.Year == month.Year
            && x.FechaFotografia.Value.Month == month.Month, cancellationToken);
    }

    private async Task<IReadOnlyList<YearMonth>> GetOpenCyclesAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.IndicatorCaptureManifests.AsNoTracking()
            .Where(row => row.VersionCalculo == 2 && row.Finalizada && row.Estado != "Incompleta"
                && row.FilasCapturadas + row.UniversoIndeterminado + row.UniversoExcluidoJustificado == row.UniversoEsperado
                && (row.CicloHito == "apertura" || row.CicloHito == "cierre"))
            .Select(row => new { row.Anio, row.Mes, row.CicloHito, row.CapturaVersion, row.FechaCapturaUtc })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(row => (row.Anio, row.Mes))
            .Where(group =>
            {
                var opening = group.Where(row => row.CicloHito == "apertura")
                    .OrderByDescending(row => row.CapturaVersion).FirstOrDefault();
                if (opening is null) return false;
                var closure = group.Where(row => row.CicloHito == "cierre")
                    .OrderByDescending(row => row.FechaCapturaUtc)
                    .ThenByDescending(row => row.CapturaVersion).FirstOrDefault();
                return closure is null || closure.FechaCapturaUtc < opening.FechaCapturaUtc;
            })
            .Select(group => new YearMonth(group.Key.Anio, group.Key.Mes))
            .OrderBy(cycle => cycle)
            .ToList();
    }

    private static DateOnly ScheduledDate(YearMonth cycle, SnapshotMode mode, DateOnly? photoDate = null)
    {
        var inicioCiclo = cycle.FirstDay;
        return mode switch
        {
            SnapshotMode.Apertura => IndicatorCycleCalendar.FechaApertura(inicioCiclo),
            SnapshotMode.CierreCiclo => IndicatorCycleCalendar.FechaCierre(inicioCiclo),
            SnapshotMode.SeguimientoCiclo => photoDate ?? inicioCiclo.AddMonths(1).AddDays(4),
            SnapshotMode.AvanceCiclo => IndicatorCycleCalendar.FechaApertura(inicioCiclo),
            // Modos históricos: se conservan solo para lectura/recálculos antiguos.
            SnapshotMode.LineaBase => new DateOnly(inicioCiclo.Year, inicioCiclo.Month, 15),
            SnapshotMode.CierrePlanificacion => new DateOnly(inicioCiclo.Year, inicioCiclo.Month, 25),
            SnapshotMode.CierreBuk => new DateOnly(inicioCiclo.Year, inicioCiclo.Month, Math.Min(30, DateTime.DaysInMonth(inicioCiclo.Year, inicioCiclo.Month))),
            SnapshotMode.Definitiva => new DateOnly(inicioCiclo.Year, inicioCiclo.Month, 5),
            _ => inicioCiclo
        };
    }

    private static async Task PersistNeedDetailsAsync(
        IbrDbContext db,
        List<(IndicatorSnapshot Snapshot, IndicatorNeedBreakdown Need, string Classification, decimal Days)> pending,
        DateOnly horizonStart,
        DateOnly horizonEnd,
        CancellationToken cancellationToken)
    {
        if (pending.Count == 0) return;
        foreach (var group in pending.GroupBy(item => new
                 {
                     item.Snapshot.SnapshotId,
                     item.Classification,
                     NeedKey = IndicatorNeedProjector.BuildKey(
                         item.Snapshot.EmployeeId,
                         item.Need.EmploymentLinkId,
                         item.Need.EarningPeriodId,
                         item.Need.Period,
                         item.Need.BagType,
                         item.Need.Expiration,
                         item.Need.LedgerId)
                 }))
        {
            var item = group.First();
            db.IndicatorSnapshotNeedDetails.Add(new IndicatorSnapshotNeedDetail
            {
                SnapshotId = item.Snapshot.SnapshotId,
                EmployeeId = item.Snapshot.EmployeeId,
                LedgerId = item.Need.LedgerId,
                Periodo = item.Need.Period,
                VinculoLaboralId = item.Need.EmploymentLinkId,
                EarningPeriodId = item.Need.EarningPeriodId,
                Bolsa = item.Need.BagType,
                FechaVencimiento = item.Need.Expiration,
                Clasificacion = item.Classification,
                DiasNecesarios = group.Sum(row => row.Days),
                InicioHorizonte = horizonStart,
                FinHorizonte = horizonEnd,
                NeedKey = group.Key.NeedKey
            });
        }
        pending.Clear();
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task PersistExceptionsAsync(
        IbrDbContext db,
        IndicatorCaptureManifest? manifest,
        int anio,
        int mes,
        string milestone,
        short calculationVersion,
        short capturaVersion,
        DateOnly? photoDate,
        IReadOnlyList<ExceptionDraft> drafts,
        DateTime capturedAt,
        CancellationToken cancellationToken)
    {
        if (drafts.Count == 0) return;
        foreach (var draft in drafts)
        {
            var alreadyOpen = await db.IndicatorCaptureExceptions.AsNoTracking().AnyAsync(row =>
                row.Anio == (short)anio && row.Mes == (byte)mes && row.CicloHito == milestone
                && row.CapturaVersion == capturaVersion && row.FechaFotografia == photoDate
                && row.EmployeeId == draft.EmployeeId
                && row.TipoExcepcion == draft.TipoExcepcion
                && row.Estado != "Resuelta", cancellationToken);
            if (alreadyOpen) continue;
            db.IndicatorCaptureExceptions.Add(new IndicatorCaptureException
            {
                CaptureId = manifest?.CaptureId,
                Anio = (short)anio,
                Mes = (byte)mes,
                CicloHito = milestone,
                VersionCalculo = calculationVersion,
                CapturaVersion = capturaVersion,
                FechaFotografia = photoDate,
                EmployeeId = draft.EmployeeId,
                TipoExcepcion = draft.TipoExcepcion,
                Estado = draft.TipoExcepcion == "IngresoFuturo" ? "Excluida" : "Indeterminada",
                Motivo = draft.Motivo,
                VinculoLaboralId = draft.VinculoLaboralId,
                EarningPeriodId = draft.EarningPeriodId,
                Periodo = draft.Periodo,
                Bolsa = draft.Bolsa,
                FechaVencimiento = draft.FechaVencimiento,
                NeedKey = draft.NeedKey,
                DiasConocidos = draft.DiasConocidos,
                DiasIndeterminados = draft.DiasIndeterminados,
                DetectadoEnUtc = capturedAt
            });
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private sealed record ExceptionDraft(
        int EmployeeId,
        decimal? DiasConocidos,
        bool DiasIndeterminados,
        string TipoExcepcion,
        string Motivo,
        string? VinculoLaboralId,
        string? EarningPeriodId,
        string? Periodo,
        string? Bolsa,
        DateOnly? FechaVencimiento,
        string? NeedKey);

    private static PreparedInput BuildInput(
        YearMonth reportMonth,
        DateOnly today,
        IReadOnlyList<VacationLedgerFinal> ledger,
        IReadOnlyList<VacationPlan> plans,
        IReadOnlyList<VacationRequest> requests,
        IReadOnlyDictionary<int, VacationDefinition> definitions,
        int horizonDays,
        ExpiredDaysPolicy policy,
        DateOnly? cutoff = null,
        bool hasMasterLedger = false,
        IReadOnlyList<VacationEffectiveAssignmentRow>? effectiveGoce = null,
        bool useEffectiveGoceForExecution = false)
    {
        // Las solicitudes de Caja B no consumen la cadena normal del embudo.
        var normalRequests = requests
            .Where(request => !VacationFifoEngine.IsVencidaRequest(request, definitions))
            .ToList();

        // Saldo elegible del mes: sin truncos y con la política mensual ya aplicada.
        var prepared = BuildSlices(ledger, reportMonth, policy);

        var funnelRequests = normalRequests
            .Where(request => !PlanningCoverageBuilder.IsClosedStatus(request.Status))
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
                plan.CreatedAt ?? plan.UpdatedAt ?? DateTime.MinValue,
                IsMirror: string.Equals(VacationPlanOrigin.Resolve(plan), VacationPlanOrigin.BukEspejo, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var newEarnedRiskSlices = prepared.NewEarnedSlices
            .Where(slice => IsRiskSlice(slice, reportMonth))
            .ToList();
        var newEarnedRisk = newEarnedRiskSlices.Sum(slice => slice.Days);
        var newEarnedTotal = prepared.NewEarnedSlices.Sum(slice => slice.Days);

        var effectiveAllocations = BuildEffectiveAllocations(
            reportMonth, today, prepared.Slices, effectiveGoce ?? [], normalRequests,
            useRequestDates: useEffectiveGoceForExecution);
        var accountedGoceRisk = AccountedRiskGoce(reportMonth, today, effectiveAllocations);

        return new PreparedInput(
            new FunnelInput(reportMonth, today, prepared.Slices, funnelPlans, funnelRequests, horizonDays,
                HorizonMonths: 3, RequireExactBukMatch: false, NeedReferenceDate: today,
                Allocations: useEffectiveGoceForExecution ? effectiveAllocations : null),
            prepared.ExcludedPolicy,
            prepared.ExcludedTruncas,
            newEarnedRisk,
            newEarnedTotal,
            newEarnedRiskSlices,
            accountedGoceRisk);
    }

    internal static IReadOnlyList<FunnelAllocation> BuildEffectiveAllocations(
        YearMonth reportMonth,
        DateOnly today,
        IReadOnlyList<FifoSlice> slices,
        IReadOnlyList<VacationEffectiveAssignmentRow> effectiveGoce,
        IReadOnlyList<VacationRequest> requests,
        bool useRequestDates = true)
    {
        var reportStart = reportMonth.FirstDay;
        var cycleEnd = reportStart.AddMonths(3).AddDays(-1);
        var requestsById = requests.ToDictionary(request => request.VacationId);
        var slicesByAccount = slices
            .Where(slice => slice.LedgerId is not null)
            .GroupBy(AccountKey)
            .ToDictionary(group => group.Key, group => group
                .OrderBy(slice => slice.IsProtectedAccumulation)
                .ThenBy(slice => slice.Expiration ?? DateOnly.MaxValue)
                .ThenBy(slice => slice.LedgerId)
                .ToList());

        var allocations = new List<FunnelAllocation>();
        foreach (var assignment in effectiveGoce)
        {
            if (!assignment.IdentidadCompleta
                || assignment.Days <= 0m
                || !slicesByAccount.TryGetValue(AccountKey(assignment), out var matchingSlices))
                continue;

            DateOnly allocationStart;
            DateOnly allocationEnd;
            decimal attributedDays;
            DateOnly? effectiveMovementDate;
            if (useRequestDates)
            {
                // Fecha es la fecha contable del asiento, no la fecha de disfrute. La solicitud
                // aporta el intervalo real; solo se atribuye la fracción de asignación que cae desde
                // el inicio del ciclo hasta hoy. Un reprocesamiento tardío no cambia el mes de goce.
                if (!requestsById.TryGetValue(assignment.VacationId, out var request)) continue;
                var requestDays = request.EndDate.DayNumber - request.StartDate.DayNumber + 1m;
                if (requestDays <= 0m || request.EndDate < reportStart || request.StartDate > today
                    || request.StartDate > cycleEnd) continue;
                allocationStart = request.StartDate > reportStart ? request.StartDate : reportStart;
                allocationEnd = request.EndDate < today ? request.EndDate : today;
                if (allocationEnd > cycleEnd) allocationEnd = cycleEnd;
                if (allocationEnd < allocationStart) continue;
                var daysInCycle = allocationEnd.DayNumber - allocationStart.DayNumber + 1m;
                attributedDays = assignment.Days * daysInCycle / requestDays;
                if (attributedDays <= 0m) continue;
                effectiveMovementDate = null;
            }
            else
            {
                // Compatibilidad deliberada con snapshots V1: conservan la atribución histórica
                // por fecha contable. El cambio temporal aplica a la reconstrucción V2.
                if (assignment.MovementDate < reportStart || assignment.MovementDate > today) continue;
                allocationStart = assignment.MovementDate;
                allocationEnd = assignment.MovementDate;
                attributedDays = assignment.Days;
                effectiveMovementDate = assignment.MovementDate;
            }

            var slice = matchingSlices.FirstOrDefault();
            if (slice is null) continue;
            allocations.Add(new FunnelAllocation(
                assignment.VacationId,
                allocationStart,
                allocationEnd,
                slice.Expiration,
                attributedDays,
                slice.LedgerId,
                slice.BagType,
                slice.IsProtectedAccumulation,
                effectiveMovementDate,
                AlwaysRisk: slice.AlwaysRisk,
                Period: slice.Period,
                VinculoLaboralId: slice.EmploymentLinkId,
                EarningPeriodId: slice.EarningPeriodId));
        }
        return allocations;
    }

    private static IReadOnlyList<IndicatorNeedBreakdown> AccountedRiskGoce(
        YearMonth reportMonth,
        DateOnly today,
        IReadOnlyList<FunnelAllocation> allocations)
    {
        var reportStart = reportMonth.FirstDay;
        var horizonEnd = reportStart.AddMonths(3).AddDays(-1);
        return allocations
            .Where(allocation => !allocation.IsProtectedAccumulation
                && allocation.LedgerId is not null
                && allocation.Expiration is { } expiration
                && (allocation.AlwaysRisk || expiration < reportStart || expiration <= horizonEnd))
            .GroupBy(allocation => new
            {
                LedgerId = allocation.LedgerId!.Value,
                Period = allocation.Period ?? string.Empty,
                BagType = allocation.BagType ?? string.Empty,
                allocation.VinculoLaboralId,
                allocation.EarningPeriodId,
                Expiration = allocation.Expiration!.Value
            })
            .Select(group => new IndicatorNeedBreakdown(
                group.Key.LedgerId,
                group.Key.Period,
                group.Key.BagType,
                group.Key.VinculoLaboralId,
                group.Key.EarningPeriodId,
                group.Key.Expiration,
                group.Key.Expiration < today ? group.Sum(item => item.Days) : 0m,
                group.Key.Expiration >= reportStart && group.Key.Expiration <= horizonEnd ? group.Sum(item => item.Days) : 0m,
                group.Key.Expiration >= today && group.Key.Expiration < reportStart ? group.Sum(item => item.Days) : 0m))
            .Where(item => item.OverdueDays + item.UpcomingDays + item.TransitionDays > 0m)
            .ToList();
    }

    private static bool IsRiskSlice(FifoSlice slice, YearMonth reportMonth, DateOnly horizonEnd) =>
        slice.AlwaysRisk
        || (slice.Expiration is { } expiration
            && (expiration < reportMonth.FirstDay
                || (expiration >= reportMonth.FirstDay && expiration <= horizonEnd)));

    private static (string Vinculo, string Period, string Bag, string Earning) AccountKey(
        VacationEffectiveAssignmentRow row) =>
        (NormalizeDimension(row.VinculoLaboralId), NormalizeDimension(row.Period),
            NormalizeDimension(row.Bag), NormalizeDimension(row.EarningPeriodId));

    private static (string Vinculo, string Period, string Bag, string Earning) AccountKey(FifoSlice slice) =>
        (NormalizeDimension(slice.EmploymentLinkId), NormalizeDimension(slice.Period),
            NormalizeDimension(slice.BagType), NormalizeDimension(slice.EarningPeriodId));

    private static string NormalizeDimension(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;

    /// <summary>
    /// Convierte el ledger en tramos elegibles. Reglas:
    /// - Los truncos se excluyen siempre.
    /// - Legales: días corrientes; si su máximo goce ya pasó, Carry los hace gestionables y
    ///   Freeze los excluye.
    /// - Legales_Vencidas: la parte rescatada por convenio siempre es gestionable; la parte
    ///   legal restante depende de Carry/Freeze.
    /// - Legales_Acumuladas: siempre gestionable.
    /// </summary>
    private static SliceBuildResult BuildSlices(
        IReadOnlyList<VacationLedgerFinal> ledger,
        YearMonth reportMonth,
        ExpiredDaysPolicy policy)
    {
        var slices = new List<FifoSlice>();
        var newEarned = new List<FifoSlice>();
        decimal excludedPolicy = 0m, excludedTruncas = 0m;
        var reportStart = reportMonth.FirstDay;

        foreach (var row in ledger)
        {
            var pending = Math.Max(0m, row.PendingBalance);
            if (pending <= 0m)
            {
                if (TryCreateExhaustedRiskSlice(row, reportMonth, policy, out var exhaustedRiskSlice))
                    slices.Add(exhaustedRiskSlice);
                continue;
            }

            var truncas = Math.Clamp(row.TruncatedDays, 0m, pending);
            excludedTruncas += truncas;
            var operational = pending - truncas;
            if (operational <= 0m) continue;

            if (string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase))
            {
                var rescued = Math.Clamp(row.AccumulatedDays, 0m, operational);
                var legalExpired = operational - rescued;
                AddGestionable(slices, row, rescued, row.MaxUseDate, protectedAccumulation: true);
                if (policy == ExpiredDaysPolicy.Freeze) excludedPolicy += legalExpired;
                else AddGestionable(slices, row, legalExpired, row.MaxUseDate);
            }
            else if (string.Equals(row.BagType, VacationLedgerCategory.LegalesAcumuladas, StringComparison.OrdinalIgnoreCase))
            {
                AddGestionable(slices, row, operational, row.MaxUseDate, protectedAccumulation: true);
            }
            else if (string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase))
            {
                var accumulated = Math.Clamp(row.AccumulatedDays, 0m, operational);
                var currentLegal = operational - accumulated;
                AddGestionable(slices, row, accumulated, row.MaxUseDate, protectedAccumulation: true);

                if (currentLegal > 0m)
                {
                    if (row.MaxUseDate is { } maxUse && maxUse < reportStart)
                    {
                        if (policy == ExpiredDaysPolicy.Freeze) excludedPolicy += currentLegal;
                        else AddGestionable(slices, row, currentLegal, maxUse);
                    }
                    else
                    {
                        slices.Add(new FifoSlice(currentLegal, row.MaxUseDate, Period: row.Period,
                            BagType: row.BagType, LedgerId: row.Id, EmploymentLinkId: row.VinculoLaboralId,
                            EarningPeriodId: row.EarningPeriodId));
                    }
                }
            }

            // Los días ganados nuevos del mes no forman parte de la necesidad de apertura.
            if (string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase)
                && row.EarnedDays > 0m
                && row.PeriodStartDate is { } periodStart
                && periodStart.Year == reportMonth.Year
                && periodStart.Month == reportMonth.Month)
            {
                var newDays = Math.Max(0m, row.EarnedDays - truncas);
                if (newDays > 0m) newEarned.Add(new FifoSlice(newDays, row.MaxUseDate,
                    Period: row.Period,
                    BagType: row.BagType,
                    LedgerId: row.Id,
                    EmploymentLinkId: row.VinculoLaboralId,
                    EarningPeriodId: row.EarningPeriodId));
            }
        }

        return new SliceBuildResult(slices, newEarned, excludedPolicy, excludedTruncas);
    }

    private static bool TryCreateExhaustedRiskSlice(
        VacationLedgerFinal row,
        YearMonth reportMonth,
        ExpiredDaysPolicy policy,
        out FifoSlice slice)
    {
        slice = null!;
        if (string.IsNullOrWhiteSpace(row.Period)
            || string.IsNullOrWhiteSpace(row.VinculoLaboralId)
            || string.IsNullOrWhiteSpace(row.EarningPeriodId)
            || row.MaxUseDate is not { } expiration)
            return false;

        var reportStart = reportMonth.FirstDay;
        var horizonEnd = reportStart.AddMonths(3).AddDays(-1);
        var isLegal = string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.OrdinalIgnoreCase);
        var isExpiredLegal = string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.OrdinalIgnoreCase);
        if (isLegal)
        {
            if (row.AccumulatedDays > 0m
                || (expiration < reportStart && policy == ExpiredDaysPolicy.Freeze)
                || (expiration >= reportStart && expiration > horizonEnd))
                return false;
        }
        else if (isExpiredLegal)
        {
            if (policy == ExpiredDaysPolicy.Freeze || row.AccumulatedDays > 0m) return false;
        }
        else
        {
            return false;
        }

        slice = new FifoSlice(
            0m,
            expiration,
            AlwaysRisk: isExpiredLegal || expiration < reportStart,
            IgnoreExpirationCutoff: isExpiredLegal || expiration < reportStart,
            Period: row.Period,
            BagType: row.BagType,
            LedgerId: row.Id,
            EmploymentLinkId: row.VinculoLaboralId,
            EarningPeriodId: row.EarningPeriodId);
        return true;
    }

    private static void AddGestionable(
        List<FifoSlice> slices,
        VacationLedgerFinal row,
        decimal days,
        DateOnly? expiration,
        bool protectedAccumulation = false)
    {
        if (days <= 0m) return;
        slices.Add(new FifoSlice(
            days,
            expiration,
            AlwaysRisk: true,
            IgnoreExpirationCutoff: true,
            Period: row.Period,
            BagType: row.BagType,
            LedgerId: row.Id,
            EmploymentLinkId: row.VinculoLaboralId,
            EarningPeriodId: row.EarningPeriodId,
            IsProtectedAccumulation: protectedAccumulation));
    }

    private static bool IsRiskSlice(FifoSlice slice, YearMonth reportMonth)
    {
        var reportStart = reportMonth.FirstDay;
        // El indicador gerencial usa meses calendario completos (mes evaluado + dos),
        // independientemente de la ventana diaria de alertas usada por otras vistas.
        var horizonEnd = reportStart.AddMonths(3).AddDays(-1);
        return slice.AlwaysRisk
               || (slice.Expiration is { } expiration
                   && expiration >= reportStart
                   && expiration <= horizonEnd);
    }

    private ExpiredDaysPolicy ResolvePolicy(YearMonth month, CancellationToken cancellationToken) =>
        policyService?.GetForMonth(month) ?? ExpiredDaysPolicy.Carry;

    private sealed record PreparedInput(
        FunnelInput Input,
        decimal ExcludedPolicy,
        decimal ExcludedTruncas,
        decimal NewEarnedRisk,
        decimal NewEarnedTotal,
        IReadOnlyList<FifoSlice> NewEarnedRiskSlices,
        IReadOnlyList<IndicatorNeedBreakdown> AccountedGoceRiskBreakdown);

    private sealed record SliceBuildResult(
        List<FifoSlice> Slices,
        List<FifoSlice> NewEarnedSlices,
        decimal ExcludedPolicy,
        decimal ExcludedTruncas);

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

    private static string PhotoKey(string milestone, DateOnly? date) =>
        $"{milestone}|{date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-"}";

    private static string PhotoLabel(string milestone) => milestone switch
    {
        "apertura" => "Apertura",
        "seguimiento" => "Seguimiento",
        "cierre" => "Cierre",
        _ => milestone
    };

    private sealed record EmployeeFact(
        int EmployeeId,
        int? AreaId,
        int? CargoId,
        DateOnly? HireDate,
        int? BossId,
        bool IsActive);

    private sealed record IndicatorFactContext(
        IReadOnlyList<EmployeeFact> Employees,
        IReadOnlyList<VacationLedgerFinal> Ledger,
        IReadOnlyList<VacationPlan> Plans,
        IReadOnlyList<VacationRequest> Requests,
        IReadOnlyDictionary<int, VacationDefinition> Definitions,
        DateOnly? Cutoff,
        PlanningLedgerSnapshot PlanningLedger,
        IReadOnlyList<VacationEffectiveAssignmentRow> EffectiveGoceAssignments);
}





