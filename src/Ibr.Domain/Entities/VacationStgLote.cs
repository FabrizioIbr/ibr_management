namespace Ibr.Domain.Entities;

/// <summary>
/// Cabecera del lote temporal del asistente de importación de Remuneraciones.
/// Mientras está en <c>Borrador</c> solo vive en staging; al publicarse pasa a <c>Publicado</c>.
/// Tabla <c>Vacaciones_StgLote</c>.
/// </summary>
public class VacationStgLote
{
    public int Id { get; set; }
    public DateOnly FechaCorte { get; set; }
    public string NombreArchivo { get; set; } = null!;
    /// <summary>SHA-256 (hex) del archivo subido, para detectar reenvíos idénticos.</summary>
    public string HashArchivo { get; set; } = null!;
    public string ImportadoPor { get; set; } = null!;
    /// <summary><c>Borrador</c> (paso 1) o <c>Publicado</c> (lote promovido al cierre del asistente).</summary>
    public string Estado { get; set; } = VacationStgLoteEstado.Borrador;
    /// <summary>Marca UTC en que se cargó el lote.</summary>
    public DateTime ImportadoEl { get; set; }
}

/// <summary>Valores de <c>Vacaciones_StgLote.Estado</c>.</summary>
public static class VacationStgLoteEstado
{
    public const string Borrador = "Borrador";
    public const string Publicado = "Publicado";
}
