using System.Globalization;
using System.Text;
using System.Text.Json;
using Azure.Identity;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var options = Options.Parse(args);
if (options is null)
{
    Console.Error.WriteLine(
        "Uso: dotnet run --project tools/Ibr.VacationFractionationSimulation -- " +
        "[--out <carpeta>] [--as-of yyyy-MM-dd]");
    Console.Error.WriteLine(
        "Connection string: IBR_FRACTIONATION_CONNECTION o ConnectionStrings__Default.");
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable("IBR_FRACTIONATION_CONNECTION")
                       ?? Environment.GetEnvironmentVariable("ConnectionStrings__Default")
                       ?? throw new InvalidOperationException(
                           "Falta IBR_FRACTIONATION_CONNECTION o ConnectionStrings__Default.");

var connectionBuilder = new SqlConnectionStringBuilder(connectionString);
var environmentToken = Environment.GetEnvironmentVariable("IBR_SQL_ACCESS_TOKEN");
var useEnvironmentToken = !string.IsNullOrWhiteSpace(environmentToken);
var useCliToken = connectionBuilder.Authentication
    == SqlAuthenticationMethod.ActiveDirectoryDefault;
SqlConnection connection;
if (useEnvironmentToken)
{
    connectionBuilder.Remove("Authentication");
    connectionBuilder.Remove("User ID");
    connectionBuilder.Remove("Password");
    connectionBuilder.Remove("Integrated Security");
    connection = new SqlConnection(connectionBuilder.ConnectionString)
    {
        AccessToken = environmentToken!.Trim()
    };
}
else if (useCliToken)
{
    connectionBuilder.Remove("Authentication");
    connectionBuilder.Remove("User ID");
    connectionBuilder.Remove("Password");
    connectionBuilder.Remove("Integrated Security");
    connection = new SqlConnection(connectionBuilder.ConnectionString);
    var token = await new AzureCliCredential().GetTokenAsync(
        new Azure.Core.TokenRequestContext(["https://database.windows.net/.default"]));
    connection.AccessToken = token.Token;
}
else
{
    connection = new SqlConnection(connectionString);
}

var dbOptions = new DbContextOptionsBuilder<IbrDbContext>()
    .UseSqlServer(connection, sql => sql.CommandTimeout(120))
    .Options;
var factory = new SimpleDbContextFactory(dbOptions);
var clock = TimeProvider.System;
var asOf = options.AsOf ?? clock.PeruToday();
var outputDirectory = Path.GetFullPath(options.OutputDirectory);
Directory.CreateDirectory(outputDirectory);

await using var db = new IbrDbContext(dbOptions);
var employeeIds = await db.Employees
    .AsNoTracking()
    .Where(employee => employee.Status == "activo" && employee.CompanyId == 2)
    .Select(employee => employee.EmployeeId)
    .Distinct()
    .OrderBy(id => id)
    .ToArrayAsync();

var reader = new OfficialV2PlanningLedgerReader(clock);
var snapshot = await reader.LoadAsync(db, employeeIds, asOf);
var currentLedgerEvidence = await db.LedgerFinales.AsNoTracking()
    .Where(row => employeeIds.Contains(row.EmployeeId)
                  && row.IsCurrent
                  && (row.BagType == VacationLedgerCategory.Legales
                      || row.BagType == VacationLedgerCategory.LegalesVencidas))
    .ToListAsync();
var inventoryLedgers = VacationFractionationInventoryExport.MergeCurrentRows(snapshot.Rows, currentLedgerEvidence);
var policyService = new VacationFractionationPolicyService(factory, new ReadOnlyGuard(), clock);
var attributionReader = new VacationFractionationAttributionReader(factory);
var fractionation = new VacationFractionationService(
    factory, clock, new ExpiredDaysPolicyService(factory), policyService, attributionReader);
var diagnostics = await fractionation.BuildAsync(employeeIds, asOf);
var expiredPolicy = new ExpiredDaysPolicyService(factory).GetForMonth(YearMonth.Of(asOf));

var diagnosticResolution = VacationFractionationInventoryExport.ResolveDiagnosticIdentities(diagnostics);
var diagnosticByKey = diagnosticResolution.Diagnostics;

var rows = new List<VacationFractionationInventoryRow>();
foreach (var ledger in inventoryLedgers
             .OrderBy(row => row.EmployeeId)
             .ThenBy(row => row.VinculoLaboralId)
             .ThenBy(row => row.Period))
{
    var earning = string.IsNullOrWhiteSpace(ledger.EarningPeriodId) ? ledger.Period! : ledger.EarningPeriodId!;
    diagnosticByKey.TryGetValue(Key(ledger.EmployeeId, ledger.VinculoLaboralId, earning), out var diagnostic);

    var exceptionTypes = diagnostic?.Issues.Select(issue => issue.Type.ToString()).Distinct().ToList() ?? [];
    if (diagnostic is not null)
        exceptionTypes.AddRange(diagnostic.Issues
            .Where(issue => issue.Type == VacationFractionationIssueType.IdentityAmbiguous)
            .Select(issue => issue.Detail));
    if (diagnostic is null) exceptionTypes.Add("SinDiagnostico");

    var periodType = ClassifyPeriod(diagnostic, ledger, asOf, expiredPolicy);
    var policy = diagnostic?.Policy ?? VacationFractionationPolicy.ReviewRequired;
    var isExpiredLedger = string.Equals(ledger.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal);
    var diagnosticCanOffer = diagnostic is not null
                             && diagnostic.Policy != VacationFractionationPolicy.ReviewRequired
                             && !diagnostic.IsInAccrual
                             && !diagnostic.Issues.Any(issue => issue.Type is VacationFractionationIssueType.IdentityAmbiguous
                                 or VacationFractionationIssueType.NegativeBalance
                                 or VacationFractionationIssueType.ReservationConflict
                                 or VacationFractionationIssueType.InsufficientEvidence
                                 or VacationFractionationIssueType.PostAdoptionConflict);
    var currentAvailability = isExpiredLedger
        ? expiredPolicy == ExpiredDaysPolicy.Carry && diagnosticCanOffer
            ? Math.Max(0m, ledger.PendingBalance)
            : 0m
        : diagnostic?.AuthorizedAvailability ?? 0m;
    var isExpiredDate = ledger.ExpiredDays > 0m || ledger.MaxUseDate is { } useBy && useBy < asOf;
    var futureAvailability = isExpiredLedger || isExpiredDate
        ? expiredPolicy == ExpiredDaysPolicy.Freeze ? 0m : currentAvailability
        : ProjectedAvailability(diagnostic);
    var eligible = diagnostic is not null
                   && policy != VacationFractionationPolicy.ReviewRequired
                   && !diagnostic.IsInAccrual
                   && !isExpiredLedger
                   && !diagnostic.Issues.Any(issue => issue.Type == VacationFractionationIssueType.NegativeBalance)
                   && !string.Equals(periodType, "IdentidadAmbigua", StringComparison.Ordinal)
                   && !string.Equals(periodType, "EvidenciaInsuficiente", StringComparison.Ordinal);

    rows.Add(new VacationFractionationInventoryRow(
        ledger.EmployeeId,
        ledger.Id,
        ledger.VinculoLaboralId ?? string.Empty,
        earning,
        periodType,
        diagnostic?.NominalEntitlement ?? ledger.EarnedDays,
        diagnostic?.RecognizedEntitlement ?? ledger.EarnedDays,
        ledger.TruncatedDays,
        ledger.TakenDays,
        ledger.CompensatedDays,
        ledger.PendingBalance,
        policy.ToString(),
        diagnostic?.PolicyReason ?? "Sin diagnóstico",
        diagnostic?.Fixed7.Taken ?? 0m,
        diagnostic?.Fixed7.Pending ?? 0m,
        diagnostic?.Fixed8.Taken ?? 0m,
        diagnostic?.Fixed8.Pending ?? 0m,
        diagnostic?.Flexible.Taken ?? 0m,
        diagnostic?.Flexible.Pending ?? 0m,
        (diagnostic?.Fixed7.Reserved ?? 0m) + (diagnostic?.Fixed8.Reserved ?? 0m) + (diagnostic?.Flexible.Reserved ?? 0m),
        (diagnostic?.Fixed7.Planned ?? 0m) + (diagnostic?.Fixed8.Planned ?? 0m) + (diagnostic?.Flexible.Planned ?? 0m),
        currentAvailability,
        diagnostic?.DecimalResidue ?? 0m,
        string.Equals(periodType, "IdentidadAmbigua", StringComparison.Ordinal)
            ? VacationFractionationFunctionalState.IdentityAmbiguous.ToString()
            : isExpiredLedger || isExpiredDate
                ? VacationFractionationInventoryExport.GetExpiredState(expiredPolicy).ToString()
                : diagnostic?.FunctionalState.ToString() ?? "ReviewRequired",
        diagnostic?.IsPolicyPersisted == true ? policy.ToString() : string.Empty,
        diagnostic?.IsInAccrual == true && diagnostic.Policy == VacationFractionationPolicy.FixedFlexible7815
            ? VacationFractionationPolicy.FixedFlexible7815.ToString()
            : string.Empty,
        diagnostic?.ProjectedFixed7Pending ?? 0m,
        diagnostic?.ProjectedFixed8Pending ?? 0m,
        diagnostic?.ProjectedFlexiblePending ?? 0m,
        currentAvailability,
        futureAvailability,
        diagnostic?.EffectiveCommitments ?? 0m,
        diagnostic is { IsInAccrual: false } && diagnostic.AccountingPendingBalance <= 0.01m,
        string.Join("|", exceptionTypes),
        eligible));
}

var stamp = asOf.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
var csvPath = Path.Combine(outputDirectory, $"fraccionamiento-inventario-{stamp}.csv");
var jsonPath = Path.Combine(outputDirectory, $"fraccionamiento-resumen-{stamp}.json");
await File.WriteAllTextAsync(csvPath, VacationFractionationInventoryExport.BuildCsv(rows), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

var summary = new
{
    GeneradoEl = DateTimeOffset.UtcNow,
    AsOf = asOf,
    EmpleadosEvaluados = employeeIds.Length,
    Periodos = rows.Count,
    ElegiblesParaAdopcion = rows.Count(row => row.ElegibleParaAdopcion),
    CandidatosOperativos = rows.Count(row => row.ElegibleParaAdopcion && string.IsNullOrEmpty(row.PoliticaAdoptada)),
    SinAdopcionInmediata = rows.Count(row => !row.ElegibleParaAdopcion),
    Politicas = rows.GroupBy(row => string.IsNullOrEmpty(row.PoliticaAdoptada)
                                      ? row.PoliticaPropuesta
                                      : row.PoliticaAdoptada)
        .ToDictionary(group => group.Key, group => group.Count()),
    TiposPeriodo = rows.GroupBy(row => row.TipoPeriodo)
        .ToDictionary(group => group.Key, group => group.Count()),
    Excepciones = rows
        .SelectMany(row => row.Excepciones.Split('|', StringSplitOptions.RemoveEmptyEntries))
        .GroupBy(value => value)
        .ToDictionary(group => group.Key, group => group.Count()),
    ArchivoCsv = csvPath
};
await File.WriteAllTextAsync(jsonPath,
    JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));

Console.WriteLine($"OK. Períodos evaluados: {rows.Count}. Elegibles: {summary.ElegiblesParaAdopcion}.");
Console.WriteLine($"CSV: {csvPath}");
Console.WriteLine($"JSON: {jsonPath}");
return 0;

static string ClassifyPeriod(
    VacationFractionationDiagnostic? diagnostic,
    VacationLedgerFinal ledger,
    DateOnly asOf,
    ExpiredDaysPolicy expiredPolicy)
{
    if (diagnostic is null)
        return string.Equals(ledger.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal)
            ? VacationFractionationInventoryExport.GetExpiredState(expiredPolicy).ToString()
            : "SinDiagnostico";
    if (diagnostic.Issues.Any(issue => issue.Type == VacationFractionationIssueType.IdentityAmbiguous))
        return "IdentidadAmbigua";
    if (diagnostic.Issues.Any(issue => issue.Type == VacationFractionationIssueType.InsufficientEvidence))
        return "EvidenciaInsuficiente";
    if (diagnostic.Issues.Any(issue => issue.Type == VacationFractionationIssueType.PostAdoptionConflict))
        return "ConflictoPosterior";
    if (string.Equals(ledger.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal))
        return VacationFractionationInventoryExport.GetExpiredState(expiredPolicy).ToString();
    if (ledger.ExpiredDays > 0m || ledger.MaxUseDate is { } expiry && expiry < asOf)
        return VacationFractionationInventoryExport.GetExpiredState(expiredPolicy).ToString();
    if (diagnostic.IsInAccrual)
        return diagnostic.FunctionalState.ToString();
    if (diagnostic.Policy == VacationFractionationPolicy.CustomEntitlement)
        return "DerechoEspecial";
    return "Consolidado";
}

static decimal ProjectedAvailability(VacationFractionationDiagnostic? diagnostic)
{
    return diagnostic?.ProjectedAvailability ?? 0m;
}

static (int, string, string) Key(int employeeId, string? vinculo, string? earning) =>
    (employeeId,
        (vinculo ?? string.Empty).Trim().ToUpperInvariant(),
        (earning ?? string.Empty).Trim().ToUpperInvariant());

internal sealed record Options(string OutputDirectory, DateOnly? AsOf)
{
    public static Options? Parse(string[] args)
    {
        var output = "artifacts/fraccionamiento";
        DateOnly? asOf = null;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--out" when index + 1 < args.Length:
                    output = args[++index];
                    break;
                case "--as-of" when index + 1 < args.Length:
                    if (!DateOnly.TryParseExact(args[++index], "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    {
                        Console.Error.WriteLine("--as-of debe tener formato yyyy-MM-dd.");
                        return null;
                    }
                    asOf = parsed;
                    break;
                default:
                    return null;
            }
        }

        return new Options(output, asOf);
    }
}

internal sealed class SimpleDbContextFactory(DbContextOptions<IbrDbContext> options)
    : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);

    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}

internal sealed class ReadOnlyGuard : IImpersonationWriteGuard
{
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("La simulación es estrictamente de solo lectura."));
}
