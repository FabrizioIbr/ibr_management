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
        string Status);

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
        bool RequiresManual);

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

        var sinAtribucion = requests
            .Where(request => request.AttributedDays + Tolerance < request.Days)
            .Select(request => request.VacationId)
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
        else if (input.AttributionPending || input.AdelantoPending || sinAtribucion.Count > 0
                 || enCurso.Count > 0 || futuras.Count > 0)
        {
            propuesta = Media;
            motivo = input.AdelantoPending
                ? "Derechos C3 sustentados; solicitud previa al aniversario: adelanto/regularización pendiente."
                : input.AttributionPending
                    ? "Derechos C3 sustentados; atribución histórica (macro) pendiente de confirmar sin duplicar goce."
                    : sinAtribucion.Count > 0
                        ? "Derechos C3 sustentados; hay solicitudes con atribución incompleta."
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
            requiereManual);
    }

    /// <summary>Dry-run: evalúa un lote sin escribir.</summary>
    public static IReadOnlyList<Result> DryRun(IEnumerable<Input> inputs) =>
        (inputs ?? []).Select(Evaluate)
            .OrderBy(result => result.EmployeeId)
            .ToList();

    private static decimal Round(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}
