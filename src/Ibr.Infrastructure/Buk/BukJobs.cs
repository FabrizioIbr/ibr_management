using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using System.Text.Json;

namespace Ibr.Infrastructure.Buk;

/// <summary>Job del endpoint <c>employees</c> de Buk: áreas, cargos, empleados y usuarios nuevos.</summary>
internal sealed class BukEmployeesJob(IBukSyncService sync) : IIntegrationJob
{
    public const string JobCode = "employees";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await sync.SyncAsync(
            context.ConnectionId, context.IntegrationRunId, context.FlowRunId, cancellationToken);

        // Una corrida con el circuit breaker activado terminó OK, pero no aplicó la conciliación
        // completa: se publica en IntegrationRuns (Notes → ErrorMessage) sin cambiar el estado.
        var notes = new List<string>();
        if (result.MissingDeactivationSkipped)
        {
            notes.Add(
                "Circuit breaker: no se clasificaron los inexistentes en Buk porque más del 5 % de la nómina " +
                "activa faltó en employees/active. Revisa SyncBukLog antes de reintentar.");
        }

        if (result.DetectedInactive > 0)
        {
            notes.Add(
                $"Inactivos detectados por Buk: {result.DetectedInactive}. " +
                "Sin cese confirmado ni revocación de accesos; pendiente de revisión en Cese y Liquidación.");
        }

        if (result.ReplacedLinks > 0)
        {
            notes.Add($"Vínculos reemplazados conciliados por documento: {result.ReplacedLinks}.");
        }

        if (result.InexistentInBuk > 0)
        {
            notes.Add(
                $"Advertencia: {result.InexistentInBuk} colaborador(es) inexistente(s) en Buk. " +
                $"IDs: {result.InexistentInBukIds}. Requieren revisión humana.");
        }

        if (result.TechnicalErrors > 0)
        {
            notes.Add(
                $"Errores técnicos al verificar en Buk: {result.TechnicalErrors}. " +
                $"IDs: {result.TechnicalErrorIds}. No se inactivó a esos colaboradores.");
        }

        var summary = notes.Count == 0 ? null : string.Join(" ", notes);

        // Inserted/Updated granular queda pendiente: la bitácora SyncBukLog ya registra el detalle.
        return new IntegrationJobResult(
            Fetched: result.Areas + result.Cargos + result.EmployeesRead,
            Inserted: result.NewUsers,
            Updated: result.EmployeesSaved,
            Missing: result.EmployeesMissingPending + result.EmployeesDeactivated,
            Failed: result.TechnicalErrors,
            Notes: summary);
    }
}

/// <summary>
/// Job del endpoint <c>employees-history</c> de Buk: importa vínculos históricos SOLO para los
/// números de documento indicados (<c>GET employees?document_number=...</c>). Exige al menos un
/// documento; ya no trae los 6.000 cesados completos.
/// </summary>
internal sealed class BukEmployeesHistoryJob(IBukSyncService sync) : IIntegrationJob
{
    public const string JobCode = "employees-history";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var documents = NormalizeDocuments(context.DocumentNumbers);
        if (documents.Count == 0)
        {
            throw new InvalidOperationException(
                "El endpoint 'employees-history' exige al menos un número de documento. " +
                "Ejecútalo con { \"documentNumbers\": [\"12345678\"] }.");
        }

        const int maxDocuments = 500;
        if (documents.Count > maxDocuments)
        {
            throw new InvalidOperationException(
                $"El endpoint 'employees-history' admite hasta {maxDocuments} documentos por corrida; recibió {documents.Count}.");
        }

        var result = await sync.SyncHistoryByDocumentsAsync(context.ConnectionId, documents, cancellationToken);

        var notes = new List<string>();
        if (result.DetectedInactive > 0)
        {
            notes.Add(
                $"Inactivos detectados en el historial de Buk: {result.DetectedInactive}. " +
                "Sin cese confirmado ni revocación de accesos.");
        }

        if (result.RequestedDocumentsNotFound is { Count: > 0 } notFound)
        {
            notes.Add($"Documentos no encontrados en Buk: {string.Join(", ", notFound)}.");
        }

