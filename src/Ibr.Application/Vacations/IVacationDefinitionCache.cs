using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Caché de solo lectura del catálogo <c>Vacaciones_Definitions</c>. Devuelve copias
/// desacopladas para que ningún consumidor pueda alterar el valor cacheado.
/// </summary>
public interface IVacationDefinitionCache
{
    /// <summary>
    /// Definiciones indexadas por <c>DefinitionId</c>. En caso de fallo o deshabilitado,
    /// el llamador debe poder seguir leyendo directamente de la base.
    /// </summary>
    Task<IReadOnlyDictionary<int, VacationDefinition>> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Invalida la entrada tras confirmar una escritura de definiciones.</summary>
    void Invalidate();
}
