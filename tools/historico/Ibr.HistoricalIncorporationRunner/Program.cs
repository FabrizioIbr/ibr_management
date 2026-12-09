using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.VisualBasic.FileIO;

var mode = GetOption(args, "--mode") ?? "simulate";
if (!string.Equals(mode, "simulate", StringComparison.OrdinalIgnoreCase)
    && !string.Equals(mode, "apply", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Modo inválido. Usa --mode simulate (predeterminado) o --mode apply.");
    return 2;
}
var simulation = !string.Equals(mode, "apply", StringComparison.OrdinalIgnoreCase);

const string expectedDatabase = "sqldb-ibrmanagement";
const string userSecretsId = "265b7c5a-23a4-4628-9403-f7536c49a56c";
const string authorizedActor = "fabrizio.diaz";

var root = FindRepositoryRoot();
var outputRoot = Path.Combine(root, "artifacts", "historico_incorporacion");
Directory.CreateDirectory(outputRoot);

var connectionString = ReadConnectionString(userSecretsId);
var builder = new SqlConnectionStringBuilder(connectionString);
if (!string.Equals(builder.InitialCatalog, expectedDatabase, StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine(
        $"Destino no autorizado. La base configurada es '{builder.InitialCatalog}', se esperaba '{expectedDatabase}'.");
    return 3;
}

var useAzureCli = builder.Authentication == SqlAuthenticationMethod.ActiveDirectoryDefault
                  && builder.DataSource.Contains(".database.windows.net", StringComparison.OrdinalIgnoreCase);
if (useAzureCli) PrepareAzureCliConfig();
if (useAzureCli)
{
    builder.Remove("Authentication");
    builder.Remove("User ID");
    builder.Remove("Password");
    builder.Remove("Integrated Security");
}

var options = new DbContextOptionsBuilder<IbrDbContext>()
    .UseSqlServer(builder.ConnectionString, sql =>
    {
        sql.CommandTimeout(120);
        sql.EnableRetryOnFailure(3);
    });
if (useAzureCli) options.AddInterceptors(new AzureCliSqlTokenInterceptor());
var factory = new RunnerDbContextFactory(options.Options);

Console.WriteLine($"Destino confirmado: {expectedDatabase}");
Console.WriteLine($"Modo: {(simulation ? "SIMULAR (solo lectura)" : "APLICAR")}");

var capturedAt = DateTime.UtcNow;
var baseline = await CaptureBaselineAsync(factory, outputRoot, simulation ? "baseline_ledger.csv" : "baseline_ledger_apply.csv");
Console.WriteLine(
    $"Línea base: acuerdos={baseline.Acuerdos}, convenios={baseline.Convenios}, " +
    $"movimientos={baseline.MovimientosTotal} (vigentes {baseline.MovimientosVigentes}), " +
    $"MAX(MovimientoID)={baseline.MaxMovimientoId}, filas Ledger={baseline.LedgerRows}.");

if (simulation)
{
    var service = new VacationHistoricalConciliationService(factory, TimeProvider.System, root);
    var inventory = await service.BuildAsync(simulation: true);
    var candidates = inventory.Registros.Where(IsCandidate).ToList();

    WriteInventoryCsv(Path.Combine(outputRoot, "inventario_historico.csv"), inventory.Registros);
    WriteInventoryCsv(Path.Combine(outputRoot, "candidatos.csv"), candidates);

    var purchases = candidates.Where(record => record.Tipo == ConciliacionHistoricaTipo.Compra).ToList();
    var conventions = candidates.Where(record => record.Tipo == ConciliacionHistoricaTipo.Acumulacion).ToList();
    var excluded = inventory.Registros
        .Where(record => !IsCandidate(record))
        .GroupBy(record => (record.Tipo, record.Clasificacion))
        .Select(group => new
        {
            group.Key.Tipo,
            group.Key.Clasificacion,
            Registros = group.Count(),
            Dias = group.Sum(record => record.Dias)
        })
        .OrderBy(item => item.Tipo)
        .ThenBy(item => item.Clasificacion)
        .ToList();

    var summary = new
    {
        Destino = expectedDatabase,
        CapturadoEl = capturedAt,
        Modo = "Simular",
        Baseline = new
        {
            baseline.Acuerdos,
            baseline.Convenios,
            baseline.MovimientosTotal,
            baseline.MovimientosVigentes,
            baseline.MaxMovimientoId,
            baseline.LedgerRows,
            baseline.Ganadas,
            baseline.Tomadas,
            baseline.Compensadas,
            baseline.Adelantadas,
            baseline.Vencidas,
            baseline.Truncas,
            baseline.Acumuladas,
            baseline.Saldo,
            LedgerHash = baseline.LedgerHash
        },
        Compras = new { Registros = purchases.Count, Dias = purchases.Sum(record => record.Dias) },
        Acumulaciones = new { Registros = conventions.Count, Dias = conventions.Sum(record => record.Dias) },
        Total = new { Registros = candidates.Count, Dias = candidates.Sum(record => record.Dias) },
        ImpactoContable = candidates.Sum(record => record.ImpactoContable),
        Excluidos = excluded,
        Advertencias = inventory.Advertencias
    };
    await File.WriteAllTextAsync(
        Path.Combine(outputRoot, "simulacion_resumen.json"),
        JsonSerializer.Serialize(summary, JsonOptions.Default), Encoding.UTF8);

    Console.WriteLine($"Compras candidatas: {purchases.Count} / {purchases.Sum(record => record.Dias):0.##} días.");
    Console.WriteLine($"Acumulaciones candidatas: {conventions.Count} / {conventions.Sum(record => record.Dias):0.##} días.");
    Console.WriteLine($"Total candidatos: {candidates.Count} / {candidates.Sum(record => record.Dias):0.##} días. Impacto: {summary.ImpactoContable:0.##}.");
    Console.WriteLine($"Inventario: {Path.Combine(outputRoot, "inventario_historico.csv")}");
    Console.WriteLine($"Candidatos: {Path.Combine(outputRoot, "candidatos.csv")}");
    Console.WriteLine($"Resumen: {Path.Combine(outputRoot, "simulacion_resumen.json")}");
    foreach (var item in excluded)
        Console.WriteLine($"Excluido {item.Tipo}/{item.Clasificacion}: {item.Registros} registros / {item.Dias:0.##} días.");
    return 0;
}

// -------------------- Modo Aplicar --------------------
if (!args.Contains("--confirm"))
{
    Console.Error.WriteLine("El modo aplicar exige --confirm.");
    return 4;
}
var actor = GetOption(args, "--actor");
if (!string.Equals(actor, authorizedActor, StringComparison.Ordinal))
{
    Console.Error.WriteLine($"El modo aplicar exige --actor {authorizedActor}.");
    return 4;
}

var candidatesPath = Path.Combine(outputRoot, "candidatos.csv");
if (!File.Exists(candidatesPath))
{
    Console.Error.WriteLine("No existe candidatos.csv. Ejecuta primero el modo simulate y revisa el inventario.");
    return 5;
}

var keys = ReadSourceRecordKeys(candidatesPath);
if (keys.Count == 0)
{
    Console.Error.WriteLine("candidatos.csv no contiene SourceRecordKey.");
    return 5;
}

var guard = new RunnerWriteGuard(authorized: true);
var applyService = new VacationHistoricalConciliationService(factory, TimeProvider.System, root, guard);
var result = await applyService.IncorporateAsync(
    new ConciliacionHistoricaIncorporacionInput(
        Confirmar: true,
        AutorizadoPor: authorizedActor,
        Motivo: "Incorporación histórica controlada Fase 3",
        SourceRecordKeys: keys));

await File.WriteAllTextAsync(
    Path.Combine(outputRoot, "resultado_aplicacion.json"),
    JsonSerializer.Serialize(result, JsonOptions.Default), Encoding.UTF8);

var post = await CaptureBaselineAsync(factory, outputRoot, "post_ledger_apply.csv");
await using (var db = factory.CreateDbContext())
{
    var audits = await db.HistoricalIncorporationAudits.AsNoTracking().CountAsync();
    var verification = new
    {
        result.Ejecutada,
        result.Estado,
        result.ComprasInsertadas,
        result.ComprasDias,
        result.ConveniosInsertados,
        result.ConveniosDias,
        result.Omitidos,
        MovimientosNuevos = post.MovimientosTotal - baseline.MovimientosTotal,
        MovimientoMaxAntes = baseline.MaxMovimientoId,
        MovimientoMaxDespues = post.MaxMovimientoId,
        LedgerSinCambios = string.Equals(baseline.LedgerHash, post.LedgerHash, StringComparison.Ordinal),
        LedgerHash = baseline.LedgerHash,
        PostLedgerHash = post.LedgerHash,
        Acuerdos = post.Acuerdos,
        Convenios = post.Convenios,
        Auditorias = audits,
        Errores = result.Errores
    };
    await File.WriteAllTextAsync(
        Path.Combine(outputRoot, "verificacion_aplicacion.json"),
        JsonSerializer.Serialize(verification, JsonOptions.Default), Encoding.UTF8);
    Console.WriteLine(JsonSerializer.Serialize(verification, JsonOptions.Default));
}

return result.Ejecutada ? 0 : 6;

// -------------------- Helpers --------------------
static async Task<Baseline> CaptureBaselineAsync(
    IDbContextFactory<IbrDbContext> factory,
    string outputRoot,
    string fileName)
{
    await using var db = factory.CreateDbContext();
    var acuerdos = await db.AcuerdosCompra.AsNoTracking().CountAsync();
    var convenios = await db.ConveniosAcumulacion.AsNoTracking().CountAsync();
    var movimientos = await db.VacationMovements.AsNoTracking().CountAsync();
    var vigentes = await db.VacationMovements.AsNoTracking()
        .CountAsync(movement => movement.State == VacationMovementState.Vigente);
    var maxMovement = await db.VacationMovements.AsNoTracking()
        .MaxAsync(movement => (int?)movement.Id) ?? 0;
    var ledger = await db.LedgerFinales.AsNoTracking()
        .Where(row => row.IsCurrent)
        .OrderBy(row => row.Id)
        .Select(row => new
        {
            LedgerId = row.Id,
            row.EmployeeId,
            row.Period,
            row.EarningPeriodId,
            row.VinculoLaboralId,
            row.BagType,
            row.EarnedDays,
            row.TakenDays,
            row.CompensatedDays,
            row.AdvancedDays,
            row.ExpiredDays,
            row.TruncatedDays,
            row.AccumulatedDays,
            row.PendingBalance
        })
        .ToListAsync();

    var path = Path.Combine(outputRoot, fileName);
    var lines = new List<string>
    {
        "LedgerID,EmployeeID,Periodo,EarningPeriodId,VinculoLaboralId,Bolsa,Ganadas,Tomadas,Compensadas,Adelantadas,Vencidas,Truncas,Acumuladas,SaldoPendiente"
    };
    lines.AddRange(ledger.Select(row => string.Join(',',
        row.LedgerId, row.EmployeeId, Csv(row.Period), Csv(row.EarningPeriodId), Csv(row.VinculoLaboralId),
        Csv(row.BagType), Num(row.EarnedDays), Num(row.TakenDays), Num(row.CompensatedDays),
        Num(row.AdvancedDays), Num(row.ExpiredDays), Num(row.TruncatedDays), Num(row.AccumulatedDays),
        Num(row.PendingBalance))));
    await File.WriteAllLinesAsync(path, lines, new UTF8Encoding(false));
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));

    return new Baseline(
        acuerdos, convenios, movimientos, vigentes, maxMovement, ledger.Count, hash,
        ledger.Sum(row => row.EarnedDays), ledger.Sum(row => row.TakenDays),
        ledger.Sum(row => row.CompensatedDays), ledger.Sum(row => row.AdvancedDays),
        ledger.Sum(row => row.ExpiredDays), ledger.Sum(row => row.TruncatedDays),
        ledger.Sum(row => row.AccumulatedDays), ledger.Sum(row => row.PendingBalance));
}

