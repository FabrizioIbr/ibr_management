using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Tests;

/// <summary>
/// El contrato de seguridad del resolutor: la BD dice qué clave leer, la configuración tiene el
/// valor, y ni los errores ni los diagnósticos revelan el valor.
/// </summary>
public sealed class ConnectionSecretResolverTests : IAsyncLifetime
{
    private const string BukToken = "token-de-buk-no-debe-filtrarse";
    private const string QaToken = "token-de-qa-distinto";

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private ConnectionSecretResolver _resolver = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.IntegrationConnections.AddRange(
            new IntegrationConnection
            {
                ConnectionId = 1, ConnectionName = "Buk Principal", Provider = IntegrationProvider.Buk,
                BaseUrl = "https://ibrlatam.buk.pe/api/v1/peru/", AuthHeaderName = "auth_token",
                AuthType = IntegrationAuthType.ApiKeyHeader, SecretKey = "Integrations:Buk:Main:Token",
                CreatedAt = DateTime.UtcNow
            },
            new IntegrationConnection
            {
                ConnectionId = 2, ConnectionName = "Buk QA", Provider = IntegrationProvider.Buk,
                BaseUrl = "https://qa.buk.pe/api/v1/peru/", AuthHeaderName = "auth_token",
                AuthType = IntegrationAuthType.ApiKeyHeader, SecretKey = "Integrations:Buk:Qa:Token",
                CreatedAt = DateTime.UtcNow
            },
            new IntegrationConnection
            {
                ConnectionId = 3, ConnectionName = "Gmail Soporte", Provider = IntegrationProvider.Gmail,
                BaseUrl = "https://gmail.googleapis.com/gmail/v1/", AuthType = IntegrationAuthType.OAuth2RefreshToken,
                SecretKey = "Integrations:Gmail:Soporte:Token", CreatedAt = DateTime.UtcNow
            },
            new IntegrationConnection
            {
                ConnectionId = 4, ConnectionName = "Sin secreto", Provider = "Otro",
                BaseUrl = "https://example.test/", AuthType = IntegrationAuthType.ApiKeyHeader,
                AuthHeaderName = "x-api-key", SecretKey = "Integrations:Otro:Main:Token",
                CreatedAt = DateTime.UtcNow
            });
        await _db.SaveChangesAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Integrations:Buk:Main:Token"] = BukToken,
                ["Integrations:Buk:Qa:Token"] = QaToken,
                ["Integrations:Gmail:Soporte:ClientId"] = "gmail-client-id",
                ["Integrations:Gmail:Soporte:RefreshToken"] = "gmail-refresh-token"
                // Integrations:Otro:Main:Token a propósito ausente.
            })
            .Build();

        _resolver = new ConnectionSecretResolver(new TestDbContextFactory(options), configuration);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Resolves_the_value_of_the_key_named_by_the_connection()
    {
        Assert.Equal(BukToken, await _resolver.GetRequiredAsync(1));
    }

    [Fact]
    public async Task Two_connections_of_the_same_provider_each_use_their_own_token()
    {
        var main = await _resolver.GetRequiredAsync(1);
        var qa = await _resolver.GetRequiredAsync(2);

        Assert.Equal(BukToken, main);
        Assert.Equal(QaToken, qa);
        Assert.NotEqual(main, qa);
    }

    [Fact]
    public async Task Missing_key_throws_naming_the_key_and_never_a_value()
    {
        var exception = await Assert.ThrowsAsync<MissingIntegrationSecretException>(() => _resolver.GetRequiredAsync(4));

        Assert.Equal("Integrations:Otro:Main:Token", exception.ConfigurationKey);
        Assert.Contains("Integrations:Otro:Main:Token", exception.Message, StringComparison.Ordinal);
        AssertNoSecrets(exception.ToString());
    }

    [Fact]
    public async Task Sibling_secrets_replace_the_last_segment_of_the_key()
    {
        // Integrations:Gmail:Soporte:Token + ClientId → Integrations:Gmail:Soporte:ClientId
        Assert.Equal("gmail-client-id", await _resolver.GetRequiredAsync(3, "ClientId"));
        Assert.Equal("gmail-refresh-token", await _resolver.GetRequiredAsync(3, "RefreshToken"));

        // ClientSecret no está configurado: el error nombra la clave hermana exacta.
        var exception = await Assert.ThrowsAsync<MissingIntegrationSecretException>(() => _resolver.GetRequiredAsync(3, "ClientSecret"));
        Assert.Equal("Integrations:Gmail:Soporte:ClientSecret", exception.ConfigurationKey);
    }

    [Fact]
    public async Task Status_reports_configuration_without_exposing_the_value()
    {
        var configured = await _resolver.GetStatusAsync(1);
        Assert.True(configured.IsConfigured);
        Assert.Equal("Integrations:Buk:Main:Token", configured.ConfigurationKey);
        AssertNoSecrets(configured.ToString());

        var missing = await _resolver.GetStatusAsync(4);
        Assert.False(missing.IsConfigured);
    }

    [Fact]
    public async Task All_statuses_cover_every_connection()
    {
        var statuses = await _resolver.GetAllStatusesAsync();

        Assert.Equal(4, statuses.Count);
        Assert.True(statuses[1].IsConfigured);
        Assert.True(statuses[2].IsConfigured);
        Assert.False(statuses[4].IsConfigured);
        AssertNoSecrets(string.Join(" ", statuses.Values.Select(status => status.ToString())));
    }

    [Fact]
    public async Task Find_returns_null_instead_of_throwing_when_the_key_is_absent()
    {
        Assert.Null(await _resolver.FindAsync(4));
        Assert.Equal(BukToken, await _resolver.FindAsync(1));
    }

    [Fact]
    public async Task Connection_without_secret_key_fails_pointing_to_the_admin_screen()
    {
        _db.IntegrationConnections.Add(new IntegrationConnection
        {
            ConnectionId = 9, ConnectionName = "Incompleta", Provider = "Otro", BaseUrl = "https://example.test/",
            AuthType = IntegrationAuthType.ApiKeyHeader, SecretKey = "   ", CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _resolver.GetRequiredAsync(9));

        Assert.Contains("clave de configuración", exception.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoSecrets(exception.ToString());
    }

    /// <summary>Ningún texto que salga del resolutor puede contener un valor de secreto.</summary>
    private static void AssertNoSecrets(string text)
    {
        Assert.DoesNotContain(BukToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain(QaToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain("gmail-refresh-token", text, StringComparison.Ordinal);
    }
}
