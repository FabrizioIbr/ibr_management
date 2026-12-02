namespace Ibr.Application.Integrations;

/// <summary>
/// Diagnóstico de una conexión. No incluye el token, ni parte de él, ni su longitud:
/// solo si la clave de configuración tiene valor y qué respondió el servidor.
/// </summary>
public sealed record ConnectionTestResult(
    bool SecretFound,
    int? HttpStatus,
    bool Ok,
    string Message);

/// <summary>Prueba que una conexión esté bien configurada y que el proveedor responda.</summary>
public interface IIntegrationConnectionTester
{
    Task<ConnectionTestResult> TestAsync(int connectionId, CancellationToken cancellationToken = default);
}
