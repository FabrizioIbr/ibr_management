using System.Globalization;
using System.Text;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

const decimal Tolerance = 0.005m;

var connection = GetOption(args, "--connection")
                 ?? Environment.GetEnvironmentVariable("IBR_CONNECTION")
                 ?? Environment.GetEnvironmentVariable("ConnectionStrings__Default");
if (string.IsNullOrWhiteSpace(connection))
{
    Console.Error.WriteLine("Falta --connection, IBR_CONNECTION o ConnectionStrings__Default.");
    return 2;
}

var output = GetOption(args, "--output")
             ?? Path.Combine("artifacts", "regularizacion-auditoria");
var employeeFilter = GetOption(args, "--employee");
var idsFilter = string.IsNullOrWhiteSpace(employeeFilter)
    ? new HashSet<int>()
    : employeeFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : -1)
        .Where(id => id > 0)
        .ToHashSet();

DbContextOptions<IbrDbContext> options;
var accessToken = Environment.GetEnvironmentVariable("IBR_SQL_ACCESS_TOKEN");
if (!string.IsNullOrWhiteSpace(accessToken))
{
    var builder = new SqlConnectionStringBuilder(connection);
    builder.Remove("Authentication");
    builder.Remove("User ID");
    builder.Remove("Password");
    builder.Remove("Integrated Security");
    var sqlConnection = new SqlConnection(builder.ConnectionString) { AccessToken = accessToken };
    options = new DbContextOptionsBuilder<IbrDbContext>()
        .UseSqlServer(sqlConnection, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(30), null))
        .Options;
}
else
{
    options = new DbContextOptionsBuilder<IbrDbContext>()
        .UseSqlServer(connection, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(30), null))
        .Options;
}
var factory = new SimpleFactory(options);
var clock = TimeProvider.System;
var today = clock.PeruToday();
Directory.CreateDirectory(output);

await using var db = await factory.CreateDbContextAsync();
var employees = await db.Employees.AsNoTracking()
    .Where(employee => employee.CompanyId == 2
                       && employee.Status == "activo"
                       && (employee.HireDate == null || employee.HireDate <= today))
    .OrderBy(employee => employee.FullName)
    .Select(employee => new EmployeeRow(
        employee.EmployeeId, employee.FullName, employee.HireDate, employee.FechaCese))
    .ToListAsync();
if (idsFilter.Count > 0)
    employees = employees.Where(employee => idsFilter.Contains(employee.EmployeeId)).ToList();

var ids = employees.Select(employee => employee.EmployeeId).ToArray();
var employeePeriods = await db.EmployeePeriods.AsNoTracking()
    .Where(period => ids.Contains(period.EmployeeId))
    .ToListAsync();
var definitions = await db.VacationDefinitions.AsNoTracking()
    .ToDictionaryAsync(definition => definition.DefinitionId);
var apiRows = await db.PeriodosApiBuk.AsNoTracking()
    .Where(row => ids.Contains(row.EmployeeId))
    .OrderBy(row => row.EmployeeId).ThenBy(row => row.PeriodStartDate).ThenBy(row => row.Id)
    .ToListAsync();
var ledgerRows = await db.LedgerFinales.AsNoTracking()
    .Where(row => ids.Contains(row.EmployeeId) && row.IsCurrent)
    .OrderBy(row => row.EmployeeId).ThenBy(row => row.Period).ThenBy(row => row.BagType)
    .ToListAsync();
var movements = await db.VacationMovements.AsNoTracking()
    .Where(row => ids.Contains(row.EmployeeId))
    .OrderBy(row => row.EmployeeId).ThenBy(row => row.Id)
    .ToListAsync();
var effective = await VacationEffectiveAssignments.LoadAsync(db, ids);
var periodsByEmployee = employeePeriods.ToLookup(row => row.EmployeeId);
var apiByEmployee = apiRows.ToLookup(row => row.EmployeeId);
var ledgerByEmployee = ledgerRows.ToLookup(row => row.EmployeeId);
var movementsByEmployee = movements.ToLookup(row => row.EmployeeId);
var effectiveByEmployee = effective.ToLookup(row => row.EmployeeId);

var regularization = new VacationLedgerRegularizationService(factory, clock);
var simulator = new VacationLedgerRegularizationSimulationService(factory);
var apply = new VacationLedgerRegularizationApplyService(factory, simulator, new AllowAllWriteGuard(), clock);
var details = new List<AuditRow>();
var bukDump = new List<BukRowDump>();

