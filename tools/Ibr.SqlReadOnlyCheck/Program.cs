using System.Diagnostics;
using Microsoft.Data.SqlClient;

var options = Options.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("Uso: dotnet run --project tools/Ibr.SqlReadOnlyCheck -- [--auth default|interactive|cli|token] [--user fabrizio.diaz@ibr.com.pe] [--server ...] [--database ...]");
    return 2;
}

var builder = new SqlConnectionStringBuilder
{
    DataSource = options.Server,
    InitialCatalog = options.Database,
    Encrypt = SqlConnectionEncryptOption.Mandatory,
    TrustServerCertificate = false,
    ConnectTimeout = 120,
    ApplicationName = "iBr SqlReadOnlyCheck"
};

if (!options.UseCliToken && !options.UseEnvironmentToken)
{
    builder.Authentication = options.Interactive
        ? SqlAuthenticationMethod.ActiveDirectoryInteractive
        : SqlAuthenticationMethod.ActiveDirectoryDefault;
}

if (options.Interactive && string.IsNullOrWhiteSpace(options.User))
{
    Console.Error.WriteLine("--user es obligatorio con --auth interactive.");
    return 2;
}

if (options.Interactive) builder.UserID = options.User;

var failures = new List<string>();

try
{
    await using var connection = new SqlConnection(builder.ConnectionString);
    if (options.UseCliToken) connection.AccessToken = await GetAzureCliTokenAsync();
    if (options.UseEnvironmentToken)
    {
        connection.AccessToken = Environment.GetEnvironmentVariable("IBR_SQL_ACCESS_TOKEN")
            ?? throw new InvalidOperationException("Falta la variable IBR_SQL_ACCESS_TOKEN.");
    }
    await connection.OpenAsync();
    Console.WriteLine("Conexión abierta. Ejecutando comprobaciones de solo lectura...");

    var identity = await QueryIdentityAsync(connection);
    Console.WriteLine($"Servidor: {identity.Server}");
    Console.WriteLine($"Base de datos: {identity.Database}");
    Console.WriteLine($"Login SQL: {identity.Login}");
    Console.WriteLine($"Login original: {identity.OriginalLogin}");

    var tables = await ScalarAsync(connection, "SELECT COUNT(*) FROM sys.tables;");
    var employees = await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.Empleados;");
    var cesados = await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.CesadoProceso;");
    Console.WriteLine($"Tablas: {tables} (esperado 58)");
    Console.WriteLine($"Empleados: {employees} (esperado 1188)");
    Console.WriteLine($"Expedientes de cese: {cesados} (esperado 1)");

    Check(tables == 58, "Cantidad de tablas distinta de 58.", failures);
    Check(employees == 1188, "Cantidad de empleados distinta de 1188.", failures);
    Check(cesados == 1, "Cantidad de expedientes de cese distinta de 1.", failures);

    foreach (var table in Expected.Tables)
    {
        var exists = await ScalarAsync(
            connection,
            "SELECT COUNT(*) FROM sys.tables WHERE name = @name;",
            ("@name", table));
        Check(exists == 1, $"Falta la tabla dbo.{table}.", failures);
    }

    foreach (var (table, columns) in Expected.Columns)
    {
        foreach (var column in columns)
        {
            var exists = await ScalarAsync(
                connection,
                "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(@table) AND name = @column;",
                ("@table", $"dbo.{table}"),
                ("@column", column));
            Check(exists == 1, $"Falta dbo.{table}.{column}.", failures);
        }
    }

    if (failures.Count == 0)
    {
        Console.WriteLine("RESULTADO: OK. Conectividad, conteos y objetos esperados de los scripts 70-77 existen.");
        return 0;
    }

    Console.WriteLine("RESULTADO: con diferencias.");
    foreach (var failure in failures) Console.WriteLine($"- {failure}");
    return 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"No se pudo completar la validación: {exception.GetType().Name}: {exception.Message}");
    return 3;
}

static async Task<(string Server, string Database, string Login, string OriginalLogin)> QueryIdentityAsync(SqlConnection connection)
{
    await using var command = new SqlCommand(
        "SELECT @@SERVERNAME, DB_NAME(), SUSER_SNAME(), ORIGINAL_LOGIN();", connection);
    await using var reader = await command.ExecuteReaderAsync();
    await reader.ReadAsync();
    return (
        reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
        reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
        reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
        reader.IsDBNull(3) ? string.Empty : reader.GetString(3));
}

