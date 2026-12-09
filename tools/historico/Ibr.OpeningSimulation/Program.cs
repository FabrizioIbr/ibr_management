using System.Data.Common;
using System.Globalization;
using Azure.Core;
using Azure.Identity;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

var promoteRunText = GetOption(args, "--promote");
var rollbackRunText = GetOption(args, "--rollback");
if (!string.IsNullOrWhiteSpace(promoteRunText) || !string.IsNullOrWhiteSpace(rollbackRunText))
{
    var promotionStageConnection = GetOption(args, "--stage-connection");
    if (string.IsNullOrWhiteSpace(promotionStageConnection))
    {
        Console.Error.WriteLine("Falta --stage-connection para promoción/rollback.");
        return 2;
    }

    var actor = GetOption(args, "--actor") ?? "OpeningPromotion";
    var sqlOptions = BuildSqlServerOptions(promotionStageConnection);
    var promotion = new VacationOpeningPromotionService(new SqlServerFactory(sqlOptions));

    if (!string.IsNullOrWhiteSpace(promoteRunText))
    {
        if (!int.TryParse(promoteRunText, out var promoteRunId) || promoteRunId <= 0)
        {
            Console.Error.WriteLine("--promote requiere un OpeningRunId válido.");
            return 2;
        }

        if (!args.Contains("--confirm-promote"))
        {
            Console.Error.WriteLine("Promoción bloqueada: agrega --confirm-promote para escribir en el Ledger oficial.");
            return 3;
        }

        var promotionCutoff = DateOnly.TryParse(GetOption(args, "--cutoff"), CultureInfo.InvariantCulture, out var promotionParsedCutoff)
            ? promotionParsedCutoff
            : new DateOnly(2026, 11, 30);
        var promotionResult = await promotion.PromoteAsync(promoteRunId, promotionCutoff, actor);
        PrintPromotionResult("promoción", promotionResult);
        return promotionResult.Succeeded ? 0 : 1;
    }

    if (!int.TryParse(rollbackRunText, out var rollbackRunId) || rollbackRunId <= 0)
    {
        Console.Error.WriteLine("--rollback requiere un OpeningRunId válido.");
        return 2;
    }

    if (!args.Contains("--confirm-rollback"))
    {
        Console.Error.WriteLine("Rollback bloqueado: agrega --confirm-rollback para revertir el Ledger oficial.");
        return 3;
    }

    var rollback = await promotion.RollbackAsync(rollbackRunId, actor);
    PrintPromotionResult("rollback", rollback);
    return rollback.Succeeded ? 0 : 1;
}

var source = GetOption(args, "--source");
if (string.IsNullOrWhiteSpace(source))
{
    Console.Error.WriteLine(
        "Uso: dotnet run -- --source <raiz> --run <id> [--cutoff 2026-11-30] [--report <ruta.csv>]");
    return 2;
}

var runText = GetOption(args, "--run");
if (string.IsNullOrWhiteSpace(runText) || !int.TryParse(runText, out var runId) || runId <= 0)
{
    Console.Error.WriteLine("Falta --run <id> válido. Es obligatorio para toda corrida; no hay valor por defecto.");
    return 2;
}

var cutoff = DateOnly.TryParse(GetOption(args, "--cutoff"), CultureInfo.InvariantCulture, out var parsedCutoff)
    ? parsedCutoff
    : new DateOnly(2026, 11, 30);
var reportPath = GetOption(args, "--report");
var correctFifo = args.Contains("--correct-fifo");
var acVnSourceOverride = GetOption(args, "--ac-vn-source");
var acVnSource = acVnSourceOverride
    ?? "(importador: db/db_queries/ledger_final_completo.csv)";
var correctionReport = GetOption(args, "--correction-report");
var supersedeRunText = GetOption(args, "--supersede-run");
int? supersedeRunId = int.TryParse(supersedeRunText, out var parsedSupersede) ? parsedSupersede : null;
var correctedAssignmentsReport = GetOption(args, "--corrected-assignments-report");

var importer = new VacationOpeningScenarioBImporter();
var data = await importer.LoadAsync(source);
var sourceIntegrityOk = data.MissingFiles.Count == 0
                        && data.HashMismatches.Count == 0
                        && data.AssignmentMismatches.Count == 0;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
