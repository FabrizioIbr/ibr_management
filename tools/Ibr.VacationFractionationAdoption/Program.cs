using System.Data;
using System.Text.Json;
using Azure.Identity;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var options = Options.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("Uso: dotnet run --project tools/Ibr.VacationFractionationAdoption -- --input candidatos.json --server <servidor> --database <nombre> --actor-email <correo> [--actor-id <id>] [--apply]");
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable("IBR_FRACTIONATION_CONNECTION")
                       ?? Environment.GetEnvironmentVariable("ConnectionStrings__Default")
                       ?? throw new InvalidOperationException("Falta IBR_FRACTIONATION_CONNECTION o ConnectionStrings__Default.");
var builder = new SqlConnectionStringBuilder(connectionString);
var expectedDatabase = builder.InitialCatalog;
if (string.IsNullOrWhiteSpace(expectedDatabase)
    || !AdoptionTarget.Matches(expectedDatabase, options.Database)
    || !AdoptionTarget.Matches(builder.DataSource, options.Server))
    throw new InvalidOperationException("El servidor o base configurados no coinciden con --server/--database.");

var environmentToken = Environment.GetEnvironmentVariable("IBR_SQL_ACCESS_TOKEN");
SqlConnection connection;
if (!string.IsNullOrWhiteSpace(environmentToken))
{
    builder.Remove("Authentication");
    builder.Remove("User ID");
    builder.Remove("Password");
    builder.Remove("Integrated Security");
    connection = new SqlConnection(builder.ConnectionString) { AccessToken = environmentToken.Trim() };
}
else if (builder.Authentication == SqlAuthenticationMethod.ActiveDirectoryDefault)
{
    builder.Remove("Authentication");
    builder.Remove("User ID");
    builder.Remove("Password");
    builder.Remove("Integrated Security");
    connection = new SqlConnection(builder.ConnectionString);
    var token = await new AzureCliCredential().GetTokenAsync(
        new Azure.Core.TokenRequestContext(["https://database.windows.net/.default"]));
    connection.AccessToken = token.Token;
}
else
{
    connection = new SqlConnection(connectionString);
}

var dbOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(connection).Options;
var factory = new SimpleDbContextFactory(dbOptions);
var clock = TimeProvider.System;
await using var db = new IbrDbContext(dbOptions);
await db.Database.OpenConnectionAsync();
var effectiveConnection = db.Database.GetDbConnection();
if (!AdoptionTarget.Matches(effectiveConnection.Database, options.Database)
    || !AdoptionTarget.Matches(effectiveConnection.DataSource, options.Server))
    throw new InvalidOperationException("La conexiÃ³n abierta no apunta a la base destino confirmada.");