static async Task<int> ScalarAsync(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
{
    await using var command = new SqlCommand(sql, connection);
    foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
    return Convert.ToInt32(await command.ExecuteScalarAsync() ?? 0);
}

static void Check(bool condition, string message, ICollection<string> failures)
{
    if (!condition) failures.Add(message);
}

static async Task<string> GetAzureCliTokenAsync()
{
    var azureCli = ResolveAzureCli();
    var tokenPath = Path.Combine(Path.GetTempPath(), $"ibr-sql-token-{Guid.NewGuid():N}.txt");
    var errorPath = tokenPath + ".err";
    var scriptPath = Path.Combine(Path.GetTempPath(), $"ibr-sql-token-{Guid.NewGuid():N}.cmd");
    try
    {
        await File.WriteAllTextAsync(scriptPath,
            $"@echo off\r\n\"{azureCli}\" account get-access-token --resource https://database.windows.net --query accessToken -o tsv > \"{tokenPath}\" 2> \"{errorPath}\"\r\n");

        var start = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"\"{scriptPath}\"\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("No se pudo iniciar Azure CLI.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            var error = File.Exists(errorPath) ? await File.ReadAllTextAsync(errorPath) : string.Empty;
            throw new InvalidOperationException($"Azure CLI no pudo entregar el token. {error.Trim()}");
        }

        var token = File.Exists(tokenPath) ? (await File.ReadAllTextAsync(tokenPath)).Trim() : string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Azure CLI devolvió un token vacío.");
        }

        return token;
    }
    finally
    {
        if (File.Exists(tokenPath)) File.Delete(tokenPath);
        if (File.Exists(errorPath)) File.Delete(errorPath);
        if (File.Exists(scriptPath)) File.Delete(scriptPath);
    }
}
static string ResolveAzureCli()
{
    var known = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "Microsoft SDKs", "Azure", "CLI2", "wbin", "az.cmd");
    if (File.Exists(known)) return known;

    var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
    foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
    {
        var candidate = Path.Combine(directory.Trim(), "az.cmd");
        if (File.Exists(candidate)) return candidate;
    }

    throw new FileNotFoundException("No se encontró Azure CLI (az.cmd). Agrega su carpeta al PATH.");
}

file static class Expected
{
    public static readonly string[] Tables =
[
    "ZohoKardex",
    "ZohoKardexDetalle",
    "ZohoKardexHistorial",
    "CesadoProcesoActivos",
    "CesadoProcesoHistorial",
    "PortalExternoAcceso",
    "PortalExternoConsultaLog"
];

    public static readonly Dictionary<string, string[]> Columns = new()
{
    ["CesadoProceso"] =
    [
        "FechaIngreso", "FechaCese", "CompanyID", "VinculoLaboralId", "MotivoCese", "ExpedienteClave",
        "DatosOrigenJson", "HashOrigen", "EstadoGeneral", "EstadoVerificacionBUK", "EstadoVerificacionActivos",
        "TieneActivoVerificado", "FechaVerificacionBUK", "FechaVerificacionActivos", "VerificadoBUKPor",
        "VerificadoActivosPor", "ObservacionVerificacion", "CreadoEl", "CreadoPor", "RowVersion",
        "FechaEnvioMacrosFinanzas"
    ],
    ["EmpleadoPeriodos"] =
    [
        "CompanyID", "CesadoProcesoID", "VinculoLaboralId", "MotivoCese", "CreadoEl"
    ],
    ["ZohoSyncEstado"] =
    [
        "CursorCampo", "CursorValor", "UltimoError"
    ],
    ["ZohoSyncLog"] =
    [
        "Documento", "CursorCampo"
    ],
    ["TrasladoActivos"] =
    [
        "SubtipoSolicitud", "TipoSolicitudSede", "EstadoRevision", "EstadoTI", "ConfirmacionTI", "CasoResuelto",
        "MotivoCambio", "MotivoDesestimiento", "SedeAsignacion", "ParaSerAsignadoEn", "CondicionActivo",
        "EquipoAEntregarORecoger", "OrigenTraslado", "DestinoTraslado", "BienATrasladar", "Cantidad",
        "ZohoKardexRecordId", "ZohoKardexID", "ZohoNumeroSolicitudRecordId", "ZohoControlActivoRecordId",
        "FechaHoraAtencion", "FechaHoraDesestimiento", "FechaRechazo", "FechaCargosATI", "FechaCargosAFinanzas",
        "FechaLiberacionFinanzas", "FechaCese", "FechaIngreso", "FechaReporteRemuneraciones",
        "FechaEnvioMacroRemuneraciones", "FechaPagoLiquidacion", "FechaVerificacionInventario",
        "FechaInicialVerificacionKardex", "VerificacionInicialKardex", "VerificacionInventario",
        "CoordinacionColaborador", "ZohoLastActivityTime", "HashOrigen"
    ],
    ["PortalExternoAcceso"] =
    [
        "CesadoProcesoID", "Estado", "RevocadoEl", "RevocadoPor", "MotivoRevocacion", "UltimoAccesoEl",
        "ConsumidoEl", "CorreoDestino", "CodigoExpiraEl", "CodigoEnviadoEl"
    ],
    ["PortalExternoConsultaLog"] =
    [
        "AccesoID", "CesadoProcesoID", "Ruta"
    ]
};

}

file sealed record Options(string Server, string Database, string? User, bool Interactive, bool UseCliToken, bool UseEnvironmentToken)
{
    public static Options? Parse(string[] args)
    {
        var server = "sql-ibrmanagement-prod.database.windows.net";
        var database = "sqldb-ibrmanagement";
        string? user = null;
        var interactive = false;
        var useCliToken = false;
        var useEnvironmentToken = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--server" when i + 1 < args.Length:
                    server = args[++i];
                    break;
                case "--database" when i + 1 < args.Length:
                    database = args[++i];
                    break;
                case "--user" when i + 1 < args.Length:
                    user = args[++i];
                    break;
                case "--auth" when i + 1 < args.Length:
                    var auth = args[++i];
                    interactive = string.Equals(auth, "interactive", StringComparison.OrdinalIgnoreCase);
                    useCliToken = string.Equals(auth, "cli", StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(auth, "azcli", StringComparison.OrdinalIgnoreCase);
                    useEnvironmentToken = string.Equals(auth, "token", StringComparison.OrdinalIgnoreCase);
                    break;
            }
        }

        return new Options(server, database, user, interactive, useCliToken, useEnvironmentToken);
    }
}