connection.CreateFunction("getdate", () => DateTime.UtcNow);
connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
await using (var db = new IbrDbContext(options))
{
    await db.Database.EnsureCreatedAsync();
    db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
    foreach (var employee in data.Employees)
    {
        db.Employees.Add(new Employee
        {
            EmployeeId = employee.EmployeeId,
            CompanyId = 2,
            FullName = $"Empleado {employee.EmployeeId}",
            Email = $"mask-{employee.EmployeeId}@example.test",
            DocumentType = "MASK",
            DocumentNumber = $"MASK-{employee.EmployeeId}",
            HireDate = employee.HireDate,
            Status = "activo",
            SaldoActualBuk = employee.BukBalance,
        });
    }

    await db.SaveChangesAsync();
}

var service = new VacationOpeningSimulationService(new SqliteFactory(options));
var result = await service.SimulateAsync(new VacationOpeningSimulationRequest(
    runId, cutoff, data.Candidates, source, SourceIntegrityOk: sourceIntegrityOk));

Console.WriteLine("=== Apertura histórica · simulación DryRun ===");
Console.WriteLine($"Fuente: {source}");
Console.WriteLine($"Corte diagnóstico: {cutoff:yyyy-MM-dd} (Escenario B; no es corte operativo definitivo)");
Console.WriteLine($"Empleados fuente: {data.Employees.Count}");
Console.WriteLine($"Candidatos: {data.Candidates.Count}");
Console.WriteLine($"Cobertura empleados con candidato: {result.Items.Select(item => item.EmployeeId).Distinct().Count()}");
Console.WriteLine($"Confianza: Alta={data.Employees.Count(e => e.Confidence == VacationOpeningConfidence.Alta)}, " +
                  $"Media={data.Employees.Count(e => e.Confidence == VacationOpeningConfidence.Media)}, " +
                  $"Baja={data.Employees.Count(e => e.Confidence == VacationOpeningConfidence.Baja)}");
Console.WriteLine($"Bloqueado: {result.Blocked}; Motivo: {result.BlockReason ?? "-"}");
Console.WriteLine($"Aceptados: {result.Accepted}; Revisión: {result.Review}; " +
                  $"Suspense: {result.Suspense}; Baja confianza: {result.LowConfidence}; " +
                  $"Empleados en revisión: {result.Items.Where(item => item.RequiresReview).Select(item => item.EmployeeId).Distinct().Count()}; " +
                  $"Empleados con suspense: {result.Items.Where(item => item.Suspense > 0m).Select(item => item.EmployeeId).Distinct().Count()}");
Console.WriteLine($"Derechos: {result.Totals.Sum(t => t.DerechosGenerados):0.##}; " +
                  $"Truncas: {result.Totals.Sum(t => t.TruncasGeneradas):0.##}; " +
                  $"Goce: {result.Totals.Sum(t => t.GoceEfectivo):0.##}; " +
                  $"Compensaciones: {result.Totals.Sum(t => t.Compensaciones):0.##}; " +
                  $"Reservas: {result.Totals.Sum(t => t.ReservasAprobadas):0.##}; " +
                  $"Suspense: {result.Totals.Sum(t => t.Suspense):0.##}; " +
                  $"Neto: {result.Totals.Sum(t => t.Neto):0.##}");

var withBuk = result.BukComparisons.Where(item => item.SaldoBuk is not null).ToList();
var difference = withBuk.Sum(item => item.Diferencia ?? 0m);
var absolute = withBuk.Sum(item => Math.Abs(item.Diferencia ?? 0m));
Console.WriteLine($"Comparación Buk (empleado): comparables={withBuk.Count}; diferencia neta={difference:0.##}; absoluta={absolute:0.##}");
Console.WriteLine($"Mapeo solicitudes: filas={data.Requests.Count}; " +
                  $"empleados={data.Requests.Select(item => item.EmployeeId).Distinct().Count()}; " +
                  $"VacationIDs={data.Requests.Select(item => item.VacationId).Distinct().Count()}; " +
                  $"días goce solicitud={data.Requests.Sum(item => item.DaysGoce):0.##}; " +
                  $"asignaciones preparadas={data.Assignments.Count} ({data.Assignments.Sum(a => a.Days):0.##} días); " +
                  $"reservas={data.ReservationRequests}/{data.ReservationDays:0.##} días");