static void WriteInventoryCsv(string path, IReadOnlyList<ConciliacionHistoricaRegistroDto> records)
{
    var lines = new List<string>
    {
        "Id,Tipo,EmployeeId,Documento,Colaborador,EstadoLaboral,VinculoLaboralId,Periodo,CategoriaOriginal,CategoriaNormalizada,Dias,Archivo,Hoja,Fila,FechaInicio,FechaFin,MovimientoContableId,DiasReconocidosLedger,EvidenciaBuk,NivelConfianza,Clasificacion,TablaDestino,AccionPropuesta,ImpactoContable,SaldoActual,SaldoProyectado,SourceRecordKey,EsCandidato,Motivo,EvidenciaPendiente,CoincideCon"
    };
    lines.AddRange(records.Select(record => string.Join(',',
        Csv(record.Id), Csv(record.Tipo), record.EmployeeId, Csv(record.Documento), Csv(record.Colaborador),
        Csv(record.EstadoLaboral), Csv(record.VinculoLaboralId), Csv(record.Periodo),
        Csv(record.CategoriaOriginal), Csv(record.CategoriaNormalizada), Num(record.Dias),
        Csv(record.Archivo), Csv(record.Hoja), record.Fila,
        Csv(record.FechaInicio?.ToString("yyyy-MM-dd")), Csv(record.FechaFin?.ToString("yyyy-MM-dd")),
        record.MovimientoContableId, Num(record.DiasReconocidosLedger), Csv(record.EvidenciaBuk),
        Csv(record.NivelConfianza), Csv(record.Clasificacion), Csv(record.TablaDestino),
        Csv(record.AccionPropuesta), Num(record.ImpactoContable), Num(record.SaldoActual),
        Num(record.SaldoProyectado), Csv(record.SourceRecordKey), IsCandidate(record) ? "true" : "false",
        Csv(record.Motivo), Csv(record.EvidenciaPendiente), Csv(record.CoincideCon))));
    File.WriteAllLines(path, lines, new UTF8Encoding(false));
}