var candidates = await JsonSerializer.DeserializeAsync<List<Candidate>>(
    File.OpenRead(options.Input), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
    ?? throw new InvalidDataException("El archivo debe contener una lista JSON de candidatos.");
var guard = new ExplicitApplyGuard(options.Apply, options.ActorEmployeeId, options.ActorEmail);
var policies = new VacationFractionationPolicyService(factory, guard, clock);
var fractionation = new VacationFractionationService(
    factory, clock, new ExpiredDaysPolicyService(factory), policies, new VacationFractionationAttributionReader(factory));
var results = new AdoptionRunResults();
var details = new List<object>();
var processed = 0;
foreach (var candidate in candidates)
{
    try
    {
        ValidateCandidate(candidate);
        var persisted = await policies.GetAsync(candidate.EmployeeId, candidate.VinculoLaboralId, candidate.EarningPeriodId);
        if (persisted is not null)
        {
            var existingOutcome = AdoptionExistingPolicy.Classify(persisted, candidate, options.ActorEmployeeId, options.ActorEmail);
            Add(existingOutcome, candidate, existingOutcome == AdoptionOutcome.YaAdoptado
                ? "La política existente coincide exactamente; no se modificó."
                : "Existe una política incompatible; se conserva sin cambios.");
            continue;
        }

        var diagnostic = (await fractionation.BuildAsync([candidate.EmployeeId], clock.PeruToday()))
            .FirstOrDefault(row => string.Equals(row.VinculoLaboralId, candidate.VinculoLaboralId.Trim(), StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(row.EarningPeriodId, candidate.EarningPeriodId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (diagnostic is null)
        {
            Add(AdoptionOutcome.Rechazado, candidate, "No existe un período diagnóstico con esa identidad laboral completa.");
            continue;
        }
        if (diagnostic.IsPolicyPersisted)
        {
            Add(AdoptionOutcome.Conflicto, candidate, "El diagnóstico indica política persistida pero no se encontró su fila.");
            continue;
        }
        if (!CanAdopt(diagnostic, candidate, out var rejection))
        {
            Add(AdoptionOutcome.Rechazado, candidate, rejection);
            continue;
        }
        if (!options.Apply)
        {
            Add(AdoptionOutcome.Simulado, candidate, "Revalidación aprobada; no se escribió nada.");
            continue;
        }

        var result = await policies.AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
            candidate.EmployeeId, candidate.VinculoLaboralId, candidate.EarningPeriodId, candidate.Policy,
            candidate.PolicyVersion, candidate.SpecialEntitlement, candidate.Reason, candidate.Origin,
            options.ActorEmployeeId, options.ActorEmail));
        Add(result.Status switch
        {
            VacationFractionationPolicyAdoptionStatus.Created => AdoptionOutcome.Insertado,
            VacationFractionationPolicyAdoptionStatus.AlreadyAdopted => AdoptionOutcome.YaAdoptado,
            _ => AdoptionOutcome.Conflicto
        }, candidate, result.Status.ToString());
    }
    catch (VacationFractionationAdoptionRejectedException exception)
    {
        Add(AdoptionOutcome.Rechazado, candidate, exception.Message);
    }
    catch (InvalidOperationException exception)
    {
        Add(AdoptionOutcome.Conflicto, candidate, exception.Message);
    }
    catch (ArgumentException exception)
    {
        Add(AdoptionOutcome.Rechazado, candidate, exception.Message);
    }
    catch (Exception exception)
    {
        Add(AdoptionOutcome.Error, candidate, exception.Message);
    }
}

Console.WriteLine(JsonSerializer.Serialize(new
{
    ServidorDestino = options.Server,
    BaseDestino = options.Database,
    Actor = new { options.ActorEmployeeId, options.ActorEmail },
    Modo = options.Apply ? "Aplicación explícita" : "Simulación",
    Resumen = results.Summary,
    Detalle = details
}, new JsonSerializerOptions { WriteIndented = true }));
return results.Summary.ExitCode;

void Add(AdoptionOutcome outcome, Candidate candidate, string message)
{
    results.Add(outcome);
    processed++;
    details.Add(new { candidate.EmployeeId, candidate.VinculoLaboralId, candidate.EarningPeriodId, Estado = outcome.ToString(), Mensaje = message });
    if (processed % 25 == 0) Console.Error.WriteLine($"Procesados {processed}/{candidates.Count} candidatos.");
}
static bool CanAdopt(VacationFractionationDiagnostic diagnostic, Candidate candidate, out string reason)
    => VacationFractionationAdoptionRules.CanAdopt(diagnostic, candidate.Policy, candidate.SpecialEntitlement, out reason);

static void ValidateCandidate(Candidate candidate)
{
    if (candidate.EmployeeId <= 0 || string.IsNullOrWhiteSpace(candidate.VinculoLaboralId)
        || string.IsNullOrWhiteSpace(candidate.EarningPeriodId) || string.IsNullOrWhiteSpace(candidate.Reason)
        || string.IsNullOrWhiteSpace(candidate.PolicyVersion) || !VacationFractionationPolicyOrigin.IsValid(candidate.Origin))
        throw new ArgumentException("Candidato incompleto: requiere ID, identidad, perÃ­odo, versiÃ³n, motivo y origen vÃ¡lido.");
}

internal sealed record Options(string Input, string Server, string Database, string ActorEmail, int? ActorEmployeeId, bool Apply)
{
    public static Options? Parse(string[] args)
    {
        string? input = null, server = null, database = null, email = null;
        int? actorId = null;
        var apply = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--input" when i + 1 < args.Length: input = args[++i]; break;
                case "--server" when i + 1 < args.Length: server = args[++i]; break;
                case "--database" when i + 1 < args.Length: database = args[++i]; break;
                case "--actor-email" when i + 1 < args.Length: email = args[++i]; break;
                case "--actor-id" when i + 1 < args.Length && int.TryParse(args[++i], out var id): actorId = id; break;
                case "--apply": apply = true; break;
                default: return null;
            }
        }
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database)
            || string.IsNullOrWhiteSpace(email) || (actorId is null && string.IsNullOrWhiteSpace(email))) return null;
        return new Options(Path.GetFullPath(input), server.Trim(), database.Trim(), email.Trim(), actorId, apply);
    }
}

internal sealed class SimpleDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
{
    public IbrDbContext CreateDbContext() => new(options);
    public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
}

internal sealed class ExplicitApplyGuard(bool apply, int? actorId, string actorEmail) : IImpersonationWriteGuard
{
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(apply);
    public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) =>
        apply && (actorId is > 0 || !string.IsNullOrWhiteSpace(actorEmail))
            ? Task.CompletedTask
            : Task.FromException(new InvalidOperationException("Se requiere --apply explÃ­cito y actor responsable."));
}


