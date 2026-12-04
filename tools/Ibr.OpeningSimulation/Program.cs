using System.Globalization;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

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
        runId, cutoff, result.Items,
        Assignments: data.Assignments,
        SourceIntegrityOk: sourceIntegrityOk);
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