var sample34484 = data.Assignments
    .Where(item => item.VacationId == 34484)
    .OrderBy(item => item.Period)
    .Select(item => $"{item.Period}={item.Days:0.##}")
    .ToList();
Console.WriteLine($"VacationID 34484: {string.Join(", ", sample34484)}");
var projectionErrors = result.Items
    .Where(item => item.Neto != item.DerechosGenerados + item.TruncasGeneradas
                   - item.GoceEfectivo - item.Compensaciones)
    .ToList();
Console.WriteLine(projectionErrors.Count == 0
    ? "Cuadre interno movimientos/Ledger por candidato: OK"
    : $"Cuadre interno movimientos/Ledger: {projectionErrors.Count} diferencias");
Console.WriteLine(data.AssignmentMismatches.Count == 0
    ? "Cuadre asignaciones vs evidencia por empleado/período: OK"
    : $"Cuadre asignaciones vs evidencia: {data.AssignmentMismatches.Count} diferencias");
var assignmentTotals = data.Assignments
    .GroupBy(item => (item.EmployeeId, item.Period))
    .ToDictionary(group => group.Key, group => group.Sum(item => item.Days));
var goceAsignableTotals = result.Items
    .Where(item => !item.IsSuspense)
    .GroupBy(item => (item.EmployeeId, item.Period))
    .ToDictionary(group => group.Key, group => group.Sum(item => item.GoceSolicitudes));
var movementMismatches = assignmentTotals.Keys
    .Concat(goceAsignableTotals.Keys)
    .Distinct()
    .Count(key => Math.Abs(assignmentTotals.GetValueOrDefault(key)
                            - goceAsignableTotals.GetValueOrDefault(key)) > 0.005m);
Console.WriteLine(movementMismatches == 0
    ? "Cuadre asignaciones vs movimientos Goce asignables: OK"
    : $"Cuadre asignaciones vs movimientos Goce asignables: {movementMismatches} diferencias");
Console.WriteLine($"Disponible candidato (ledger - suspense - reservas): " +
                  $"{result.BukComparisons.Sum(item => item.SaldoCandidato):0.##} días");
Console.WriteLine($"Verificación esperada: suspense=45.00; reservas=92.00; asignaciones=938.00; " +
                  $"disponible=16116.91. Observado: suspense={result.Totals.Sum(t => t.Suspense):0.##}; " +
                  $"reservas={data.ReservationDays:0.##}; asignaciones={data.Assignments.Sum(a => a.Days):0.##}; " +
                  $"disponible={result.BukComparisons.Sum(item => item.SaldoCandidato):0.##}.");

if (data.MissingFiles.Count > 0)
{
    Console.WriteLine("Archivos faltantes:");
    foreach (var missing in data.MissingFiles) Console.WriteLine($"  - {missing}");
}

if (data.HashMismatches.Count > 0)
{
    Console.WriteLine("Hashes no coincidentes:");
    foreach (var mismatch in data.HashMismatches) Console.WriteLine($"  - {mismatch}");
}

if (data.AssignmentMismatches.Count > 0)
{
    Console.WriteLine("Asignaciones que no cuadran con la evidencia:");
    foreach (var mismatch in data.AssignmentMismatches) Console.WriteLine($"  - {mismatch}");
}