foreach (var employee in employees)
{
    var periods = periodsByEmployee[employee.EmployeeId].ToList();
    IReadOnlyList<VacationLaborLink> links;
    try
    {
        links = VacationLaborLinkResolver.Resolve(
            employee.EmployeeId, employee.HireDate, employee.TerminationDate, periods);
    }
    catch
    {
        links = [];
    }

    var employeeApis = apiByEmployee[employee.EmployeeId].ToList();
    var employeeLedger = ledgerByEmployee[employee.EmployeeId].ToList();
    var employeeMovements = movementsByEmployee[employee.EmployeeId].ToList();
    var employeeEffective = effectiveByEmployee[employee.EmployeeId].ToList();
    var candidates = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);

    Candidate Get(VacationLaborLink? link, VacationLaborPeriod period)
    {
        var key = $"{link?.VinculoLaboralId ?? "-"}|{period.Label}";
        if (!candidates.TryGetValue(key, out var candidate))
        {
            candidate = new Candidate(link, period);
            candidates[key] = candidate;
        }
        return candidate;
    }

    foreach (var row in employeeLedger)
    {
        if (!IsLedgerBag(row.BagType)) continue;
        var link = ResolveLedgerLink(links, row);
        var period = ResolveLedgerPeriod(link, row);
        var candidate = Get(link, period);
        candidate.LedgerRows.Add(row);
    }

    foreach (var row in employeeApis)
    {
        if (!VacationBukPeriodResolver.IsAnnualLegal(
                row.VacationDefinitionId, row.IsProportional, row.Compensated,
                row.EarnedDays, definitions))
            continue;

        var matches = VacationBukPeriodResolver.FindMatches(
            row.PeriodStartDate, row.PeriodEndDate, links);
        if (matches.Count == 1)
        {
            Get(matches[0].Link, matches[0].Period).BukRows.Add(row);
        }
        else
        {
            var period = VacationPeriodResolver.Resolve(row.PeriodStartDate, employee.HireDate ?? row.PeriodStartDate)
                         ?? new VacationLaborPeriod(
                             row.PeriodStartDate,
                             row.PeriodEndDate ?? row.PeriodStartDate,
                             0,
                             $"{row.PeriodStartDate.Year}-{row.PeriodStartDate.Year + 1}",
                             false);
            Get(null, period).BukUnresolvedRows.Add(row);
        }
    }

    VacationLedgerRegularizationService.EmployeePlan? plan = null;
    try
    {
        plan = (await regularization.RunAsync([employee.EmployeeId], apply: false)).Employees.SingleOrDefault();
    }
    catch
    {
    }

    var safeTargets = new List<(Candidate Candidate, VacationRegularizationRightTarget Target,
        decimal GrossRecognized, decimal BukDays, decimal LedgerBefore, bool PrefilterEligible)>();
    foreach (var candidate in candidates.Values.OrderBy(item => item.Period.Start))
    {
        var ledgerForPeriod = candidate.LedgerRows;
        var openingLegal = ledgerForPeriod
            .Where(row => row.BagType == VacationLedgerCategory.Legales && row.OpeningRunId == 847)
            .Sum(row => row.EarnedDays);
        var openingExpired = ledgerForPeriod
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas && row.OpeningRunId == 847)
            .Sum(row => row.EarnedDays);
        var openingIds = ledgerForPeriod.Where(row => row.OpeningRunId is not null)
            .Select(row => row.OpeningRunId!.Value).Distinct().OrderBy(id => id).ToList();
        var grossRecognized = candidate.Link is null
            ? (decimal?)null
            : VacationRightRecognition.SumRecognizedEarned(
                candidate.Period, candidate.Link.VinculoLaboralId, employeeLedger, employeeMovements);
        var hasPeriodEvidence = candidate.Link is not null
            && VacationRightRecognition.HasPeriodEvidence(
                candidate.Period, candidate.Link.VinculoLaboralId, employeeLedger, employeeMovements);
        var currentExpired = ledgerForPeriod
            .Where(row => row.BagType == VacationLedgerCategory.LegalesVencidas)
            .Sum(row => row.EarnedDays);
        var priorAdjustments = employeeMovements
            .Where(row => row.State == VacationMovementState.Vigente
                          && Same(row.VinculoLaboralId, candidate.Link?.VinculoLaboralId)
                          && (Same(row.Period, candidate.Period.Label)
                              || Same(row.EarningPeriodId, candidate.Period.Label))
                          && string.Equals(row.SourceRecordKey, "Regularizacion:Derecho",
                              StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Days);
        var exactBuk = candidate.BukRows.Count == 1
            ? candidate.BukRows[0].EarnedDays
            : candidate.BukRows.Count > 1
                ? candidate.BukRows.Sum(row => row.EarnedDays)
                : 0m;
        var goce = candidate.Link is null
            ? employeeEffective.Where(row => Same(row.Period, candidate.Period.Label)).Sum(row => row.Days)
            : employeeEffective.Where(row => Same(row.VinculoLaboralId, candidate.Link.VinculoLaboralId)
                                             && Same(row.Period, candidate.Period.Label)).Sum(row => row.Days);
        var compensation = ledgerForPeriod.Sum(row => row.CompensatedDays);
        var before = ledgerForPeriod.Sum(row => row.PendingBalance);
        var confidence = ledgerForPeriod.Select(row => row.Confidence)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "Baja";
        var earnedAt = candidate.BukRows
            .Where(row => row.EarnedAt.HasValue)
            .Select(row => row.EarnedAt!.Value)
            .DefaultIfEmpty(DateOnly.MinValue)
            .Max();
        var hasEarnedAt = earnedAt != DateOnly.MinValue;
        var periodOpen = candidate.Period.End >= today
                         || (hasEarnedAt && earnedAt >= today);

        var category = Classify(
            candidate, links, today, periodOpen, hasPeriodEvidence, grossRecognized,
            exactBuk, openingLegal, openingExpired, currentExpired, priorAdjustments, compensation);

        var pendingDifference = grossRecognized is { } gross && candidate.BukRows.Count > 0
            ? exactBuk - gross
            : 0m;

        var target = default(VacationRegularizationRightTarget);
        var prefilterEligible = false;
        var exclusion = category.Exclusion;
        if (category.Code is CategoryCode.RightExcessLegal or CategoryCode.RightDeficitLegal
            && !periodOpen
            && hasPeriodEvidence
            && candidate.BukRows.Count == 1
            && candidate.Link is not null
            && candidate.Period.Start != default
            && candidate.Period.End != default)
        {
            var excess = category.Code == CategoryCode.RightExcessLegal
                ? grossRecognized!.Value - exactBuk
                : 0m;
            var absorbable = category.Code != CategoryCode.RightExcessLegal
                             || before >= excess - Tolerance;
            if (absorbable)
            {
                var row = candidate.BukRows[0];
                target = new VacationRegularizationRightTarget(
                    candidate.Period.Label,
                    row.EarnedDays,
                    candidate.Link.VinculoLaboralId,
                    candidate.Period.Label,
                    HasDefinitiveEvidence: true,
                    IdentityUnambiguous: true,
                    BukEvidenceKey: EvidenceKey(row),
                    PeriodStart: candidate.Period.Start,
                    PeriodEnd: candidate.Period.End);
                safeTargets.Add((candidate, target, grossRecognized!.Value, exactBuk, before, true));
                prefilterEligible = true;
            }
            else
            {
                exclusion = $"Exceso de {excess:0.####} días no absorbible por el saldo disponible ({before:0.####}); "
                            + "no se traslada a otro período ni se fuerza saldo negativo.";
            }
        }
        else if (category.Code is CategoryCode.RightExcessLegal or CategoryCode.RightDeficitLegal)
        {
            exclusion = candidate.BukRows.Count != 1
                ? "La evidencia Buk no es una única fila anual; requiere conciliación previa."
                : periodOpen
                    ? "El período todavía no está cerrado o el devengo Buk es posterior al corte; no se reconoce anticipadamente."
                    : !hasPeriodEvidence
                        ? "No hay evidencia histórica de Ledger/movimientos para el período; no se asume derecho cero."
                        : exclusion;
        }

        var evidenceConfidence = EvidenceConfidence(
            periodOpen, hasPeriodEvidence, candidate.Link, candidate.BukRows.Count,
            candidate.BukUnresolvedRows.Count, category.Code);

        details.Add(new AuditRow(
            employee.EmployeeId,
            employee.FullName,
            candidate.Link?.VinculoLaboralId,
            candidate.Period.Label,
            candidate.Period.Start,
            candidate.Period.End,
            category.Code,
            category.Label,
            category.Action,
            openingLegal,
            openingExpired,
            grossRecognized,
            currentExpired,
            exactBuk,
            candidate.BukRows.Count,
            candidate.BukUnresolvedRows.Count,
            priorAdjustments,
            pendingDifference,
            goce,
            compensation,
            before,
            null,
            null,
            null,
            confidence,
            evidenceConfidence,
            null,
            hasEarnedAt ? earnedAt : null,
            periodOpen,
            category.Impact,
            prefilterEligible,
            exclusion,
            string.Join(",", candidate.BukRows.Select(row => row.Id).OrderBy(id => id)),
            string.Join(",", openingIds),
            null,
            null,
            BukMode(category.Code)));

        foreach (var row in candidate.BukRows)
        {
            bukDump.Add(new BukRowDump(
                employee.EmployeeId, row.Id, row.VacationDefinitionId, row.IsProportional,
                row.Compensated, row.PeriodStartDate, row.PeriodEndDate, row.EarnedDays, row.EarnedAt,
                row.ExpirationDate, "Resuelto", candidate.Link?.VinculoLaboralId, candidate.Period.Label,
                category.Label, category.Code == CategoryCode.BukDuplicate ? "Duplicado" :
                category.Code == CategoryCode.BukSplitLegitimate ? "SplitLegitimo" : "Normal"));
        }
        foreach (var row in candidate.BukUnresolvedRows)
        {
            bukDump.Add(new BukRowDump(
                employee.EmployeeId, row.Id, row.VacationDefinitionId, row.IsProportional,
                row.Compensated, row.PeriodStartDate, row.PeriodEndDate, row.EarnedDays, row.EarnedAt,
                row.ExpirationDate, "SinResolver", null, null, category.Label, "SinPeriodo"));
        }
    }

    if (safeTargets.Count == 0) continue;

    VacationLedgerRegularizationSimulationResult? simulation = null;
    try
    {
        var run = await apply.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(
            employee.EmployeeId, safeTargets.Select(item => item.Target).ToList(), [], DryRun: true));
        simulation = run.Simulation;
    }
    catch (Exception exception)
    {
        details = MarkSafe(details, employee.EmployeeId, false, $"Error de simulación: {exception.Message}");
        continue;
    }

    if (simulation.Status == "PendienteRevision" && safeTargets.Count > 1)
    {
        var fallback = new List<VacationLedgerRegularizationSimulationResult>();
        foreach (var item in safeTargets)
        {
            try
            {
                var run = await apply.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(
                    employee.EmployeeId, [item.Target], [], DryRun: true));
                fallback.Add(run.Simulation);
            }
            catch (Exception exception)
            {
                details = MarkSafe(details, employee.EmployeeId, false, $"Error de simulación: {exception.Message}");
            }
        }
        var safeKeys = fallback.Where(result => result.Status is "Regularizable" or "Correcto")
            .SelectMany(result => result.RecognizedRightsAfter.Keys)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        simulation = fallback.FirstOrDefault(result => result.Status is "Regularizable" or "Correcto")
                     ?? simulation;
        foreach (var item in safeTargets)
        {
            if (!safeKeys.Contains(item.Candidate.Period.Label))
                details = MarkSafePeriod(details, employee.EmployeeId, item.Candidate.Period.Label,
                    false, "La simulación individual no fue regularizable.");
        }
    }

    var beforeByPeriod = simulation.Before
        .GroupBy(row => row.Period, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Sum(row => row.Saldo),
            StringComparer.OrdinalIgnoreCase);
    var afterByPeriod = simulation.After
        .GroupBy(row => row.Period, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Sum(row => row.Saldo),
            StringComparer.OrdinalIgnoreCase);
    var reasons = string.Join(" | ", simulation.ReviewReasons);
    foreach (var item in safeTargets)
    {
        var beforeProjected = beforeByPeriod.TryGetValue(item.Candidate.Period.Label, out var beforeValue)
            ? beforeValue
            : (decimal?)null;
        var after = afterByPeriod.TryGetValue(item.Candidate.Period.Label, out var afterValue)
            ? afterValue
            : (decimal?)null;
        var simDelta = item.Target.EarnedDays
                       - simulation.RecognizedRightsBefore.GetValueOrDefault(item.Candidate.Period.Label);
        var intendedDelta = item.Target.EarnedDays - item.GrossRecognized;
        var baseMismatch = beforeProjected is { } projected
                           && Math.Abs(projected - item.LedgerBefore) > 0.01m;
        var deltaMismatch = Math.Abs(simDelta - intendedDelta) > Tolerance;
        var finalNegative = after is { } final && final < -Tolerance;
        var simEligible = simulation.Status is "Regularizable" or "Correcto"
                          && !baseMismatch && !deltaMismatch && !finalNegative;
        var reason = simEligible
            ? null
            : BuildSimulationReason(simulation.Status, reasons, item.Candidate.Period.Label,
                item.Target.EarnedDays, item.GrossRecognized, beforeProjected, item.LedgerBefore,
                after, simDelta, intendedDelta, finalNegative);
        details = ReplaceSafe(
            details, employee.EmployeeId, item.Candidate, beforeProjected, after, simDelta,
            simulation.Status, reason, simEligible, simEligible ? "Alta" : "Baja");
    }
}

