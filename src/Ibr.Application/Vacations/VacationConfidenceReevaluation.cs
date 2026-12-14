namespace Ibr.Application.Vacations;

/// <summary>
/// Reevalúa la confianza de Ledger V2 por período/vínculo usando evidencia actual (C3, solicitudes
/// y movimientos). No exige IND/macro cuando Buk sustenta los derechos. No escribe: es el criterio
/// de clasificación y la base del dry-run de regularización.
/// </summary>
public static class VacationConfidenceReevaluation
{
    public const string Alta = "Alta";
    public const string Media = "Media";
    public const string Baja = "Baja";

    public sealed record RequestEvidence(
        int VacationId,
        DateOnly Start,
        DateOnly End,
        decimal Days,
        decimal AttributedDays,
        string Status)
    {
        /// <summary>Indica si todas las asignaciones efectivas tienen vínculo y período contractual.</summary>
        public bool IdentityComplete { get; init; } = true;

        /// <summary>Distribución efectiva conservada por bolsa y período contractual.</summary>
        public IReadOnlyList<RequestAttributionSlice> AttributionSlices { get; init; } = [];
    }

    public sealed record RequestAttributionSlice(
        string Bag,
        string? Period,
        string? EarningPeriodId,
        string? VinculoLaboralId,
        decimal Days);

    public static class RequestAttributionStatus
    {
        public const string Completa = "Completa";
        public const string Insuficiente = "Insuficiente";
        public const string Excesiva = "Excesiva";
        public const string IdentidadIncompleta = "IdentidadIncompleta";
    }

    public sealed record RequestAttribution(
        int VacationId,
        decimal ExpectedDays,
        decimal AttributedDays,
        string Status,
        bool IdentityComplete);

    public sealed record Input(
        int EmployeeId,
        DateOnly Cutoff,
        string? VinculoLaboralId,
        string? Period,
        decimal? GanadasC3,
        decimal? TruncasC3,
        decimal? RecognizedTruncasMovements,
        decimal? GanadasC4,
        bool HasC3,
        IReadOnlyList<RequestEvidence> Requests,
        bool RealInconsistency = false,
        bool DuplicateIdentity = false,
        bool AttributionPending = false,
        bool AdelantoPending = false,
        string OriginalConfidence = Baja,
        string? OriginalReason = null)
    {
        public IReadOnlyList<RequestEvidence> SafeRequests => Requests ?? [];
    }

    public sealed record Result(
        int EmployeeId,
        string? VinculoLaboralId,
        string? Period,
        string OriginalConfidence,
        string? OriginalReason,
        string ProposedConfidence,
        string Reason,
        decimal GanadasC3,
        decimal TruncasC3,
        decimal Gozadas,
        decimal DerechoPendiente,
        decimal SaldoFuncional,
        decimal TruncasPendientes,
        IReadOnlyList<int> RequestsWithoutAttribution,
        bool RequiresManual)
    {
        public IReadOnlyList<RequestAttribution> RequestAttributions { get; init; } = [];
        public IReadOnlyList<int> RequestsWithCompleteAttribution { get; init; } = [];
        public IReadOnlyList<int> RequestsWithExcessiveAttribution { get; init; } = [];
        public IReadOnlyList<int> RequestsWithIncompleteIdentity { get; init; } = [];
    }

    private const decimal Tolerance = 0.005m;

    public static Result Evaluate(Input input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var requests = input.SafeRequests
            .Where(request => string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)
                              && request.Days > 0m)
            .ToList();

        var gozadas = Round(requests
            .Where(request => request.End <= input.Cutoff)
            .Sum(request => request.Days));
        var enCurso = requests.Where(request => request.Start <= input.Cutoff && request.End > input.Cutoff).ToList();
        var futuras = requests.Where(request => request.Start > input.Cutoff).ToList();

        var ganadas = Round(input.GanadasC3 ?? 0m);
        var truncas = Round(input.TruncasC3 ?? 0m);
        var reconocidas = Round(input.RecognizedTruncasMovements ?? 0m);

        var derechoPendiente = Round(ganadas - gozadas);
        var saldoFuncional = Round(ganadas + truncas - gozadas);
        var truncasPendientes = Round(truncas - reconocidas);