VacationOpeningCorrectedScenario? correctedScenario = null;
if (correctFifo)
{
    var acVnProtected = acVnSourceOverride is null
        ? data.AcVnProtectedPeriods
        : LoadAcVnProtectedPeriods(acVnSourceOverride);
    var correction = VacationOpeningFifoCorrection.Apply(
        result.Items, data.Requests, data.Employees, acVnProtected, cutoff);

    var affected = correction.Employees.Count(employee => employee.BeforeTotal != employee.AfterTotal
        || employee.Periods.Any(period => period.BeforePending != period.AfterPending));
    var originalByVacation = data.Assignments
        .GroupBy(assignment => assignment.VacationId)
        .ToDictionary(
            group => group.Key,
            group => group.GroupBy(item => item.Period)
                .ToDictionary(items => items.Key, items => items.Sum(item => item.Days)));
    var processed = correction.Employees
        .SelectMany(employee => employee.Requests.Select(request => new { employee.EmployeeId, Request = request }))
        .ToList();
    var changed = processed.Where(item =>
    {
        originalByVacation.TryGetValue(item.Request.VacationId, out var before);
        var after = item.Request.Allocations
            .GroupBy(allocation => allocation.Period)
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Days));
        var keys = (before?.Keys ?? Enumerable.Empty<string>())
            .Union(after.Keys, StringComparer.OrdinalIgnoreCase);
        return keys.Any(key => Math.Abs(
            (before?.GetValueOrDefault(key) ?? 0m) - after.GetValueOrDefault(key)) > 0.005m);
    }).ToList();
    var blockedEmployees = correction.Employees
        .Where(employee => employee.AutomaticBlocked)
        .Select(employee => employee.EmployeeId)
        .ToHashSet();
    var allRequests = data.Requests.Where(request => request.DaysGoce > 0m).ToList();
    var blockedRequests = allRequests.Where(request => blockedEmployees.Contains(request.EmployeeId)).ToList();
    var acVnEmployees = correction.Employees
        .Where(employee => employee.Periods.Any(period => period.AcVnProtected))
        .Select(employee => employee.EmployeeId)
        .Distinct()
        .Count();

    Console.WriteLine("=== Corrección FIFO V2 local ===");
    Console.WriteLine($"AC-VN fuente: {acVnSource}");
    Console.WriteLine($"Empleados con cambios de saldo por per�odo: {affected}");
    Console.WriteLine($"Solicitudes totales: {allRequests.Count}; d�as={allRequests.Sum(request => request.DaysGoce):0.##}");
    Console.WriteLine($"Baja confianza bloqueada: empleados={blockedEmployees.Count}; solicitudes={blockedRequests.Count}; d�as={blockedRequests.Sum(request => request.DaysGoce):0.##}");
    Console.WriteLine($"Solicitudes procesadas: {processed.Count}; d�as={processed.Sum(item => item.Request.Days):0.##}");
    Console.WriteLine($"Solicitudes redistribuidas: {changed.Count}; d�as={changed.Sum(item => item.Request.Days):0.##}; empleados={changed.Select(item => item.EmployeeId).Distinct().Count()}");
    Console.WriteLine($"Sin asignar: {correction.UnallocatedDays:0.##}");
    Console.WriteLine($"Antes: total={correction.BeforeTotal:0.##}; disponible={correction.BeforeAvailable:0.##}; suspense={correction.SuspenseDays:0.##}");
    Console.WriteLine($"Después: total={correction.AfterTotal:0.##}; disponible={correction.AfterAvailable:0.##}; suspense={correction.SuspenseDays:0.##}");

    foreach (var employeeId in new[] { 6761, 7147, 6887, 16137, 13664 })
    {
        var employee = correction.Employees.FirstOrDefault(item => item.EmployeeId == employeeId);
        if (employee is null) continue;
        Console.WriteLine($"CASO {employeeId} ({employee.Confidence}; bloqueado={employee.AutomaticBlocked}):");
        foreach (var period in employee.Periods.OrderBy(item => item.Start))
        {
            Console.WriteLine(
                $"  {period.Period}; cat={period.Category}; antes={period.BeforePending:0.##}; " +
                $"después={period.AfterPending:0.##}; acumuladas={period.Acumuladas:0.##}; " +
                $"truncas={period.Truncas:0.##}; reservas={period.Reservas:0.##}; AC-VN={period.AcVnProtected}");
        }
        Console.WriteLine($"  disponible antes={employee.BeforeAvailable:0.##}; después={employee.AfterAvailable:0.##}; unallocated={employee.Unallocated:0.##}");
    }

    if (!string.IsNullOrWhiteSpace(correctionReport))
    {
        await using var writer = new StreamWriter(correctionReport, false);
        await writer.WriteLineAsync("EmployeeID,Vinculo,Confianza,Bloqueado,Periodo,Inicio,Fin,MaximoGoce,Categoria,Antes,Despues,Delta,Truncas,Reservas,GoceMacro,GoceSolicitudesAntes,GoceSolicitudesDespues,Acumuladas,AcVnProtegido,Disponible,Suspense,SinAsignar");
        foreach (var employee in correction.Employees)
        {
            foreach (var period in employee.Periods)
            {
                await writer.WriteLineAsync(string.Join(",",
                    employee.EmployeeId,
                    Csv(employee.VinculoLaboralId),
                    Csv(employee.Confidence),
                    employee.AutomaticBlocked,
                    Csv(period.Period),
                    period.Start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
                    period.End?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
                    period.MaxUseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
                    Csv(period.Category),
                    period.BeforePending.ToString("0.##", CultureInfo.InvariantCulture),
                    period.AfterPending.ToString("0.##", CultureInfo.InvariantCulture),
                    (period.AfterPending - period.BeforePending).ToString("0.##", CultureInfo.InvariantCulture),
                    period.Truncas.ToString("0.##", CultureInfo.InvariantCulture),
                    period.Reservas.ToString("0.##", CultureInfo.InvariantCulture),
                    period.GoceMacro.ToString("0.##", CultureInfo.InvariantCulture),
                    period.GoceSolicitudesBefore.ToString("0.##", CultureInfo.InvariantCulture),
                    period.GoceSolicitudesAfter.ToString("0.##", CultureInfo.InvariantCulture),
                    period.Acumuladas.ToString("0.##", CultureInfo.InvariantCulture),
                    period.AcVnProtected,
                    period.Available.ToString("0.##", CultureInfo.InvariantCulture),
                    employee.Suspense.ToString("0.##", CultureInfo.InvariantCulture),
                    employee.Unallocated.ToString("0.##", CultureInfo.InvariantCulture)));
            }
        }
        Console.WriteLine($"Reporte corrección: {correctionReport}");
    }


    if (!string.IsNullOrWhiteSpace(correctedAssignmentsReport))
    {
        await using var writer = new StreamWriter(correctedAssignmentsReport, false);
        await writer.WriteLineAsync("EmployeeID,VacationID,Inicio,DiasSolicitud,Periodo,Bolsa,DiasAsignados,SinAsignar,PeriodosAntes");
        foreach (var employee in correction.Employees)
        {
            foreach (var request in employee.Requests)
            {
                originalByVacation.TryGetValue(request.VacationId, out var before);
                var beforeText = before is null
                    ? string.Empty
                    : string.Join("|", before.OrderBy(item => item.Key).Select(item => $"{item.Key}:{item.Value:0.##}"));
                if (request.Allocations.Count == 0)
                {
                    await writer.WriteLineAsync(string.Join(",",
                        employee.EmployeeId,
                        request.VacationId,
                        request.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        request.Days.ToString("0.##", CultureInfo.InvariantCulture),
                        string.Empty,
                        string.Empty,
                        "0",
                        request.Unallocated.ToString("0.##", CultureInfo.InvariantCulture),
                        Csv(beforeText)));
                    continue;
                }

                foreach (var allocation in request.Allocations)
                {
                    await writer.WriteLineAsync(string.Join(",",
                        employee.EmployeeId,
                        request.VacationId,
                        request.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        request.Days.ToString("0.##", CultureInfo.InvariantCulture),
                        Csv(allocation.Period),
                        Csv(allocation.BagType),
                        allocation.Days.ToString("0.##", CultureInfo.InvariantCulture),
                        request.Unallocated.ToString("0.##", CultureInfo.InvariantCulture),
                        Csv(beforeText)));
                }
            }
        }
        Console.WriteLine($"Asignaciones corregidas: {correctedAssignmentsReport}");
    }

    correctedScenario = VacationOpeningCorrectedScenarioBuilder.Build(correction, runId, data.Assignments);
    if (string.IsNullOrWhiteSpace(GetOption(args, "--stage-connection")) && !args.Contains("--plan-stage"))
    {
        return 0;
    }
}