static bool IsCandidate(ConciliacionHistoricaRegistroDto record) =>
    record.EmployeeId is > 0
    && !string.IsNullOrWhiteSpace(record.Periodo)
    && !string.IsNullOrWhiteSpace(record.VinculoLaboralId)
    && record.ImpactoContable == 0m
    && (record.Tipo == ConciliacionHistoricaTipo.Compra
            ? record.Clasificacion is ConciliacionHistoricaClasificacion.ContabilizadaIdentificada
                or ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento
            : record.Tipo == ConciliacionHistoricaTipo.Acumulacion
              && record.Clasificacion == ConciliacionHistoricaClasificacion.ProteccionPendienteAcreditar);

static List<string> ReadSourceRecordKeys(string path)
{
    var result = new List<string>();
    using var parser = new TextFieldParser(path, Encoding.UTF8);
    parser.SetDelimiters(",");
    parser.HasFieldsEnclosedInQuotes = true;
    var header = parser.ReadFields() ?? [];
    var index = Array.FindIndex(header, name => string.Equals(name, "SourceRecordKey", StringComparison.OrdinalIgnoreCase));
    if (index < 0) return result;
    while (!parser.EndOfData)
    {
        var fields = parser.ReadFields();
        if (fields is null || fields.Length <= index) continue;
        var value = fields[index]?.Trim();
        if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
    }
    return result.Distinct(StringComparer.Ordinal).ToList();
}

