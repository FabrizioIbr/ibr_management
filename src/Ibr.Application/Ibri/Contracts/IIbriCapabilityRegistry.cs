namespace Ibr.Application.Ibri.Contracts;

/// <summary>
/// Catalogo de capacidades de Ibri. Cada modulo registra sus funcionalidades y el asistente
/// consulta solo las que aplican al portal y a la identidad efectiva de la sesion.
/// </summary>
public interface IIbriCapabilityRegistry
{
    void Register(IIbriModule module);

    IReadOnlyList<IbriCapability> ForContext(IbriContext context);

    IbriCapability? Find(string capabilityId);
}