if (args.Contains("--plan-stage"))
{
    var plannedItems = correctedScenario?.Items ?? result.Items;
    var plannedAssignments = correctedScenario?.Assignments ?? data.Assignments;
    var plannedRequest = new VacationOpeningStagingRequest(
        runId, cutoff, plannedItems,
        Assignments: plannedAssignments,
        SourceIntegrityOk: sourceIntegrityOk,
        SupersedeOpeningRunId: supersedeRunId);
    Console.WriteLine($"Staging planificado: run={runId}; empleados={plannedItems.Select(item => item.EmployeeId).Distinct().Count()}; " +
                      $"items={plannedItems.Count}; asignaciones={plannedAssignments.Count} ({plannedAssignments.Sum(item => item.Days):0.##} d�as); " +
                      $"suspense={plannedItems.Where(item => item.IsSuspense).Sum(item => item.Suspense):0.##}; " +
                      $"ac-vn-items={plannedItems.Count(item => item.LedgerType == VacationLedgerCategory.LegalesVencidas && item.Acumuladas > 0m)}; " +
                      $"supersede={supersedeRunId?.ToString() ?? "-"}");
    Console.WriteLine($"Alcance={VacationOpeningLoteIdentity.BuildScope(runId, cutoff)}; " +
                      $"huella={VacationOpeningLoteIdentity.ComputeContentHash(plannedRequest)}");
    if (string.IsNullOrWhiteSpace(GetOption(args, "--stage-connection"))) return 0;
}

