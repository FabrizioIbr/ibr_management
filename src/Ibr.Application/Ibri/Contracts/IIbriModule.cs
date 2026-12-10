namespace Ibr.Application.Ibri.Contracts;

/// <summary>Aporta capacidades de un portal o area funcional al registro de Ibri.</summary>
public interface IIbriModule
{
    string Code { get; }

    IReadOnlyList<IbriCapability> Capabilities { get; }
}
