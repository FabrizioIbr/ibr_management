namespace Ibr.Application.Maestros;

/// <summary>Tipo de control que la UI usa para un campo.</summary>
public enum FieldKind
{
    Text,
    LongText,
    Email,
    Password,
    Integer,
    Decimal,
    Boolean,
    Date,
    DateTime,
    /// <summary>Lista fija de valores de texto (<see cref="FieldSchema.Options"/>).</summary>
    Choice,
    /// <summary>FK a otro catálogo: lista desplegable de una opción.</summary>
    Lookup,
    /// <summary>Relación N:N: selección múltiple.</summary>
    MultiLookup,
    /// <summary>Expresión cron (5 campos). Editor asistido con validación y vista de próximas ejecuciones.</summary>
    Cron,
    /// <summary>JSON de texto: editor con resaltado, validación en vivo y formateo.</summary>
    Json
}

/// <summary>
/// Describe un campo de un catálogo. Se genera a partir de la metadata de EF Core
/// (tipo, obligatoriedad, longitud, FK) más las etiquetas declaradas en el registro.
/// </summary>
public sealed record FieldSchema(
    string Name,
    string Label,
    FieldKind Kind,
    Type ValueType,
    bool Required = false,
    int? MaxLength = null,
    bool ShowInGrid = true,
    bool ShowInForm = true,
    bool IsKey = false,
    bool RequiredOnCreate = false,
    IReadOnlyList<string>? Options = null,
    /// <summary>Slug del catálogo referenciado cuando <see cref="Kind"/> es <see cref="FieldKind.Lookup"/>.</summary>
    string? ReferenceSlug = null,
    /// <summary>Subtítulo del campo en el modal de detalle (agrupa campos relacionados).</summary>
    string? Section = null,
    /// <summary>Ocultar el campo en el detalle cuando el registro está activo (ej. fecha de cese).</summary>
    bool HideWhenActive = false,
    /// <summary>Valor inicial del campo al crear un registro nuevo (listas de opción y textos).</summary>
    string? DefaultValue = null)
{
    /// <summary>Clave del texto legible de un Lookup/MultiLookup dentro del registro.</summary>
    public string DisplayKey => Kind is FieldKind.Lookup or FieldKind.MultiLookup ? TextKey(Name) : Name;

    /// <summary>Tipo con el que el grid ordena la columna.</summary>
    public Type DisplayType => Kind is FieldKind.Lookup or FieldKind.MultiLookup
        ? typeof(string)
        : ValueType.IsValueType && Nullable.GetUnderlyingType(ValueType) is null
            ? typeof(Nullable<>).MakeGenericType(ValueType)
            : ValueType;

    public static string TextKey(string name) => $"{name}__text";
}

/// <summary>Metadatos de un catálogo de Gestión Maestros.</summary>
public sealed record CatalogSchema(
    string Slug,
    string Label,
    string Singular,
    string Icon,
    string Group,
    string Description,
    string KeyField,
    string TitleLabel,
    string? StatusField,
    IReadOnlyList<FieldSchema> Fields,
    bool Feminine = false,
    bool CanDelete = true,
    /// <summary>Campo de texto cuyo valor agrupa el listado en secciones desplegables.</summary>
    string? GroupField = null,
    /// <summary>Orden de las secciones del agrupador (las que no aparezcan van después, en orden alfabético).</summary>
    IReadOnlyList<string>? GroupOrder = null,
    /// <summary>Etiqueta del grupo para registros sin valor en <see cref="GroupField"/>.</summary>
    string? GroupEmptyLabel = null,
    /// <summary>Texto del botón adicional de cada fila (tooltip). Requiere <see cref="RowLinkHref"/>.</summary>
    string? RowLinkText = null,
    /// <summary>Icono Material del botón adicional de fila.</summary>
    string? RowLinkIcon = null,
    /// <summary>Ruta del botón adicional; <c>{key}</c> se reemplaza por la clave del registro.</summary>
    string? RowLinkHref = null,
    /// <summary>Campo (su texto legible) que se muestra bajo el título en la columna principal del grid.</summary>
    string? SubtitleField = null,
    /// <summary>Texto de una acción adicional por fila que la página debe ofrecer (ej. "Ejecutar" en Endpoints).</summary>
    string? RowActionText = null,
    /// <summary>
    /// Campo que evalúa EXCLUSIVAMENTE la barra de búsqueda del listado. Cuando está definido,
    /// el buscador ignora el resto de columnas (ej. en Empleados solo se busca por el nombre
    /// del empleado, no por correo, área, cargo ni jefe).
    /// </summary>
    string? SearchField = null,
    /// <summary>Pinta cada <see cref="FieldSchema.Section"/> como una pestaña dentro del formulario popup.</summary>
    bool TabbedForm = false,
    /// <summary>
    /// Catálogo cuyo origen de verdad es un sistema externo (Buk). La UI oculta alta/edición/borrado
    /// y <c>IMaestrosService</c> rechaza escrituras administrativas; las integraciones siguen escribiendo
    /// directamente por el DbContext.
    /// </summary>
    bool SyncedFromBuk = false)
{
    /// <summary>Clave del texto principal (nombre legible) de cada registro.</summary>
    public const string TitleKey = "__title";

    public string Href => $"/admin/{Slug}";

    /// <summary>"Nuevo usuario" / "Nueva posición".</summary>
    public string NewText => $"{(Feminine ? "Nueva" : "Nuevo")} {Singular}";

    /// <summary>"Usuario creado" / "Posición creada".</summary>
    public string CreatedText => $"{char.ToUpperInvariant(Singular[0])}{Singular[1..]} {(Feminine ? "creada" : "creado")}";
}

/// <summary>Opción de un Lookup/MultiLookup. <paramref name="Secondary"/> permite mostrar un dato de apoyo (ej. correo corporativo).</summary>
public sealed record LookupOption(object Value, string Text, string? Secondary = null);

public sealed record SaveResult(bool Succeeded, string? Error = null)
{
    public static SaveResult Ok() => new(true);
    public static SaveResult Fail(string error) => new(false, error);
}
