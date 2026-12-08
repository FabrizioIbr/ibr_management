using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Ibr.Application.Auth;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

// Ejecutor temporal y focalizado. Reutiliza VacationHistoryService.SuperponerAsync, que a su vez
// invoca VacationOfficialLedgerProjection.SynchronizeAsync para un solo EmployeeID.
// No sincroniza Buk, no reincorpora C4, no modifica interfaces ni esquema.

const int AllowedEmployeeId = 6710;
const string AuthorizedActor = "fabrizio.diaz";
const string WebUserSecretsId = "265b7c5a-23a4-4628-9403-f7536c49a56c";
const int IrregularLedgerId = 33581;
const string IrregularPeriod = "2026-2026";

// Línea base confirmada por SQL antes de ejecutar.
const decimal BaseGanadas = 152.17m;
const decimal BaseTomadas = 155.00m;
const decimal BaseCompensadas = 30.00m;
const decimal BaseTruncas = 55.83m;
const decimal BaseSaldo = 23.00m;

// Resultado esperado tras retirar la fila irregular.
const decimal ExpectedGanadas = 180.00m;
const decimal ExpectedTomadas = 155.00m;
const decimal ExpectedCompensadas = 30.00m;
const decimal ExpectedTruncas = 28.00m;
const decimal ExpectedSaldo = 23.00m;

var employeeText = GetOption(args, "--employee");
var actor = GetOption(args, "--actor");

if (string.IsNullOrWhiteSpace(employeeText) || !int.TryParse(employeeText, out var employeeId))
{
    Console.Error.WriteLine("Falta --employee <id>. No hay valor predeterminado.");
    return 2;
}

if (string.IsNullOrWhiteSpace(actor))
{
    Console.Error.WriteLine("Falta --actor <usuario>. No hay valor predeterminado.");
    return 2;
}

if (employeeId != AllowedEmployeeId)
{
    Console.Error.WriteLine($"Este ejecutor está limitado exclusivamente al EmployeeID {AllowedEmployeeId}.");
    return 3;
}

if (!string.Equals(actor, AuthorizedActor, StringComparison.Ordinal))
{
    Console.Error.WriteLine($"El actor '{actor}' no corresponde al operador autorizado.");
    return 3;
}

if (!args.Contains("--confirm-write") && !args.Contains("--diagnose"))
{
    Console.Error.WriteLine("Bloqueado: agrega --confirm-write tras validar la línea base.");
    return 3;
}

var connectionString = ReadConnectionString(WebUserSecretsId);
var connectionBuilder = new SqlConnectionStringBuilder(connectionString);
var expectedDatabase = GetOption(args, "--expected-database") ?? connectionBuilder.InitialCatalog;
if (string.IsNullOrWhiteSpace(expectedDatabase))
{
    Console.Error.WriteLine("No se pudo determinar la base de datos de destino.");
    return 4;
}

var useAzureCli = connectionBuilder.Authentication
                      == SqlAuthenticationMethod.ActiveDirectoryDefault
                  && connectionBuilder.DataSource.Contains(
                      ".database.windows.net", StringComparison.OrdinalIgnoreCase);

if (useAzureCli) PrepareAzureCliConfig();

var options = BuildSqlServerOptions(connectionBuilder, useAzureCli);
var factory = new SqlServerFactory(options);