var categorySummary = details
    .GroupBy(row => new { row.CategoryCode, row.CategoryLabel })
    .Select(group => new SummaryRow(
        group.Key.CategoryCode,
        group.Key.CategoryLabel,
        group.Count(),
        group.Select(row => row.EmployeeId).Distinct().Count(),
        group.Select(row => row.Period).Distinct().Count(),
        group.Sum(row => row.OpeningLegal),
        group.Sum(row => row.CurrentLegal ?? 0m),
        group.Sum(row => row.BukExact),
        group.Sum(row => row.PendingDifference),
        group.Count(row => row.Eligible),
        group.Where(row => row.Eligible).Sum(row => row.PendingDifference),
        group.Sum(row => row.GoceEffective),
        group.Sum(row => row.CompensationEffective)))
    .OrderByDescending(row => row.Rows)
    .ToList();

WriteDetail(Path.Combine(output, "auditoria_regularizacion_detalle.csv"), details);
WriteSummary(Path.Combine(output, "auditoria_regularizacion_resumen.csv"), categorySummary);
WriteBukDump(Path.Combine(output, "auditoria_regularizacion_buk_filas.csv"), bukDump);
WriteExecutive(Path.Combine(output, "RESUMEN_EJECUTIVO.md"), employees.Count, details, categorySummary, today);

