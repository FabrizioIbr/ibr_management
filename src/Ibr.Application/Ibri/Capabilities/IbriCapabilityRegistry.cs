using Ibr.Application.Ibri.Contracts;

namespace Ibr.Application.Ibri.Capabilities;

/// <summary>Registro en memoria, de solo lectura en tiempo de ejecucion, de las capacidades de Ibri.</summary>
public sealed class IbriCapabilityRegistry : IIbriCapabilityRegistry
{
    private readonly object _gate = new();
    private readonly List<IbriCapability> _capabilities = [];
    private volatile IReadOnlyList<IbriCapability> _snapshot = [];

    public void Register(IIbriModule module)
    {
        ArgumentNullException.ThrowIfNull(module);

        lock (_gate)
        {
            _capabilities.AddRange(module.Capabilities);
            _snapshot = _capabilities.ToArray();
        }
    }

    public IReadOnlyList<IbriCapability> ForContext(IbriContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return _snapshot
            .Where(capability => capability.AppliesTo(context.PortalCode))
            .Where(capability => HasRequiredRoles(capability, context.Roles))
            .Where(capability => !capability.RequiresSelectedEmployee || context.SelectedEmployeeId is not null)
            .ToArray();
    }

    public IbriCapability? Find(string capabilityId) =>
        _snapshot.FirstOrDefault(capability =>
            string.Equals(capability.Id, capabilityId, StringComparison.OrdinalIgnoreCase));

    private static bool HasRequiredRoles(IbriCapability capability, IReadOnlyList<string> roles)
    {
        if (capability.RequiredRoles.Count == 0) return true;

        return capability.RequiredRoles.All(required =>
            roles.Any(role => string.Equals(role, required, StringComparison.OrdinalIgnoreCase)));
    }
}