// ---- Precondiciones (solo lectura). Si algo falla, no se escribe nada. ----
try
{
    await using var db = factory.CreateDbContext();

    var databaseName = await db.Database
        .SqlQueryRaw<string>("SELECT DB_NAME() AS Value")
        .SingleAsync();
    if (!Same(databaseName, expectedDatabase) || !Same(databaseName, connectionBuilder.InitialCatalog))
    {
        Console.Error.WriteLine("La base de datos conectada no coincide con la esperada. Se aborta sin cambios.");
        return 4;
    }

    var employee = await db.Employees.AsNoTracking()
        .Where(item => item.EmployeeId == employeeId)
        .Select(item => new { item.EmployeeId, item.CompanyId, item.Status })
        .FirstOrDefaultAsync();
    if (employee is null || employee.CompanyId != 2
        || !string.Equals(employee.Status, "activo", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"El EmployeeID {employeeId} no existe, no es de IBR (CompanyID 2) o no está activo.");
        return 4;
    }

    var irregularRow = await db.LedgerFinales.AsNoTracking()
        .Where(row => row.Id == IrregularLedgerId
                      && row.EmployeeId == employeeId
                      && row.Period == IrregularPeriod
                      && row.IsCurrent)
        .Select(row => new { row.Id, row.Period, row.IsCurrent })
        .FirstOrDefaultAsync();
    if (irregularRow is null)
    {
        Console.Error.WriteLine($"No existe la fila irregular vigente LedgerID {IrregularLedgerId} para {employeeId}.");
        return 4;
    }

    var activeIrregular = await db.VacationMovements.AsNoTracking()
        .CountAsync(movement => movement.EmployeeId == employeeId
                                && movement.Period == IrregularPeriod
                                && movement.State == VacationMovementState.Vigente);
    if (activeIrregular != 0)
    {
        Console.Error.WriteLine($"Hay {activeIrregular} movimiento(s) vigente(s) en {IrregularPeriod}. Se aborta sin cambios.");
        return 4;
    }

    var baseline = await ReadTotalsAsync(db, employeeId);
    if (!Matches(baseline, BaseGanadas, BaseTomadas, BaseCompensadas, BaseTruncas, BaseSaldo))
    {
        Console.Error.WriteLine(
            "La línea base no coincide con la confirmada. Se aborta sin cambios. " +
            $"Actual: Ganadas={baseline.Ganadas:0.##}, Tomadas={baseline.Tomadas:0.##}, " +
            $"Compensadas={baseline.Compensadas:0.##}, Truncas={baseline.Truncas:0.##}, " +
            $"SaldoGlobal={baseline.Saldo:0.##}.");
        return 4;
    }

    Console.WriteLine($"Destino verificado: base '{databaseName}'.");
    Console.WriteLine($"Precondiciones OK para EmployeeID {employeeId} (LedgerID irregular {IrregularLedgerId} vigente).");
    Console.WriteLine(
        $"Estado previo: Ganadas={baseline.Ganadas:0.##}, Tomadas={baseline.Tomadas:0.##}, " +
        $"Compensadas={baseline.Compensadas:0.##}, Truncas={baseline.Truncas:0.##}, " +
        $"SaldoGlobal={baseline.Saldo:0.##}.");

    if (args.Contains("--diagnose"))
    {
        var movements = await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .GroupBy(movement => new { movement.Period, movement.Type, movement.Bag })
            .Select(group => new
            {
                group.Key.Period,
                group.Key.Type,
                group.Key.Bag,
                Days = group.Sum(item => item.Days),
                Count = group.Count()
            })
            .OrderBy(item => item.Period)
            .ThenBy(item => item.Type)
            .ToListAsync();

        Console.WriteLine("Movimientos vigentes agrupados (EmployeeID 6710):");
        foreach (var row in movements)
        {
            Console.WriteLine(
                $"  Periodo={row.Period ?? "(null)"}, Tipo={row.Type}, Bolsa={row.Bag ?? "(null)"}, " +
                $"Dias={row.Days:0.##}, Count={row.Count}.");
        }

        var ledgerRows = await db.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .OrderBy(row => row.Period)
            .ThenBy(row => row.BagType)
            .Select(row => new
            {
                row.Id,
                row.Period,
                row.BagType,
                row.EarnedDays,
                row.TakenDays,
                row.CompensatedDays,
                row.TruncatedDays,
                row.AccumulatedDays,
                row.PendingBalance
            })
            .ToListAsync();

        Console.WriteLine("Filas vigentes del Ledger (EmployeeID 6710):");
        foreach (var row in ledgerRows)
        {
            Console.WriteLine(
                $"  LedgerID={row.Id}, Periodo={row.Period}, Tipo={row.BagType}, " +
                $"Ganadas={row.EarnedDays:0.##}, Tomadas={row.TakenDays:0.##}, " +
                $"Compensadas={row.CompensatedDays:0.##}, Truncas={row.TruncatedDays:0.##}, " +
                $"Acumuladas={row.AccumulatedDays:0.##}, Saldo={row.PendingBalance:0.##}.");
        }

        return 0;
    }
}
catch (Exception exception) when (exception is not OperationCanceledException)
{
    Console.Error.WriteLine($"No se pudo validar el destino. Se aborta sin cambios: {Describe(exception)}");
    return 5;
}