Console.WriteLine($"CSV: {Path.Combine(output, "auditoria_regularizacion_detalle.csv")}");
Console.WriteLine($"Resumen: {Path.Combine(output, "auditoria_regularizacion_resumen.csv")}");
Console.WriteLine($"Buk filas: {Path.Combine(output, "auditoria_regularizacion_buk_filas.csv")}");
Console.WriteLine($"Ejecutivo: {Path.Combine(output, "RESUMEN_EJECUTIVO.md")}");
Console.WriteLine($"Filas={details.Count}; CandidatosSeguros={details.Count(row => row.Eligible)}; DiferenciaSegura={details.Where(row => row.Eligible).Sum(row => row.PendingDifference):0.####}");

return 0;

static void WriteDetail(string path, IReadOnlyList<AuditRow> rows)
{
    static string Q(object? value) => $"\"{(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Replace("\"", "\"\"")}\"";
    using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
    writer.WriteLine(string.Join(",", new[]
    {
        "EmployeeID", "Colaborador", "VinculoLaboralId", "Periodo", "PeriodStart", "PeriodEnd",
        "CategoriaCodigo", "Categoria", "AccionPropuesta", "AperturaLegal", "AperturaVencida",
        "ActualLegal", "ActualVencida", "BukExacto", "BukFilas", "BukFilasSinResolver",
        "AjustesAnteriores", "DiferenciaPendiente", "GoceEfectivo", "CompensacionEfectiva",
        "SaldoAntes", "SaldoProyectadoAntes", "SaldoDespues", "AjusteSimulado", "Confianza",
        "ConfianzaEvidencia", "ConfianzaPropuesta", "EarnedAt", "PeriodoAbierto", "BukModo",
        "ImpactoPlanificacion", "ElegibleRegularizacionMasiva", "MotivoExclusion", "BukEvidenceIds",
        "OpeningRunIds", "SimulacionEstado", "SimulacionMotivos"
    }.Select(Q)));
    foreach (var row in rows.OrderBy(row => row.EmployeeId).ThenBy(row => row.PeriodStart))
    {
        writer.WriteLine(string.Join(",", new object?[]
        {
            row.EmployeeId, row.EmployeeName, row.VinculoLaboralId, row.Period, row.PeriodStart,
            row.PeriodEnd, row.CategoryCode, row.CategoryLabel, row.ProposedAction, row.OpeningLegal,
            row.OpeningExpired, row.CurrentLegal, row.CurrentExpired, row.BukExact, row.BukRows,
            row.BukUnresolved, row.PriorAdjustments, row.PendingDifference, row.GoceEffective,
            row.CompensationEffective, row.BalanceBefore, row.BalanceProjectedBefore, row.BalanceAfter,
            row.SimulatedDelta, row.Confidence, row.EvidenceConfidence, row.ProposedConfidence,
            row.EarnedAt, row.PeriodOpen, row.BukMode, row.PlanningImpact, row.Eligible, row.Exclusion,
            row.BukEvidenceIds, row.OpeningRunIds, row.SimulationStatus, row.SimulationReasons
        }.Select(Q)));
    }
}

static void WriteSummary(string path, IReadOnlyList<SummaryRow> rows)
{
    static string Q(object? value) => $"\"{(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Replace("\"", "\"\"")}\"";
    using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
    writer.WriteLine(string.Join(",", new[]
    {
        "CategoriaCodigo", "Categoria", "Filas", "Colaboradores", "Periodos",
        "AperturaLegal", "ActualLegal", "BukExacto", "DiferenciaPendiente",
        "Elegibles", "DiferenciaElegible", "GoceEfectivo", "CompensacionEfectiva"
    }.Select(Q)));
    foreach (var row in rows)
    {
        writer.WriteLine(string.Join(",", new object?[]
        {
            row.CategoryCode, row.CategoryLabel, row.Rows, row.Employees, row.Periods,
            row.OpeningLegal, row.CurrentLegal, row.BukExact, row.PendingDifference,
            row.EligibleRows, row.EligibleDifference, row.GoceEffective, row.CompensationEffective
        }.Select(Q)));
    }
}