static string Csv(string? value) =>
    string.IsNullOrEmpty(value) ? string.Empty : "\"" + value.Replace("\"", "\"\"") + "\"";

static string Num(decimal? value) =>
    value?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

static string? GetOption(string[] args, string name)
{
    for (var index = 0; index < args.Length - 1; index++)
        if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
            return args[index + 1];
    return null;
}

static string FindRepositoryRoot()
{
    var current = new DirectoryInfo(AppContext.BaseDirectory);
    while (current is not null)
    {
        if (File.Exists(Path.Combine(current.FullName, "docs", "arquitectura", "macro_indemnizable.xlsm")))
            return current.FullName;
        current = current.Parent;
    }
    throw new InvalidOperationException("No se encontró la raíz del repositorio con docs/arquitectura.");
}

static string ReadConnectionString(string userSecretsId)
{
    var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "UserSecrets", userSecretsId, "secrets.json");
    if (!File.Exists(path))
        throw new InvalidOperationException("No se encontró User Secrets.");
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    if (!document.RootElement.TryGetProperty("ConnectionStrings:Default", out var value)
        || string.IsNullOrWhiteSpace(value.GetString()))
        throw new InvalidOperationException("No existe ConnectionStrings:Default.");
    return value.GetString()!;
}

static void PrepareAzureCliConfig()
{
    if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR"))) return;
    var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azure");
    if (!Directory.Exists(source)) return;
    var target = Path.Combine(AppContext.BaseDirectory, ".azure-cli");
    Directory.CreateDirectory(target);
    foreach (var file in new[] { "msal_token_cache.bin", "azureProfile.json", "msal_http_cache.bin" })
    {
        var origin = Path.Combine(source, file);
        if (File.Exists(origin)) File.Copy(origin, Path.Combine(target, file), overwrite: true);
    }
    Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", target);
    Environment.SetEnvironmentVariable("TMP", target);
    Environment.SetEnvironmentVariable("TEMP", target);
}

internal sealed record Baseline(
    int Acuerdos, int Convenios, int MovimientosTotal, int MovimientosVigentes, int MaxMovimientoId,
    int LedgerRows, string LedgerHash,
    decimal Ganadas, decimal Tomadas, decimal Compensadas, decimal Adelantadas,
    decimal Vencidas, decimal Truncas, decimal Acumuladas, decimal Saldo);

internal sealed class RunnerDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);
    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new IbrDbContext(options));
}

internal sealed class RunnerWriteGuard(bool authorized) : IImpersonationWriteGuard
{
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(authorized);
    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) =>
        authorized ? Task.CompletedTask : throw new ImpersonationWriteDeniedException();
}

internal sealed class AzureCliSqlTokenInterceptor : DbConnectionInterceptor
{
    private static readonly TokenRequestContext SqlScope = new(["https://database.windows.net/.default"]);
    private readonly AzureCliCredential _credential = new();

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        Configure(connection);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        Configure(connection);
        return result;
    }

    private void Configure(DbConnection connection)
    {
        if (connection is not SqlConnection sqlConnection) return;
        sqlConnection.AccessTokenCallback = async (_, cancellationToken) =>
        {
            var token = await _credential.GetTokenAsync(SqlScope, cancellationToken);
            return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
        };
    }
}

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Default = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}