        return new IntegrationJobResult(
            Fetched: result.Areas + result.Cargos + result.EmployeesRead,
            Inserted: result.NewUsers,
            Updated: result.EmployeesSaved,
            Missing: result.EmployeesDeactivated,
            Notes: notes.Count == 0 ? null : string.Join(" ", notes));
    }

    private static List<string> NormalizeDocuments(IReadOnlyCollection<string>? documentNumbers) =>
        documentNumbers?
            .Select(document => new string(document.Where(char.IsLetterOrDigit).ToArray()))
            .Where(document => document.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList()
        ?? [];
}

/// <summary>Job del endpoint <c>vacations</c> de Buk: periodos y solicitudes de vacaciones.</summary>
internal sealed class BukVacationsJob(IVacationSyncService sync) : IIntegrationJob
{
    public const string JobCode = "vacations";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        // La conciliación de planes y el snapshot de indicadores NO se disparan aquí: el snapshot
        // corre por su propio cron (indicators-snapshot) para no solaparse con la sincronización.
        var result = await sync.SyncWithRunAsync(context.ConnectionId, context.IntegrationRunId, cancellationToken);

        // Los empleados que fallaron no abortan la corrida: viajan en Notes y quedan en la
        // bitácora (IntegrationRuns.ErrorMessage) para reintentarlos con «vacation-employee».
        var notes = new List<string>();
        if (result.OmittedByEligibility > 0)
        {
            notes.Add($"Omitidos por ingreso futuro: {result.OmittedByEligibility}. IDs: {result.OmittedIds}");
        }

        if (result.EmployeesFailed > 0)
        {
            notes.Add($"Fallos al procesar earned_vacations: {result.EmployeesFailed}. IDs: {result.EmployeeFailedIds}");
        }

        if (result.ProjectionBlocked > 0)
        {
            notes.Add($"Ledger V2 bloqueado por evidencia/identidad/confianza: {result.ProjectionBlocked}. IDs: {result.ProjectionBlockedIds}");
        }

        var classifiedFailures = result.EmployeesFailed + result.ProjectionBlocked;
        var unclassifiedFailures = Math.Max(0,
            result.Failed - result.RequestSyncFailures - result.PlanReconciliationFailures - classifiedFailures);
        if (unclassifiedFailures > 0)
        {
            notes.Add($"Incidencias vacacionales sin clasificar: {unclassifiedFailures}. IDs: {result.FailedIds}");
        }

        if (result.AmbiguousEmployees > 0)
        {
            notes.Add(
                $"Revisión requerida: {result.AmbiguousEmployees} colaboradores con {result.AmbiguousGroupsPreserved} grupos earned_vacations ambiguos " +
                $"({result.NewAmbiguousGroups} nuevos, {result.ChangedAmbiguousGroups} modificados); " +
                $"se preservó la evidencia y se actualizaron {result.IndependentGroupsUpdated} grupos independientes. " +
                $"IDs: {result.AmbiguousEmployeeIds}.");
        }

        if (result.EmptyFeedsWithHistory > 0)
        {
            notes.Add(
                $"Revisión requerida: {result.EmptyFeedsWithHistory} feeds earned_vacations vacíos con historial local; " +
                $"se conservó la evidencia previa. IDs: {result.EmptyFeedsWithHistoryIds}.");
        }

        if (result.EmptyValidFeeds > 0)
            notes.Add($"Feeds earned_vacations vacíos válidos sin historial: {result.EmptyValidFeeds}; sin cambios.");

        var onboardingTotal = result.OnboardingGenerated + result.OnboardingAlreadyIncorporated
                              + result.OnboardingWithoutValidEvidence + result.OnboardingPeriodMismatch
                              + result.OnboardingRequiresReview;
        if (onboardingTotal > 0)
        {
            var summary = $"Onboarding: generadas {result.OnboardingGenerated}, ya incorporados {result.OnboardingAlreadyIncorporated}, " +
                          $"sin evidencia {result.OnboardingWithoutValidEvidence}, incompatibilidad período {result.OnboardingPeriodMismatch}, " +
                          $"requieren revisión {result.OnboardingRequiresReview}, normalizados {result.OnboardingNormalized}.";
            if (!string.IsNullOrWhiteSpace(result.OnboardingNormalizedIds))
                summary += $" Normalizados IDs: {result.OnboardingNormalizedIds}.";
            if (!string.IsNullOrWhiteSpace(result.OnboardingPeriodMismatchIds))
                summary += $" Incompatibilidad período IDs: {result.OnboardingPeriodMismatchIds}.";
            if (!string.IsNullOrWhiteSpace(result.OnboardingRequiresReviewIds))
                summary += $" Revisión onboarding IDs: {result.OnboardingRequiresReviewIds}.";
            notes.Add(summary);
        }