var stageConnection = GetOption(args, "--stage-connection");
if (!string.IsNullOrWhiteSpace(stageConnection))
{
    if (result.Blocked)
    {
        Console.Error.WriteLine("Staging bloqueado: la simulación está bloqueada.");
        return 4;
    }

    if (!args.Contains("--confirm-stage"))
    {
        Console.Error.WriteLine("Staging bloqueado: agrega --confirm-stage para escribir en las tablas Temp.");
        return 3;
    }

    var stageOptions = new DbContextOptionsBuilder<IbrDbContext>()
        .UseSqlServer(stageConnection)
        .Options;
    var stagingRequest = new VacationOpeningStagingRequest(
        runId, cutoff,
        correctedScenario?.Items ?? result.Items,
        Assignments: correctedScenario?.Assignments ?? data.Assignments,
        SourceIntegrityOk: sourceIntegrityOk,
        SupersedeOpeningRunId: supersedeRunId);
    var contentHash = VacationOpeningLoteIdentity.ComputeContentHash(stagingRequest);
    var scope = VacationOpeningLoteIdentity.BuildScope(runId, cutoff);
    Console.WriteLine($"Staging: alcance={scope}; huella={contentHash}");
    var writer = new VacationOpeningStagingWriter(new SqlServerFactory(stageOptions));
    var staged = await writer.StageAsync(stagingRequest);
    Console.WriteLine($"Staging Temp: lotes={staged.Lotes}, movimientos={staged.Movimientos}, " +
                      $"ledger={staged.LedgerRows}, asignaciones={staged.Assignments}, " +
                      $"convenios={staged.Conventions}, committed={staged.Committed}");
}

if (!string.IsNullOrWhiteSpace(reportPath))
{
    await using var writer = new StreamWriter(reportPath, false);
    await writer.WriteLineAsync("EmployeeID,VinculoLaboralId,Periodo,Bolsa,Confianza,Estado,RequiereRevision," +
        "Derechos,Truncas,Goce,Compensaciones,Reservas,Suspense,Neto,BukBalance,DiferenciaBuk,PostingKey,SourceHash,Motivo");
    foreach (var item in result.Items.OrderBy(item => item.EmployeeId).ThenBy(item => item.Period))
    {
        await writer.WriteLineAsync(string.Join(",",
            item.EmployeeId,
            Csv(item.VinculoLaboralId),
            Csv(item.Period),
            Csv(item.Bag),
            Csv(item.Confidence),
            Csv(item.Status),
            item.RequiresReview,
            item.DerechosGenerados.ToString("0.##", CultureInfo.InvariantCulture),
            item.TruncasGeneradas.ToString("0.##", CultureInfo.InvariantCulture),
            item.GoceEfectivo.ToString("0.##", CultureInfo.InvariantCulture),
            item.Compensaciones.ToString("0.##", CultureInfo.InvariantCulture),
            item.ReservasAprobadas.ToString("0.##", CultureInfo.InvariantCulture),
            item.Suspense.ToString("0.##", CultureInfo.InvariantCulture),
            item.Neto.ToString("0.##", CultureInfo.InvariantCulture),
            item.BukBalance?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty,
            item.BukDifference?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty,
            Csv(item.PostingKey),
            item.SourceHash,
            Csv(item.Reason ?? string.Empty)));
    }
    Console.WriteLine($"Reporte: {reportPath}");
}

