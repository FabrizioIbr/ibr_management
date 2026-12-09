using System.Globalization;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.EntityFrameworkCore;

// Ejecutor controlado de regularizaciÃ³n de Ledger V2.
// Dry-run por defecto (solo lectura). El apply exige --apply --confirm APPLY.
// No sincroniza Buk, no reconstruye apertura, no toca MPAV ni fraccionamiento.

static string? GetOption(string[] argv, string name)
{
    var index = Array.FindIndex(argv, value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < argv.Length ? argv[index + 1] : null;
}

var argv = Environment.GetCommandLineArgs();
var employeeText = GetOption(argv, "--employee");
if (string.IsNullOrWhiteSpace(employeeText))
{
    Console.Error.WriteLine("Uso: --employee 16902[,17678,...] [--apply --confirm APPLY] [--connection <cs>]");
    return 2;
}

var ids = new List<int>();
foreach (var raw in employeeText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
{
    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
    {
        Console.Error.WriteLine($"EmployeeID invÃ¡lido: '{raw}'.");
        return 2;
    }
    ids.Add(id);
}

var apply = argv.Any(value => string.Equals(value, "--apply", StringComparison.OrdinalIgnoreCase));
var confirm = GetOption(argv, "--confirm");
if (apply && !string.Equals(confirm, "APPLY", StringComparison.Ordinal))
{
    Console.Error.WriteLine("El apply requiere autorizaciÃ³n explÃ­cita: --confirm APPLY");
    return 3;
}

var connection = GetOption(argv, "--connection")
                 ?? Environment.GetEnvironmentVariable("IBR_CONNECTION")
                 ?? Environment.GetEnvironmentVariable("ConnectionStrings__Default");
if (string.IsNullOrWhiteSpace(connection))
{
    Console.Error.WriteLine("Falta la cadena de conexiÃ³n (--connection o IBR_CONNECTION).");
    return 2;
}

var accessToken = Environment.GetEnvironmentVariable("IBR_SQL_ACCESS_TOKEN");
DbContextOptions<IbrDbContext> options;
if (!string.IsNullOrWhiteSpace(accessToken))
{
    var sqlConnection = new Microsoft.Data.SqlClient.SqlConnection(connection) { AccessToken = accessToken };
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
var service = new VacationLedgerRegularizationService(factory, TimeProvider.System);

void Print(string mode, VacationLedgerRegularizationService.Plan plan)
{
    Console.WriteLine($"== {mode} ==");
    Console.WriteLine("EmployeeID | Periodo | GanadasC3 | TruncasC3 | Reconocidas | TruncasDelta | Gozadas | GanadasPend | SaldoFuncional | SaldoC4 | Reservas | Adelantos | Compromisos | PlanesPend | DispNeta | Conf.orig | Conf.prop | FIFO(rep) | SinAtribucion | Revision");
    foreach (var item in plan.Employees)
    {
        Console.WriteLine(string.Join(" | ",
            item.EmployeeId, item.CurrentPeriod ?? "-",
            item.GanadasC3.ToString("0.0000"), item.TruncasC3.ToString("0.0000"),
            item.ReconocidasMovimientos.ToString("0.0000"), item.TruncasDelta.ToString("0.0000"),
            item.Gozadas.ToString("0.0000"), item.DerechoPendiente.ToString("0.0000"),
            item.SaldoFuncional.ToString("0.0000"), item.SaldoContable.ToString("0.0000"),
            item.ReservasAprobadas.ToString("0.0000"), item.Adelantos.ToString("0.0000"),
            item.CompromisosPendientes.ToString("0.0000"),
            item.DisponibilidadNeta.ToString("0.0000"),
            item.OriginalConfidence, item.ProposedConfidence, item.FifoReassignments,
            item.RequestsWithoutAttribution.Count == 0 ? "-" : string.Join(",", item.RequestsWithoutAttribution),
            item.Reason));
    }
    Console.WriteLine($"Total truncas delta: {plan.TotalTruncasDelta:0.0000}");
}

try
{
    var dryRun = await service.RunAsync(ids, apply: false);
    Print("DRY-RUN (solo lectura)", dryRun);

    if (!apply)
    {
        Console.WriteLine("Sin cambios. Para aplicar: --apply --confirm APPLY");
        return 0;
    }

    var applied = await service.RunAsync(ids, apply: true);
    Print("APPLY (transaccional por colaborador)", applied);
    Console.WriteLine("Aplicado. Reejecuta el dry-run para verificar TruncasDeltaâ‰ˆ0.");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Error: {exception.Message}");
    return 1;
}

internal sealed class SimpleFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);
    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}