static void WriteBukDump(string path, IReadOnlyList<BukRowDump> rows)
{
    static string Q(object? value) => $"\"{(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Replace("\"", "\"\"")}\"";
    using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
    writer.WriteLine(string.Join(",", new[]
    {
        "EmployeeID", "BukId", "DefinitionId", "IsProportional", "Compensated",
        "PeriodStart", "PeriodEnd", "EarnedDays", "EarnedAt", "ExpirationDate",
        "Resolucion", "VinculoLaboralId", "Periodo", "Categoria", "Modo"
    }.Select(Q)));
    foreach (var row in rows.OrderBy(row => row.EmployeeId).ThenBy(row => row.BukId))
    {
        writer.WriteLine(string.Join(",", new object?[]
        {
            row.EmployeeId, row.BukId, row.DefinitionId, row.IsProportional, row.Compensated,
            row.PeriodStart, row.PeriodEnd, row.EarnedDays, row.EarnedAt, row.ExpirationDate,
            row.Resolution, row.VinculoLaboralId, row.Period, row.Category, row.Mode
        }.Select(Q)));
    }
}

static void WriteExecutive(string path, int employees, IReadOnlyList<AuditRow> rows,
    IReadOnlyList<SummaryRow> summary, DateOnly cutoff)
{
    using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
    writer.WriteLine("# Auditoría masiva de regularización histórica (clasificación corregida)");
    writer.WriteLine();
    writer.WriteLine($"Corte operativo: {cutoff:yyyy-MM-dd}. Universo: {employees} colaboradores activos.");
    writer.WriteLine();
    writer.WriteLine($"- Filas analizadas: {rows.Count}");
    writer.WriteLine($"- Candidatos seguros: {rows.Count(row => row.Eligible)}");
    writer.WriteLine($"- Diferencia segura: {rows.Where(row => row.Eligible).Sum(row => row.PendingDifference):0.####} días");
    writer.WriteLine($"- Filas con período abierto/no devengado: {rows.Count(row => row.CategoryCode == CategoryCode.OpenPeriodNotAccrued)}");
    writer.WriteLine($"- Filas con evidencia histórica insuficiente (período cerrado): {rows.Count(row => row.CategoryCode == CategoryCode.HistoricalEvidenceMissing)}");
    writer.WriteLine($"- Filas con Buk sin período resuelto: {rows.Count(row => row.CategoryCode == CategoryCode.BukUnresolved)}");
    writer.WriteLine($"- Filas Buk legales sin período resuelto (filas Buk subyacentes): {rows.Sum(row => row.BukUnresolved)}");
    writer.WriteLine($"- Filas con identidad contractual ambigua: {rows.Count(row => row.CategoryCode == CategoryCode.IdentityAmbiguous)}");
    writer.WriteLine($"- Filas con compensación en suspense: {rows.Count(row => row.CategoryCode == CategoryCode.CompensationSuspense)}");
    writer.WriteLine($"- Filas con Buk dividido legítimo: {rows.Count(row => row.CategoryCode == CategoryCode.BukSplitLegitimate)}");
    writer.WriteLine($"- Filas con Buk duplicado: {rows.Count(row => row.CategoryCode == CategoryCode.BukDuplicate)}");
    writer.WriteLine($"- Filas con saldo proyectado negativo: {rows.Count(row => row.BalanceAfter is < -0.005m)}");
    writer.WriteLine($"- Filas con ajuste simulado distinto de la diferencia Ledger/Buk: {rows.Count(row => row.SimulatedDelta is { } delta && Math.Abs(delta - row.PendingDifference) > 0.005m)}");
    writer.WriteLine();
    writer.WriteLine("## Resumen por categoría");
    writer.WriteLine();
    writer.WriteLine("| Categoría | Filas | Colaboradores | Períodos | Diferencia | Elegibles | Diferencia elegible |");
    writer.WriteLine("|---|---:|---:|---:|---:|---:|---:|");
    foreach (var row in summary)
        writer.WriteLine($"| {row.CategoryLabel} | {row.Rows} | {row.Employees} | {row.Periods} | {row.PendingDifference:0.####} | {row.EligibleRows} | {row.EligibleDifference:0.####} |");
    writer.WriteLine();
    writer.WriteLine("## Candidatos seguros");
    writer.WriteLine();
    foreach (var row in rows.Where(item => item.Eligible).OrderBy(item => item.EmployeeId))
        writer.WriteLine($"- {row.EmployeeId} {row.EmployeeName} {row.Period}: Buk {row.BukExact:0.####} vs reconocido {row.CurrentLegal:0.####} (diferencia {row.PendingDifference:0.####}); saldo {row.BalanceBefore:0.####} -> {row.BalanceAfter:0.####}.");
    writer.WriteLine();
    writer.WriteLine("## Excepciones que requieren intervención humana");
    writer.WriteLine();
    foreach (var group in rows.Where(item => !item.Eligible)
                 .GroupBy(item => item.CategoryCode)
                 .OrderByDescending(group => group.Count()))
    {
        writer.WriteLine($"### {group.First().CategoryLabel} ({group.Count()} filas)");
        writer.WriteLine();
        writer.WriteLine($"- Acción propuesta: {group.First().ProposedAction}");
        foreach (var sample in group.OrderBy(item => item.EmployeeId).Take(25))
            writer.WriteLine($"- {sample.EmployeeId} {sample.EmployeeName} {sample.Period}: {sample.Exclusion ?? sample.PlanningImpact}");
        if (group.Count() > 25) writer.WriteLine($"- … y {group.Count() - 25} filas más en el CSV de detalle.");
        writer.WriteLine();
    }
    writer.WriteLine("## Reglas de lectura");
    writer.WriteLine();
    writer.WriteLine("- La identidad contractual se resolvió con `VacationBukPeriodResolver` y `VacationAnnualWindowMatcher`.");
    writer.WriteLine("- El derecho bruto reconocido se obtuvo con `VacationRightRecognition` (incluye apertura vencida sin duplicar).");
    writer.WriteLine("- La ausencia de evidencia no se interpreta como derecho Buk cero; se clasifica aparte.");
    writer.WriteLine("- La diferencia mostrada en `Período abierto/no devengado` es devengo futuro proyectado; no es una diferencia a regularizar.");
    writer.WriteLine("- `Buk sin período resuelto` cuenta filas Buk; `Identidad contractual ambigua` cuenta vínculos/períodos. Son conceptos distintos y no deben sumarse.");
    writer.WriteLine("- El goce efectivo se obtuvo de `VacationEffectiveAssignments`.");
    writer.WriteLine("- La simulación se ejecutó con `VacationLedgerRegularizationApplyService` en `DryRun`.");
    writer.WriteLine("- Se comparan saldo de Ledger y reproyección por separado; una base distinta es una excepción, no una diferencia de derecho.");
    writer.WriteLine("- No se realizaron escrituras: el proceso es de solo lectura.");
}