        var attributions = requests
            .Select(request => Classify(request, input.Cutoff))
            .ToList();
        var sinAtribucion = attributions
            .Where(row => row.Status == RequestAttributionStatus.Insuficiente)
            .Select(row => row.VacationId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        var excesivas = attributions
            .Where(row => row.Status == RequestAttributionStatus.Excesiva)
            .Select(row => row.VacationId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        var identidadIncompleta = attributions
            .Where(row => row.Status == RequestAttributionStatus.IdentidadIncompleta)
            .Select(row => row.VacationId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        var completas = attributions
            .Where(row => row.Status == RequestAttributionStatus.Completa)
            .Select(row => row.VacationId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        var derechosDifieren = input.GanadasC4 is { } ganadasC4
                               && Math.Abs(Round(ganadas - ganadasC4)) > Tolerance;

        string propuesta;
        string motivo;
        if (!input.HasC3 || ganadas <= 0m)
        {
            propuesta = Baja;
            motivo = "Sin evidencia C3 suficiente para sustentar los derechos.";
        }
        else if (input.RealInconsistency || input.DuplicateIdentity || derechosDifieren)
        {
            propuesta = Baja;
            motivo = input.DuplicateIdentity
                ? "Identidad contable duplicada/incompleta: inconsistencia demostrable."
                : derechosDifieren
                    ? $"Derechos C3 ({ganadas:0.####}) difieren de C4 ({input.GanadasC4:0.####}); requiere revisión."
                    : "Inconsistencia contable demostrable.";
        }
        else if (input.AttributionPending || input.AdelantoPending
                 || excesivas.Count > 0 || identidadIncompleta.Count > 0
                 || sinAtribucion.Count > 0 || enCurso.Count > 0 || futuras.Count > 0)
        {
            propuesta = Media;
            motivo = input.AdelantoPending
                ? "Derechos C3 sustentados; solicitud previa al aniversario: adelanto/regularización pendiente."
                : input.AttributionPending
                    ? "Derechos C3 sustentados; atribución histórica (macro) pendiente de confirmar sin duplicar goce."
                    : excesivas.Count > 0
                        ? "Derechos C3 sustentados; hay solicitudes con atribución superior a sus días exigibles."
                        : identidadIncompleta.Count > 0
                            ? "Derechos C3 sustentados; hay asignaciones con identidad laboral o período incompleto."
                            : sinAtribucion.Count > 0
                                ? "Derechos C3 sustentados; hay solicitudes con atribución efectiva insuficiente."
                                : "Derechos C3 sustentados; existen reservas futuras o solicitudes en curso.";
        }
        else
        {
            propuesta = Alta;
            motivo = "Derechos sustentados por C3, saldo conciliado y solicitudes atribuidas.";
        }

        var requiereManual = propuesta == Baja
                             || input.AdelantoPending
                             || input.AttributionPending
                             || excesivas.Count > 0
                             || identidadIncompleta.Count > 0
                             || sinAtribucion.Count > 0
                             || enCurso.Count > 0
                             || futuras.Count > 0;

        return new Result(
            input.EmployeeId,
            input.VinculoLaboralId,
            input.Period,
            input.OriginalConfidence,
            input.OriginalReason,
            propuesta,
            motivo,
            ganadas,
            truncas,
            gozadas,
            derechoPendiente,
            saldoFuncional,
            truncasPendientes,
            sinAtribucion,
            requiereManual)
        {
            RequestAttributions = attributions,
            RequestsWithCompleteAttribution = completas,
            RequestsWithExcessiveAttribution = excesivas,
            RequestsWithIncompleteIdentity = identidadIncompleta,
        };
    }

    /// <summary>Dry-run: evalúa un lote sin escribir.</summary>
    public static IReadOnlyList<Result> DryRun(IEnumerable<Input> inputs) =>
        (inputs ?? []).Select(Evaluate)
            .OrderBy(result => result.EmployeeId)
            .ToList();

    private static RequestAttribution Classify(RequestEvidence request, DateOnly cutoff)
    {
        var expected = ExpectedDays(request, cutoff);
        var status = !request.IdentityComplete
            ? RequestAttributionStatus.IdentidadIncompleta
            : request.AttributedDays + Tolerance < expected
                ? RequestAttributionStatus.Insuficiente
                : request.AttributedDays > expected + Tolerance
                    ? RequestAttributionStatus.Excesiva
                    : RequestAttributionStatus.Completa;
        return new RequestAttribution(
            request.VacationId,
            expected,
            Round(request.AttributedDays),
            status,
            request.IdentityComplete);
    }

    /// <summary>
    /// Días exigibles a la fecha de corte. Una solicitud completada exige todos sus días; una
    /// solicitud en curso exige la fracción proporcional ya transcurrida, igual que la semántica
    /// de goce progresivo usada por la sincronización. Una solicitud futura exige cero.
    /// </summary>
    private static decimal ExpectedDays(RequestEvidence request, DateOnly cutoff)
    {
        if (request.Start > cutoff) return 0m;
        if (request.End <= cutoff) return Round(request.Days);

        var total = request.End.DayNumber - request.Start.DayNumber + 1;
        if (total <= 0) return 0m;
        var elapsed = cutoff.DayNumber - request.Start.DayNumber + 1;
        return decimal.Round(request.Days * elapsed / total, 2, MidpointRounding.AwayFromZero);
    }
    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}
