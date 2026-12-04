using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ibr.Application.Vacations;

public static class VacationOpeningRules
{
    public const string Version = "ledger-v2-opening/2026-12-04";
}

public enum VacationOpeningLoteDecisionKind
{
    Create,
    Reuse,
    ReuseClosed,
    ConflictScope,
    ConflictContent,
}

public sealed record VacationOpeningLoteDecision(
    VacationOpeningLoteDecisionKind Kind,
    string? Reason = null);

/// <summary>
/// Identidad estable de una corrida de apertura y huella canónica de todo el contenido que
/// se pretende escribir en staging. Permite reintentos idempotentes y detecta contenido distinto.
/// </summary>
public static class VacationOpeningLoteIdentity
{
    public static string BuildScope(int openingRunId, DateOnly cutoffDate) =>
        BuildScope(openingRunId, cutoffDate, VacationOpeningRules.Version);

    public static string BuildScope(int openingRunId, DateOnly cutoffDate, string rulesVersion) =>
        string.Create(CultureInfo.InvariantCulture,
            $"OpeningRun:{openingRunId}|Cutoff:{cutoffDate:yyyy-MM-dd}|Rules:{rulesVersion}");

    public static VacationOpeningLoteDecision ResolveRun(
        string? existingScope,
        string? existingHuella,
        string expectedScope,
        string expectedContentHash,
        string? existingEstado)
    {
        if (string.IsNullOrWhiteSpace(existingScope))
            return new VacationOpeningLoteDecision(VacationOpeningLoteDecisionKind.Create);

        if (!string.Equals(existingScope, expectedScope, StringComparison.OrdinalIgnoreCase))
        {
            return new VacationOpeningLoteDecision(
                VacationOpeningLoteDecisionKind.ConflictScope,
                "El OpeningRunId ya identifica otro corte o versión de reglas.");
        }

        if (!string.Equals(existingHuella, expectedContentHash, StringComparison.OrdinalIgnoreCase))
        {
            return new VacationOpeningLoteDecision(
                VacationOpeningLoteDecisionKind.ConflictContent,
                "El OpeningRunId ya existe con una huella de contenido distinta.");
        }

        return new VacationOpeningLoteDecision(
            string.Equals(existingEstado, "Abierto", StringComparison.OrdinalIgnoreCase)
                ? VacationOpeningLoteDecisionKind.Reuse
                : VacationOpeningLoteDecisionKind.ReuseClosed);
    }

    public static string ComputeContentHash(VacationOpeningStagingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var builder = new StringBuilder();
        Line(builder, "content-format", "1");
        Line(builder, "supersede-opening-run", request.SupersedeOpeningRunId);

        foreach (var item in request.Items
                     .OrderBy(item => item.EmployeeId)
                     .ThenBy(item => item.VinculoLaboralId, StringComparer.Ordinal)
                     .ThenBy(item => item.Period, StringComparer.Ordinal)
                     .ThenBy(item => item.Bag, StringComparer.Ordinal)
                     .ThenBy(item => item.SourceHash, StringComparer.Ordinal))
        {
            Line(builder, "item-employee", item.EmployeeId);
            Line(builder, "item-vinculo", item.VinculoLaboralId);
            Line(builder, "item-period", item.Period);
            Line(builder, "item-bag", item.Bag);
            Line(builder, "item-confidence", item.Confidence);
            Line(builder, "item-status", item.Status);
            Line(builder, "item-derechos", Decimal(item.DerechosGenerados));
            Line(builder, "item-truncas", Decimal(item.TruncasGeneradas));
            Line(builder, "item-goce", Decimal(item.GoceEfectivo));
            Line(builder, "item-goce-macro", Decimal(item.GoceMacro));
            Line(builder, "item-goce-solicitudes", Decimal(item.GoceSolicitudes));
            Line(builder, "item-compensaciones", Decimal(item.Compensaciones));
            Line(builder, "item-reservas", Decimal(item.ReservasAprobadas));
            Line(builder, "item-neto", Decimal(item.Neto));
            Line(builder, "item-suspense", Decimal(item.Suspense));
            Line(builder, "item-source-hash", item.SourceHash);
            Line(builder, "item-review", item.RequiresReview);
            Line(builder, "item-suspense-flag", item.IsSuspense);
        }

        foreach (var assignment in (request.Assignments ?? [])
                     .OrderBy(item => item.EmployeeId)
                     .ThenBy(item => item.VacationId)
                     .ThenBy(item => item.Period, StringComparer.Ordinal)
                     .ThenBy(item => item.Bag, StringComparer.Ordinal))
        {
            Line(builder, "assignment-employee", assignment.EmployeeId);
            Line(builder, "assignment-vacation", assignment.VacationId);
            Line(builder, "assignment-vinculo", assignment.VinculoLaboralId);
            Line(builder, "assignment-period", assignment.Period);
            Line(builder, "assignment-bag", assignment.Bag);
            Line(builder, "assignment-days", Decimal(assignment.Days));
        }

        foreach (var convention in (request.Conventions ?? [])
                     .OrderBy(item => item.EmployeeId)
                     .ThenBy(item => item.Period, StringComparer.Ordinal)
                     .ThenBy(item => item.DocumentNumber, StringComparer.Ordinal))
        {
            Line(builder, "convention-employee", convention.EmployeeId);
            Line(builder, "convention-vinculo", convention.VinculoLaboralId);
            Line(builder, "convention-period", convention.Period);
            Line(builder, "convention-days", Decimal(convention.Days));
            Line(builder, "convention-document", convention.DocumentNumber);
            Line(builder, "convention-date", convention.DocumentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static string Decimal(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static void Line(StringBuilder builder, string name, object? value)
    {
        builder.Append(name);
        builder.Append('=');
        builder.Append(value ?? string.Empty);
        builder.Append('\n');
    }
}

/// <summary>
/// Distribuye los días de goce de una solicitud entre los períodos laborales que realmente
/// atraviesa la fecha. No imputa todo el consumo al período del <c>StartDate</c>.
/// </summary>
public static class VacationOpeningAssignmentDistributor
{
    public static IReadOnlyList<VacationOpeningStageAssignment> Distribute(
        int employeeId,
        int vacationId,
        DateOnly start,
        DateOnly end,
        decimal days,
        DateOnly hireDate,
        string vinculoLaboralId,
        string bag)
    {
        if (days <= 0m || end < start) return [];

        var dayCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var date = start; date <= end; date = date.AddDays(1))
        {
            var period = VacationPeriodResolver.Resolve(date, hireDate);
            if (period is null) continue;
            dayCounts[period.Label] = dayCounts.GetValueOrDefault(period.Label) + 1;
        }

        if (dayCounts.Count == 0) return [];

        var totalDays = dayCounts.Values.Sum();
        var ordered = dayCounts.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        var result = new List<VacationOpeningStageAssignment>(ordered.Count);
        var allocated = 0m;

        for (var index = 0; index < ordered.Count; index++)
        {
            var isLast = index == ordered.Count - 1;
            var portion = isLast
                ? days - allocated
                : Math.Round(days * ordered[index].Value / totalDays, 2, MidpointRounding.AwayFromZero);

            allocated += portion;
            if (portion <= 0m) continue;

            result.Add(new VacationOpeningStageAssignment(
                employeeId,
                vacationId,
                vinculoLaboralId,
                ordered[index].Key,
                bag,
                portion));
        }

        return result;
    }
}