        if (result.BalancesFailed > 0)
        {
            notes.Add($"Fallidos saldos Buk: {result.BalancesFailed}. IDs: {result.BalancesFailedIds}");
        }

        if (result.BalancesOmittedByEligibility > 0)
        {
            notes.Add(
                $"Saldos omitidos por ingreso futuro: {result.BalancesOmittedByEligibility}. " +
                $"IDs: {result.BalancesOmittedIds}");
        }

        if (result.RequestSyncFailures > 0)
            notes.Add("Falló la sincronización del feed de solicitudes Buk; revisa el detalle técnico de la corrida antes de reintentar.");

        if (result.PlanReconciliationFailures > 0)
            notes.Add("Falló la conciliación de planificación; revisa el detalle técnico de la corrida antes de reintentar.");

        notes.Add(
            $"Saldos Buk: {result.BalancesProcessed} procesados, {result.BalancesUpdated} actualizados, " +
            $"{result.BalancesSkipped} omitidos, {result.BalancesFailed} fallidos.");

        var uniqueFailedIds = ParseIds(result.FailedIds)
            .Concat(ParseIds(result.BalancesFailedIds))
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        if (uniqueFailedIds.Count > 0)
        {
            notes.Add($"Colaboradores únicos con incidencia: {uniqueFailedIds.Count}; identificadores en las categorías anteriores.");
        }

        var reviewIds = ParseIds(result.AmbiguousEmployeeIds)
            .Concat(ParseIds(result.EmptyFeedsWithHistoryIds))
            .Concat(ParseIds(result.OnboardingPeriodMismatchIds))
            .Concat(ParseIds(result.OnboardingRequiresReviewIds))
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        var issueCount = uniqueFailedIds.Concat(reviewIds).Distinct().Count()
                         + result.RequestSyncFailures
                         + result.PlanReconciliationFailures;

        return new IntegrationJobResult(
            Fetched: result.Periods + result.Requests,
            Updated: result.Periods + result.Requests + result.LedgerUpdated,
            Unchanged: Math.Max(0, result.EmployeesProcessed - result.EmployeesFailed),
            Missing: result.Missing,
            Failed: issueCount,
            Notes: string.Join(" ", notes));
    }

    private static IEnumerable<int> ParseIds(string? ids)
    {
        if (string.IsNullOrWhiteSpace(ids)) return [];

        return ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => int.TryParse(value, out var id) ? id : (int?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value);
    }
}

/// <summary>Job del endpoint <c>companies</c> de Buk: upsert de la tabla local <c>Companies</c>.</summary>
internal sealed class BukCompaniesJob(ICompanySyncService sync) : IIntegrationJob
{
    public const string JobCode = "companies";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await sync.SyncAsync(context.ConnectionId, cancellationToken);

        return new IntegrationJobResult(
            Fetched: result.Fetched,
            Inserted: result.Inserted,
            Updated: result.Updated,
            Unchanged: result.Unchanged);
    }
}

/// <summary>Job del endpoint <c>vacation-definitions</c>: catálogo de definiciones de vacaciones de Buk.</summary>
internal sealed class BukVacationDefinitionsJob(IVacationSyncService sync) : IIntegrationJob
{
    public const string JobCode = "vacation-definitions";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var count = await sync.SyncDefinitionsAsync(context.ConnectionId, cancellationToken);

        return new IntegrationJobResult(
            Fetched: count,
            Updated: count);
    }
}