static Category Classify(
    Candidate candidate,
    IReadOnlyList<VacationLaborLink> links,
    DateOnly cutoff,
    bool periodOpen,
    bool hasPeriodEvidence,
    decimal? grossRecognized,
    decimal exactBuk,
    decimal openingLegal,
    decimal openingExpired,
    decimal currentExpired,
    decimal priorAdjustments,
    decimal compensation)
{
    if (candidate.BukUnresolvedRows.Count > 0)
        return new(CategoryCode.BukUnresolved, "Buk sin período resuelto",
            "Hay filas Buk legales que no se asociaron a un único vínculo/período contractual.",
            "Bloquea regularización automática",
            $"Conciliar {candidate.BukUnresolvedRows.Count} fila(s) Buk con vínculo y período antes de comparar.");
    if (candidate.BukRows.Count > 1)
    {
        var mode = ClassifyBukMultiRow(candidate.BukRows);
        return mode == BukMultiMode.Duplicate
            ? new(CategoryCode.BukDuplicate, "Buk duplicado",
                "Dos o más filas Buk cubren la misma ventana anual con el mismo importe.",
                "Requiere deduplicación de evidencia",
                "Identificar la fila Buk duplicada con evidencia documental; no sumar ambas como derecho.")
            : new(CategoryCode.BukSplitLegitimate, "Buk dividido legítimo",
                "Varias filas Buk cubren tramos distintos de la misma ventana anual.",
                "Requiere conciliación de tramos",
                "Verificar que los tramos sumen el derecho anual y conciliar contra el Ledger.");
    }
    if (candidate.Period.Start == DateOnly.MinValue || string.IsNullOrWhiteSpace(candidate.Period.Label))
        return new(CategoryCode.IdentityAmbiguous, "Identidad contractual ambigua",
            "El período contractual no se pudo resolver (fechas o etiqueta vacías).",
            "Bloquea regularización automática",
            "Reconciliar el período de devengo y el vínculo laboral con el expediente.");
    if (candidate.BukRows.Count == 0)
        return periodOpen || candidate.Period.End >= cutoff
            ? new(CategoryCode.OpenPeriodNotAccrued, "Período abierto/no devengado",
                "El período contractual todavía no está cerrado; no hay derecho Buk anual definitivo.",
                "Sin impacto: no se reconoce anticipadamente",
                "Esperar el cierre del período o el devengo Buk; no crear un derecho de cero días.")
            : new(CategoryCode.HistoricalEvidenceMissing, "Evidencia histórica insuficiente",
                "Período cerrado sin fila Buk anual asociada; no se puede comparar ni asumir derecho cero.",
                "Sin impacto automático",
                "Recuperar evidencia Buk del período antes de concluir que no existe derecho.");
    if (candidate.Link is null || links.Count == 0)
        return new(CategoryCode.IdentityAmbiguous, "Identidad contractual ambigua",
            "No se pudo resolver un único vínculo/período contractual.",
            "Bloquea regularización automática",
            "Reconciliar vínculo laboral y período de devengo con el expediente.");
    if (periodOpen || candidate.Period.End >= cutoff)
        return new(CategoryCode.OpenPeriodNotAccrued, "Período abierto/no devengado",
            "El período contractual o la fecha de devengo Buk es posterior al corte.",
            "Sin impacto: no se reconoce anticipadamente",
            "Verificar `EarnedAt` y esperar el cierre; no reconocer el derecho antes de su devengo.");
    if (!hasPeriodEvidence || grossRecognized is null)
        return new(CategoryCode.HistoricalEvidenceMissing, "Evidencia histórica insuficiente",
            "No hay fila de Ledger ni movimiento que sustente el período; no equivale a derecho cero.",
            "Sin impacto automático",
            "Recuperar la evidencia histórica antes de comparar contra Buk.");
    if (compensation > 0m && Math.Abs(grossRecognized.Value) <= Tolerance)
        return new(CategoryCode.CompensationSuspense, "Compensación en suspense",
            "Hay días compensados sin derecho reconocido atribuible al período.",
            "Requiere conciliación de compensación",
            "Asignar la compensación a un período con evidencia; no inventar derecho para absorberla.");

    var difference = grossRecognized.Value - exactBuk;
    if (Math.Abs(difference) <= Tolerance)
        return priorAdjustments != 0m
            ? new(CategoryCode.AlreadyRegularized, "Derecho ya regularizado",
                "El derecho reconocido coincide con Buk y existe un ajuste previo.",
                "Sin cambio",
                "No repetir el ajuste; conservar la evidencia.")
            : new(CategoryCode.Coincident, "Derecho coincidente",
                "El derecho bruto reconocido coincide con Buk.",
                "Sin cambio",
                "No requiere acción.");

    var expired = currentExpired > 0m || openingExpired > 0m;
    if (difference > 0m)
        return expired
            ? new(CategoryCode.RightExcessExpired, "Derecho reconocido superior al Buk (bolsa vencida)",
                "El derecho bruto reconocido supera a Buk y está representado en bolsa vencida.",
                "Requiere regularización dentro de la bolsa vencida",
                "Ajustar/conciliar en la bolsa vencida; no crear ni mover días a Legales.")
            : new(CategoryCode.RightExcessLegal, "Derecho reconocido superior al Buk (bolsa legal)",
                "El derecho bruto reconocido supera a Buk en la bolsa legal.",
                "Reduce derecho y disponibilidad",
                "Reducir el derecho solo si el saldo lo absorbe; si no, registrar el exceso como excepción sin trasladar deuda.");
    return expired
        ? new(CategoryCode.RightDeficitExpired, "Derecho reconocido inferior al Buk (bolsa vencida)",
            "Buk reconoce más días que el derecho bruto reconocido en bolsa vencida.",
            "Requiere regularización dentro de la bolsa vencida",
            "Completar el derecho en la bolsa vencida sin duplicarlo en Legales.")
        : new(CategoryCode.RightDeficitLegal, "Derecho reconocido inferior al Buk (bolsa legal)",
            "Buk reconoce más días que el derecho bruto reconocido en bolsa legal.",
            "Aumenta derecho y disponibilidad",
            "Agregar el faltante en la bolsa legal con evidencia Buk definitiva y período cerrado.");
}

