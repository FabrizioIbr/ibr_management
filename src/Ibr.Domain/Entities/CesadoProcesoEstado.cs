namespace Ibr.Domain.Entities;

/// <summary>Catálogo cerrado de estados del expediente y de sus verificaciones.</summary>
public static class CesadoProcesoEstado
{
    public const string Abierto = "Abierto";
    public const string EnVerificacion = "EnVerificacion";
    public const string Verificado = "Verificado";
    public const string Observado = "Observado";
    public const string Cerrado = "Cerrado";
    public const string Anulado = "Anulado";

    public static readonly IReadOnlyList<string> GeneralAll =
        [Abierto, EnVerificacion, Verificado, Observado, Cerrado, Anulado];

    public const string SinVerificar = "Sin verificar";
    public const string Confirmado = "Confirmado";
    public const string Discrepancia = "Discrepancia";
    public const string NoEncontrado = "No encontrado";

    public static readonly IReadOnlyList<string> VerificacionBukAll =
        [SinVerificar, Confirmado, Discrepancia, NoEncontrado];

    public const string ConActivos = "Con activos";
    public const string SinActivosConfirmados = "Sin activos confirmados";
    public const string SinEvidencia = "Sin evidencia";
    public const string EnDevolucion = "En devolucion";
    public const string Liberado = "Liberado";

    public static readonly IReadOnlyList<string> VerificacionActivosAll =
        [SinVerificar, ConActivos, SinActivosConfirmados, SinEvidencia, EnDevolucion, Discrepancia, Liberado];
}