/// <summary>
/// Job del endpoint <c>vacation-employee</c>: sincroniza las vacaciones de UN colaborador.
/// El Id de Buk del colaborador va en <c>IntegrationEndpoints.SettingsJson</c>, ej. <c>{"employeeId": 1234}</c>.
/// </summary>
internal sealed class BukVacationEmployeeJob(IVacationSyncService sync) : IIntegrationJob
{
    public const string JobCode = "vacation-employee";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var employeeId = context.EmployeeId is { } requestedEmployeeId
            ? requestedEmployeeId > 0
                ? requestedEmployeeId
                : throw new InvalidOperationException("El EmployeeID explícito de la ejecución debe ser mayor que 0.")
            : ReadEmployeeId(context.SettingsJson);
        var result = await sync.SyncEmployeeWithRunAsync(context.ConnectionId, employeeId, context.IntegrationRunId, cancellationToken);

        var notes = new List<string> { $"EmployeeID={employeeId}." };
        if (!string.IsNullOrWhiteSpace(result.OnboardingOutcome))
        {
            var onboardingDetail = string.IsNullOrWhiteSpace(result.OnboardingDetail)
                ? null
                : $" {result.OnboardingDetail}";
            notes.Add($"Onboarding: {result.OnboardingOutcome}.{onboardingDetail}");
        }
        if (result.AmbiguousEmployees > 0)
        {
            notes.Add(
                $"Revisión requerida: earned_vacations tiene {result.AmbiguousGroupsPreserved} grupos ambiguos " +
                $"({result.NewAmbiguousGroups} nuevos y " +
                $"{result.ChangedAmbiguousGroups} modificados); evidencia preservada y grupos independientes actualizados: " +
                $"{result.IndependentGroupsUpdated}.");
        }
        if (result.EmptyFeedsWithHistory > 0)
            notes.Add("Revisión requerida: feed earned_vacations vacío con historial local preservado.");
        if (result.EmptyValidFeeds > 0)
            notes.Add("Feed earned_vacations vacío válido sin historial; sin cambios.");

        if (result.BalancesFailed > 0)
            notes.Add($"Falló la lectura de saldo Buk para {result.BalancesFailed} colaborador(es).");

        return new IntegrationJobResult(
            Fetched: result.Periods + result.Requests,
            Updated: result.Periods + result.Requests + result.LedgerUpdated,
            Missing: result.Missing,
            Failed: result.BalancesFailed > 0
                    || result.AmbiguousEmployees > 0
                    || result.EmptyFeedsWithHistory > 0
                    || result.OnboardingPeriodMismatch > 0
                    || result.OnboardingRequiresReview > 0
                ? 1
                : 0,
            Notes: string.Join(" ", notes));
    }

    private static int ReadEmployeeId(string? settingsJson)
    {
        if (string.IsNullOrWhiteSpace(settingsJson))
        {
            throw new InvalidOperationException(
                "Falta el Id del colaborador: configura «Opciones del endpoint (JSON)» con {\"employeeId\": 1234}.");
        }

        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            if (document.RootElement.TryGetProperty("employeeId", out var value) && value.TryGetInt32(out var employeeId) && employeeId > 0)
            {
                return employeeId;
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "«Opciones del endpoint (JSON)» no es un JSON válido; usa {\"employeeId\": 1234}.", exception);
        }

        throw new InvalidOperationException(
            "«Opciones del endpoint (JSON)» debe traer un «employeeId» entero mayor que 0, ej. {\"employeeId\": 1234}.");
    }
}

/// <summary>
/// Consumidor Buk → Ledger V2. Se ejecuta después de la sync de solicitudes, pero permanece
/// inactivo para escrituras reales mientras <c>Vacations:BukLedger:Enabled</c> sea false.
/// </summary>
internal sealed class BukVacationLedgerJob(IVacationBukLedgerPostingService posting) : IIntegrationJob
{
    public const string JobCode = "vacation-ledger";

    public string Provider => IntegrationProvider.Buk;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await posting.ProcessAsync(cancellationToken: cancellationToken);
        var notes = result.Enabled
            ? $"Buk→Ledger: posted={result.Posted}, reversed={result.Reversed}, reserved={result.Reserved}, review={result.Review}, dryRun={result.DryRun}."
            : "Buk→Ledger V2 desactivado por configuración; no se escribió ningún asiento.";

        return new IntegrationJobResult(
            Fetched: result.Evaluated,
            Inserted: result.Posted,
            Updated: result.Reversed,
            Unchanged: result.Skipped,
            Failed: result.Review,
            Notes: notes);
    }
}