static string? BuildSimulationReason(
    string status, string reasons, string period, decimal targetDays, decimal grossRecognized,
    decimal? beforeProjected, decimal ledgerBefore, decimal? after, decimal simDelta,
    decimal intendedDelta, bool finalNegative)
{
    if (Math.Abs(simDelta - intendedDelta) > Tolerance)
    {
        var recognizedBase = targetDays - simDelta;
        return $"La simulación reconoce un ajuste {simDelta:0.####} distinto de la diferencia Ledger/Buk "
               + $"{intendedDelta:0.####} para {period}; la reproyección no reproduce la diferencia "
               + $"(derecho reconocido por la simulación: {recognizedBase:0.####} días "
               + $"frente al derecho bruto del Ledger {grossRecognized:0.####}). "
               + "Requiere conciliación de movimientos antes de regularizar.";
    }
    if (finalNegative)
    {
        if (beforeProjected is { } projected && Math.Abs(projected - ledgerBefore) > 0.01m)
            return $"La reproyección parte de un saldo {projected:0.####} distinto del Ledger {ledgerBefore:0.####} "
                   + $"y termina en {after:0.####} para {period}; la base contable no coincide. Requiere conciliación de movimientos.";
        return $"La reproyección genera saldo negativo nuevo {after:0.####} para {period}; requiere evidencia o revisión adicional.";
    }
    return string.IsNullOrWhiteSpace(reasons)
        ? $"Simulación {status} no regularizable para {period}."
        : reasons;
}

static string EvidenceConfidence(
    bool periodOpen,
    bool hasPeriodEvidence,
    VacationLaborLink? link,
    int bukRows,
    int bukUnresolved,
    CategoryCode category)
{
    if (bucket(category)) return "Baja";
    if (link is null || bukUnresolved > 0 || periodOpen || !hasPeriodEvidence) return "Baja";
    if (category is CategoryCode.BukDuplicate) return "Baja";
    if (category is CategoryCode.BukSplitLegitimate) return "Media";
    return bukRows == 1 ? "Alta" : "Media";

    static bool bucket(CategoryCode code) => code is CategoryCode.BukUnresolved
        or CategoryCode.IdentityAmbiguous or CategoryCode.OpenPeriodNotAccrued
        or CategoryCode.HistoricalEvidenceMissing or CategoryCode.CompensationSuspense;
}

static string BukMode(CategoryCode code) => code switch
{
    CategoryCode.BukSplitLegitimate => "SplitLegitimo",
    CategoryCode.BukDuplicate => "Duplicado",
    CategoryCode.BukUnresolved => "SinResolver",
    _ => "Normal"
};

static BukMultiMode ClassifyBukMultiRow(IReadOnlyList<VacationApiBuk> rows)
{
    // Un split legítimo reparte el derecho anual en tramos/componentes del mismo período
    // (por ejemplo 22 + 8, 27,92 + 2 o 3 + 27). Un duplicado repite un derecho anual completo
    // (30 + 30) sobre la misma ventana o una ventana casi idéntica.
    var nearSameWindow = rows.All(a => rows.All(b => b.Id == a.Id
        || (Math.Abs(a.PeriodStartDate.DayNumber - b.PeriodStartDate.DayNumber) <= 2
            && Math.Abs((a.PeriodEndDate ?? a.PeriodStartDate).DayNumber
                        - (b.PeriodEndDate ?? b.PeriodStartDate).DayNumber) <= 2)));

    if (!nearSameWindow)
    {
        // Ventanas claramente distintas: si dos filas se solapan casi por completo, es duplicado.
        var nearFullOverlap = rows.Any(a => rows.Any(b => b.Id != a.Id
            && a.PeriodStartDate <= b.PeriodStartDate
            && (a.PeriodEndDate ?? a.PeriodStartDate) >= (b.PeriodEndDate ?? b.PeriodStartDate)));
        return nearFullOverlap ? BukMultiMode.Duplicate : BukMultiMode.Split;
    }

    var anyAnnualRow = rows.Any(row => row.EarnedDays >= 29m);
    return anyAnnualRow ? BukMultiMode.Duplicate : BukMultiMode.Split;
}

static bool IsLedgerBag(string bag) =>
    bag is VacationLedgerCategory.Legales or VacationLedgerCategory.LegalesVencidas;

static VacationLaborLink? ResolveLedgerLink(
    IReadOnlyList<VacationLaborLink> links, VacationLedgerFinal row)
{
    if (!string.IsNullOrWhiteSpace(row.VinculoLaboralId))
        return links.FirstOrDefault(link =>
            string.Equals(link.VinculoLaboralId, row.VinculoLaboralId.Trim(),
                StringComparison.OrdinalIgnoreCase));
    if (row.PeriodStartDate is { } start)
        return VacationLaborLinkResolver.ResolveForDate(links, start);
    return links.Count == 1 ? links[0] : null;
}