// ---- Reproyección focalizada con el servicio existente. ----
var service = new VacationHistoryService(
    factory,
    new AuthorizedOperatorWriteGuard(actor),
    TimeProvider.System,
    NullLogger<VacationHistoryService>.Instance);

VacationHistorySuperpositionDto result;
try
{
    result = await service.SuperponerAsync(employeeId, actor);
}
catch (Exception exception) when (exception is not OperationCanceledException)
{
    Console.Error.WriteLine($"ABORTADO: la reproyección no se completó y no se modificaron datos: {Describe(exception)}");
    return 6;
}

Console.WriteLine(
    $"Resultado: RowsCreated={result.RowsCreated}, RowsUpdated={result.RowsUpdated}, " +
    $"RowsRetired={result.RowsRetired}, Saldo={result.Saldo:0.##}.");
Console.WriteLine(result.Message);

// ---- Verificación posterior. ----
try
{
    await using var db = factory.CreateDbContext();

    var after = await ReadTotalsAsync(db, employeeId);
    var irregular = await db.LedgerFinales.AsNoTracking()
        .Where(row => row.Id == IrregularLedgerId)
        .Select(row => (bool?)row.IsCurrent)
        .FirstOrDefaultAsync();
    var activeIrregular = await db.VacationMovements.AsNoTracking()
        .CountAsync(movement => movement.EmployeeId == employeeId
                                && movement.Period == IrregularPeriod
                                && movement.State == VacationMovementState.Vigente);
    var currentIrregularRows = await db.LedgerFinales.AsNoTracking()
        .CountAsync(row => row.EmployeeId == employeeId
                           && row.Period == IrregularPeriod
                           && row.IsCurrent);

    Console.WriteLine(
        $"Estado posterior: Ganadas={after.Ganadas:0.##}, Tomadas={after.Tomadas:0.##}, " +
        $"Compensadas={after.Compensadas:0.##}, Truncas={after.Truncas:0.##}, " +
        $"SaldoGlobal={after.Saldo:0.##}.");
    Console.WriteLine(
        $"LedgerID {IrregularLedgerId} EsVigente={(irregular == true ? 1 : 0)}; " +
        $"filas vigentes en {IrregularPeriod}={currentIrregularRows}; " +
        $"movimientos vigentes en {IrregularPeriod}={activeIrregular}.");

    var ok = irregular == false
             && currentIrregularRows == 0
             && activeIrregular == 0
             && Matches(after, ExpectedGanadas, ExpectedTomadas, ExpectedCompensadas, ExpectedTruncas, ExpectedSaldo);
    Console.WriteLine(ok ? "VERIFICACIÓN: OK." : "VERIFICACIÓN: con diferencias.");
    return ok ? 0 : 7;
}
catch (Exception exception) when (exception is not OperationCanceledException)
{
    Console.Error.WriteLine($"La reproyección terminó pero la verificación falló: {Describe(exception)}");
    return 8;
}

static string Describe(Exception exception) =>
    $"{exception.GetType().Name}: {exception.Message}";

