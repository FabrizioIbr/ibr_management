namespace Ibr.Domain.Entities;

/// <summary>Tipos de error que se guardan en <c>Auditoria_Discrepancias.TipoError</c>.</summary>
public static class AuditDiscrepancyType
{
    /// <summary>Buk reporta vencidas/compensadas, pero hay un convenio de acumulación.</summary>
    public const string VencidasAcumuladas = "VENCIDAS_ACUMULADAS";

    /// <summary>Buk compensó días que no tienen una compra local que los respalde.</summary>
    public const string CompensadasSinCompra = "COMPENSADAS_SIN_COMPRA";

    /// <summary>Hay una compra local que Buk no reflejó en el periodo.</summary>
    public const string CompraNoReflejada = "COMPRA_NO_REFLECTADA";

    /// <summary>La compra supera el máximo permitido de 15 días por periodo.</summary>
    public const string CompraExcedeLimite = "COMPRA_EXCEDE_LIMITE";

    /// <summary>El convenio acumula más días de los que realmente quedan en el periodo.</summary>
    public const string ConvenioExcedeSaldo = "CONVENIO_EXCEDE_SALDO";
}