static VacationLaborPeriod ResolveLedgerPeriod(VacationLaborLink? link, VacationLedgerFinal row)
{
    if (link is not null && row.PeriodStartDate is { } start)
    {
        return VacationPeriodResolver.Resolve(start, link.HireDate)
               ?? new VacationLaborPeriod(start, row.PeriodEndDate ?? start, 0, row.Period, false);
    }
    return new VacationLaborPeriod(
        row.PeriodStartDate ?? DateOnly.MinValue,
        row.PeriodEndDate ?? row.PeriodStartDate ?? DateOnly.MinValue,
        0,
        row.EarningPeriodId ?? row.Period,
        false);
}

static string EvidenceKey(VacationApiBuk row) =>
    $"{row.Id}:{row.VacationDefinitionId}:{row.IsProportional}:{row.PeriodStartDate:yyyy-MM-dd}:{row.PeriodEndDate:yyyy-MM-dd}:{row.EarnedDays:0.####}:{row.Compensated}:{row.SyncedAt.Ticks}";

static bool Same(string? left, string? right) =>
    string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

static string? GetOption(string[] arguments, string name)
{
    var index = Array.FindIndex(arguments, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}

static List<AuditRow> MarkSafe(List<AuditRow> rows, int employeeId, bool eligible, string reason) =>
    rows.Select(row => row.EmployeeId == employeeId
        ? row with { Eligible = eligible, Exclusion = reason, SimulationStatus = "PendienteRevision", SimulationReasons = reason }
        : row).ToList();

static List<AuditRow> MarkSafePeriod(List<AuditRow> rows, int employeeId, string period, bool eligible, string reason) =>
    rows.Select(row => row.EmployeeId == employeeId && Same(row.Period, period)
        ? row with { Eligible = eligible, Exclusion = reason, SimulationStatus = "PendienteRevision", SimulationReasons = reason }
        : row).ToList();

static List<AuditRow> ReplaceSafe(
    List<AuditRow> rows, int employeeId, Candidate candidate, decimal? beforeProjected, decimal? after,
    decimal simDelta, string simulationStatus, string? simulationReasons, bool eligible,
    string proposedConfidence) =>
    rows.Select(row => row.EmployeeId == employeeId
                       && Same(row.VinculoLaboralId, candidate.Link?.VinculoLaboralId)
                       && Same(row.Period, candidate.Period.Label)
        ? row with
        {
            BalanceProjectedBefore = beforeProjected,
            BalanceAfter = after,
            SimulatedDelta = simDelta,
            SimulationStatus = simulationStatus,
            SimulationReasons = simulationReasons,
            Eligible = eligible,
            Exclusion = eligible ? null : simulationReasons,
            ProposedConfidence = proposedConfidence
        }
        : row).ToList();

internal sealed record EmployeeRow(int EmployeeId, string FullName, DateOnly? HireDate, DateOnly? TerminationDate);
internal sealed record Category(CategoryCode Code, string Label, string Exclusion, string Impact, string Action);
internal sealed record SummaryRow(
    CategoryCode CategoryCode, string CategoryLabel, int Rows, int Employees, int Periods,
    decimal OpeningLegal, decimal CurrentLegal, decimal BukExact, decimal PendingDifference,
    int EligibleRows, decimal EligibleDifference, decimal GoceEffective, decimal CompensationEffective);
internal sealed record BukRowDump(
    int EmployeeId, int BukId, int? DefinitionId, bool IsProportional, bool Compensated,
    DateOnly PeriodStart, DateOnly? PeriodEnd, decimal EarnedDays, DateOnly? EarnedAt,
    DateOnly? ExpirationDate, string Resolution, string? VinculoLaboralId, string? Period,
    string Category, string Mode);
internal sealed record AuditRow(
    int EmployeeId, string EmployeeName, string? VinculoLaboralId, string Period,
    DateOnly PeriodStart, DateOnly PeriodEnd, CategoryCode CategoryCode, string CategoryLabel,
    string ProposedAction, decimal OpeningLegal, decimal OpeningExpired, decimal? CurrentLegal,
    decimal CurrentExpired, decimal BukExact, int BukRows, int BukUnresolved, decimal PriorAdjustments,
    decimal PendingDifference, decimal GoceEffective, decimal CompensationEffective,
    decimal BalanceBefore, decimal? BalanceProjectedBefore, decimal? BalanceAfter, decimal? SimulatedDelta,
    string Confidence, string EvidenceConfidence, string? ProposedConfidence, DateOnly? EarnedAt,
    bool PeriodOpen, string PlanningImpact, bool Eligible, string? Exclusion, string BukEvidenceIds,
    string OpeningRunIds, string? SimulationStatus, string? SimulationReasons, string BukMode);

internal enum CategoryCode
{
    Coincident,
    AlreadyRegularized,
    RightExcessLegal,
    RightExcessExpired,
    RightDeficitLegal,
    RightDeficitExpired,
    BukSplitLegitimate,
    BukDuplicate,
    BukUnresolved,
    IdentityAmbiguous,
    OpenPeriodNotAccrued,
    HistoricalEvidenceMissing,
    CompensationSuspense,
    DevengoDifference
}

internal enum BukMultiMode
{
    Split,
    Duplicate
}

internal sealed class Candidate(VacationLaborLink? link, VacationLaborPeriod period)
{
    public VacationLaborLink? Link { get; } = link;
    public VacationLaborPeriod Period { get; } = period;
    public List<VacationLedgerFinal> LedgerRows { get; } = [];
    public List<VacationApiBuk> BukRows { get; } = [];
    public List<VacationApiBuk> BukUnresolvedRows { get; } = [];
}

internal sealed class SimpleFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);
    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}

internal sealed class AllowAllWriteGuard : IImpersonationWriteGuard
{
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