return result.Blocked ? 1 : 0;

static HashSet<(int EmployeeId, string Period)> LoadAcVnProtectedPeriods(string path)
{
    var result = new HashSet<(int, string)>();
    if (!File.Exists(path)) return result;

    var lines = File.ReadLines(path).ToList();
    if (lines.Count == 0) return result;
    var headers = lines[0].Split(';');
    var employeeIndex = Array.FindIndex(headers, header => header.Equals("EmployeeID", StringComparison.OrdinalIgnoreCase));
    var periodIndex = Array.FindIndex(headers, header => header.Equals("Periodo", StringComparison.OrdinalIgnoreCase));
    var typeIndex = Array.FindIndex(headers, header => header.Equals("Tipo", StringComparison.OrdinalIgnoreCase));
    var accumulatedIndex = Array.FindIndex(headers, header => header.Equals("Acumuladas", StringComparison.OrdinalIgnoreCase));
    if (employeeIndex < 0 || periodIndex < 0 || typeIndex < 0 || accumulatedIndex < 0) return result;

    foreach (var line in lines.Skip(1))
    {
        var fields = line.Split(';');
        if (fields.Length <= Math.Max(Math.Max(employeeIndex, periodIndex), Math.Max(typeIndex, accumulatedIndex)))
            continue;
        if (!int.TryParse(fields[employeeIndex], out var employeeId)) continue;
        var period = fields[periodIndex].Trim();
        var type = fields[typeIndex].Trim();
        if (!type.Contains("VENCIDA", StringComparison.OrdinalIgnoreCase)) continue;
        if (!decimal.TryParse(fields[accumulatedIndex], NumberStyles.Any, CultureInfo.InvariantCulture, out var accumulated))
            continue;
        if (accumulated > 0m) result.Add((employeeId, period));
    }

    return result;
}

static DbContextOptions<IbrDbContext> BuildSqlServerOptions(string connectionString)
{
    var builder = new SqlConnectionStringBuilder(connectionString);
    builder.Remove("Authentication");
    builder.IntegratedSecurity = false;
    var options = new DbContextOptionsBuilder<IbrDbContext>();
    options.UseSqlServer(builder.ConnectionString);
    options.AddInterceptors(new AzureCliSqlTokenInterceptor());
    return options.Options;
}

static void PrintPromotionResult(string operation, VacationOpeningPromotionResult result)
{
    Console.WriteLine($"Operación: {operation}");
    Console.WriteLine($"Resultado: {(result.Succeeded ? "OK" : "BLOQUEADA")}");
    if (!string.IsNullOrWhiteSpace(result.Error))
        Console.WriteLine($"Error: {result.Error}");
    Console.WriteLine($"Empleados: {result.Employees}");
    Console.WriteLine($"Movimientos insertados: {result.MovementsInserted}");
    Console.WriteLine($"Ledger insertado: {result.LedgerInserted}");
    Console.WriteLine($"Asignaciones insertadas: {result.AssignmentsInserted}");
    Console.WriteLine($"Movimientos legacy anulados: {result.LegacyMovementsAnnulled}");
    Console.WriteLine($"Ledger legacy cerrado: {result.LegacyLedgerClosed}");
}

static string? GetOption(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static string Csv(string value) => value.Contains(',') || value.Contains('"')
    ? $"\"{value.Replace("\"", "\"\"")}\""
    : value;

file sealed class SqliteFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);

    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new IbrDbContext(options));
}

file sealed class SqlServerFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);

    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new IbrDbContext(options));
}

file sealed class AzureCliSqlTokenInterceptor : DbConnectionInterceptor
{
    private static readonly TokenRequestContext SqlScope = new(["https://database.windows.net/.default"]);
    private readonly AzureCliCredential credential = new();

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        Configure(connection);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        Configure(connection);
        return result;
    }

    private void Configure(DbConnection connection)
    {
        if (connection is not SqlConnection sqlConnection) return;
        sqlConnection.AccessTokenCallback = async (_, cancellationToken) =>
        {
            var token = await credential.GetTokenAsync(SqlScope, cancellationToken);
            return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
        };
    }
}
