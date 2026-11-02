using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Valida el mapeo de las tablas de integraciones contra DDL real (SQLite en memoria):
/// nombres de columna, defaults, unicidad y las relaciones.
/// </summary>
public sealed class IntegrationSchemaTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        // Defaults de SQL Server emulados en SQLite (como getdate() en las demás pruebas).
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Connection_endpoint_and_run_round_trip_with_their_defaults()
    {
        var connection = new IntegrationConnection
        {
            ConnectionName = "Buk Principal",
            Provider = "Buk",
            BaseUrl = "https://ibrlatam.buk.pe/api/v1/peru/",
            AuthHeaderName = "auth_token",
            // Solo el nombre de la clave: el token vive en User Secrets / Key Vault.
            SecretKey = "Buk:Token"
        };
        connection.Endpoints.Add(new IntegrationEndpoint { Code = "employees", Path = "employees/active" });
        _db.IntegrationConnections.Add(connection);
        await _db.SaveChangesAsync();

        var endpoint = await _db.IntegrationEndpoints.SingleAsync();
        Assert.Equal(connection.ConnectionId, endpoint.ConnectionId);
        Assert.True(endpoint.IsEnabled);
        Assert.True(endpoint.AllowManualRun);
        Assert.Equal(100, endpoint.PageSize);
        Assert.Equal("America/Lima", endpoint.TimeZoneId);
        Assert.Null(endpoint.CronExpression);   // sin cron = solo manual
        Assert.NotEqual(default, endpoint.CreatedAt);

        _db.IntegrationRuns.Add(new IntegrationRun
        {
            EndpointId = endpoint.EndpointId,
            TriggerType = IntegrationTrigger.Manual,
            Status = IntegrationRunStatus.Running
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var run = await _db.IntegrationRuns.Include(item => item.Endpoint).SingleAsync();
        Assert.Equal("employees", run.Endpoint.Code);
        Assert.Null(run.TriggeredByUserId);     // cron o sin usuario
        Assert.Equal(0, run.Fetched);
        Assert.NotEqual(default, run.StartedAt);
    }

    [Fact]
    public async Task Endpoint_code_is_unique_within_its_connection()
    {
        var first = new IntegrationConnection { ConnectionName = "Buk", Provider = "Buk", BaseUrl = "https://a.test", SecretKey = "Buk:Token" };
        var second = new IntegrationConnection { ConnectionName = "Buk QA", Provider = "Buk", BaseUrl = "https://b.test", SecretKey = "BukQa:Token" };
        _db.IntegrationConnections.AddRange(first, second);
        await _db.SaveChangesAsync();

        _db.IntegrationEndpoints.Add(new IntegrationEndpoint { ConnectionId = first.ConnectionId, Code = "employees", Path = "employees/active" });
        await _db.SaveChangesAsync();

        // El mismo Code en otra conexión sí se permite.
        _db.IntegrationEndpoints.Add(new IntegrationEndpoint { ConnectionId = second.ConnectionId, Code = "employees", Path = "employees/active" });
        await _db.SaveChangesAsync();

        // Repetirlo dentro de la misma conexión, no.
        _db.IntegrationEndpoints.Add(new IntegrationEndpoint { ConnectionId = first.ConnectionId, Code = "employees", Path = "employees/otro" });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Connection_name_is_unique()
    {
        _db.IntegrationConnections.Add(new IntegrationConnection { ConnectionName = "Buk", Provider = "Buk", BaseUrl = "https://a.test", SecretKey = "Buk:Token" });
        await _db.SaveChangesAsync();

        _db.IntegrationConnections.Add(new IntegrationConnection { ConnectionName = "Buk", Provider = "Buk", BaseUrl = "https://b.test", SecretKey = "Otro:Token" });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Run_status_outside_the_allowed_values_is_rejected()
    {
        var connection = new IntegrationConnection { ConnectionName = "Buk", Provider = "Buk", BaseUrl = "https://a.test", SecretKey = "Buk:Token" };
        connection.Endpoints.Add(new IntegrationEndpoint { Code = "employees", Path = "employees/active" });
        _db.IntegrationConnections.Add(connection);
        await _db.SaveChangesAsync();

        var endpointId = (await _db.IntegrationEndpoints.SingleAsync()).EndpointId;
        _db.IntegrationRuns.Add(new IntegrationRun
        {
            EndpointId = endpointId,
            TriggerType = IntegrationTrigger.Cron,
            Status = "Terminado"   // no está en el CHECK
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }
}