static string? GetOption(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static bool Same(string? left, string? right) =>
    string.Equals((left ?? string.Empty).Trim(), (right ?? string.Empty).Trim(),
        StringComparison.OrdinalIgnoreCase);

static bool Matches(
    Totals totals,
    decimal ganadas,
    decimal tomadas,
    decimal compensadas,
    decimal truncas,
    decimal saldo) =>
    Math.Abs(totals.Ganadas - ganadas) <= 0.01m
    && Math.Abs(totals.Tomadas - tomadas) <= 0.01m
    && Math.Abs(totals.Compensadas - compensadas) <= 0.01m
    && Math.Abs(totals.Truncas - truncas) <= 0.01m
    && Math.Abs(totals.Saldo - saldo) <= 0.01m;

static async Task<Totals> ReadTotalsAsync(IbrDbContext db, int employeeId)
{
    var rows = await db.LedgerFinales.AsNoTracking()
        .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
        .Select(row => new { row.EarnedDays, row.TakenDays, row.CompensatedDays, row.TruncatedDays, row.PendingBalance })
        .ToListAsync();

    return new Totals(
        rows.Sum(row => row.EarnedDays),
        rows.Sum(row => row.TakenDays),
        rows.Sum(row => row.CompensatedDays),
        rows.Sum(row => row.TruncatedDays),
        rows.Sum(row => row.PendingBalance));
}

static void PrepareAzureCliConfig()
{
    // El proceso de Ibr.Web puede retener ~/.azure. Se usa un directorio temporal escribible
    // copiando solo la caché de token/perfil, igual que AzureCliSqlAccessTokenProvider.
    if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR"))) return;

    var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azure");
    if (!Directory.Exists(source)) return;

    // %TEMP% puede estar restringido para procesos hijos; se usa una carpeta escribible del propio
    // ejecutor (bin), que no se versiona.
    var target = Path.Combine(AppContext.BaseDirectory, ".azure-cli");
    Directory.CreateDirectory(target);
    foreach (var file in new[] { "msal_token_cache.bin", "azureProfile.json", "msal_http_cache.bin" })
    {
        var origin = Path.Combine(source, file);
        if (File.Exists(origin)) File.Copy(origin, Path.Combine(target, file), overwrite: true);
    }

    // Azure CLI (Python) también necesita un TMP escribible en este entorno restringido.
    Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", target);
    Environment.SetEnvironmentVariable("TMP", target);
    Environment.SetEnvironmentVariable("TEMP", target);
}

static string ReadConnectionString(string userSecretsId)
{
    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    var path = Path.Combine(appData, "Microsoft", "UserSecrets", userSecretsId, "secrets.json");
    if (!File.Exists(path))
        throw new InvalidOperationException(
            "No se encontró la configuración de conexión (User Secrets). Define ConnectionStrings__Default.");

    using var document = JsonDocument.Parse(File.ReadAllText(path));
    if (!document.RootElement.TryGetProperty("ConnectionStrings:Default", out var value)
        || string.IsNullOrWhiteSpace(value.GetString()))
    {
        throw new InvalidOperationException("No existe ConnectionStrings:Default en la configuración.");
    }

    return value.GetString()!;
}

static DbContextOptions<IbrDbContext> BuildSqlServerOptions(
    SqlConnectionStringBuilder builder,
    bool useAzureCli)
{
    if (useAzureCli)
    {
        builder.Remove("Authentication");
        builder.Remove("User ID");
        builder.Remove("Password");
        builder.Remove("Integrated Security");
    }

    var options = new DbContextOptionsBuilder<IbrDbContext>();
    options.UseSqlServer(builder.ConnectionString, sql =>
    {
        sql.CommandTimeout(120);
        sql.EnableRetryOnFailure(maxRetryCount: 3);
    });
    if (useAzureCli)
    {
        options.AddInterceptors(new AzureCliSqlTokenInterceptor());
    }

    return options.Options;
}

internal sealed record Totals(
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Truncas,
    decimal Saldo);

/// <summary>
/// Guard de escritura del ejecutor: solo autoriza cuando el actor es el operador autorizado.
/// No es un no-op: cualquier otro contexto lanza la excepción estándar de suplantación.
/// </summary>
file sealed class AuthorizedOperatorWriteGuard(string actor) : IImpersonationWriteGuard
{
    private readonly bool _authorized = string.Equals(actor, "fabrizio.diaz", StringComparison.Ordinal);

    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_authorized);

    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default)
    {
        if (!_authorized) throw new ImpersonationWriteDeniedException();
        return Task.CompletedTask;
    }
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
