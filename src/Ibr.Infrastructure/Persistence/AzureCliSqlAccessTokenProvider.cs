using Azure.Core;
using Azure.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Data.Common;

namespace Ibr.Infrastructure.Persistence;

/// <summary>
/// Proveedor único de tokens para Azure SQL en desarrollo local. Reutiliza una sola
/// instancia de <see cref="AzureCliCredential"/> y un solo callback para que SqlClient
/// mantenga el mismo pool de conexiones.
/// </summary>
internal sealed class AzureCliSqlAccessTokenProvider
{
    private static readonly TokenRequestContext SqlScope = new(["https://database.windows.net/.default"]);
    private static readonly TimeSpan TokenTimeout = TimeSpan.FromSeconds(30);
    private readonly AzureCliCredential credential;
    private readonly ILogger<AzureCliSqlAccessTokenProvider> logger;

    public AzureCliSqlAccessTokenProvider(ILogger<AzureCliSqlAccessTokenProvider> logger)
    {
        this.logger = logger;
        EnsureWritableAzureCliConfig(logger);
        credential = new AzureCliCredential();
        TokenCallback = GetTokenAsync;
    }

    public Func<SqlAuthenticationParameters, CancellationToken, Task<SqlAuthenticationToken>> TokenCallback { get; }

    private static void EnsureWritableAzureCliConfig(ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR"))) return;

        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azure");
        if (!Directory.Exists(source)) return;

        try
        {
            var target = Path.Combine(Path.GetTempPath(), "ibr-azure-cli");
            Directory.CreateDirectory(target);
            foreach (var file in new[] { "msal_token_cache.bin", "azureProfile.json", "msal_http_cache.bin" })
            {
                var origin = Path.Combine(source, file);
                if (File.Exists(origin)) File.Copy(origin, Path.Combine(target, file), overwrite: true);
            }

            Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", target);
            logger.LogDebug("Azure CLI usará el directorio temporal {Path}.", target);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "No se pudo preparar el directorio temporal de Azure CLI; se usará el predeterminado.");
        }
    }

    public async Task<SqlAuthenticationToken> GetTokenAsync(
        SqlAuthenticationParameters parameters,
        CancellationToken cancellationToken)
    {        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TokenTimeout);

        try
        {
            logger.LogDebug(
                "Adquiriendo token de Azure CLI para Azure SQL en {Server}/{Database}.",
                parameters.ServerName,
                parameters.DatabaseName);
            var token = await credential.GetTokenAsync(SqlScope, timeout.Token);
            logger.LogDebug("Token de Azure CLI adquirido para Azure SQL. Expira: {ExpiresOn}.", token.ExpiresOn);
            return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Azure CLI no entregó el token de Azure SQL dentro de {TimeoutSeconds} s.", TokenTimeout.TotalSeconds);
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "No se pudo adquirir el token de Azure CLI para Azure SQL.");
            throw;
        }
    }
}

/// <summary>
/// Asigna el callback de token antes de que EF abra la conexión física. La cadena ya no
/// contiene Authentication/Integrated Security cuando este interceptor está activo.
/// </summary>
internal sealed class AzureCliSqlAccessTokenInterceptor(
    AzureCliSqlAccessTokenProvider provider,
    ILogger<AzureCliSqlAccessTokenInterceptor> logger) : DbConnectionInterceptor
{
    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        Configure(connection);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        Configure(connection);
        return ValueTask.FromResult(result);
    }

    private void Configure(DbConnection connection)
    {
        if (connection is not SqlConnection sqlConnection) return;
        sqlConnection.AccessTokenCallback = provider.TokenCallback;
        logger.LogDebug(
            "Conexión SQL preparada con AccessTokenCallback de Azure CLI para {DataSource}/{Database}.",
            sqlConnection.DataSource,
            sqlConnection.Database);
    }
}
