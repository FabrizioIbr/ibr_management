using Ibr.Infrastructure;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Ibr.Tests;

public sealed class AzureSqlEfConnectivityTests
{
    [Fact]
    public async Task Ef_core_usa_access_token_callback_y_consulta_readonly()
    {
        if (Environment.GetEnvironmentVariable("IBR_RUN_AZURE_SQL_EF") != "1") return;

        var connectionString = Environment.GetEnvironmentVariable("IBR_AZURE_SQL_CONNECTION")
            ?? throw new InvalidOperationException("Falta IBR_AZURE_SQL_CONNECTION.");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                ["Database:UseAzureCliAccessToken"] = "true",
                ["Database:CommandTimeoutSeconds"] = "30"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(configuration, AppContext.BaseDirectory, useAzureCliAccessToken: true);
        await using var provider = services.BuildServiceProvider();

        var factory = provider.GetRequiredService<IDbContextFactory<IbrDbContext>>();
        await using var db = await factory.CreateDbContextAsync();

        var database = await db.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]").SingleAsync();
        var employees = await db.Employees.AsNoTracking().CountAsync();

        Assert.Equal("sqldb-ibrmanagement", database);
        Assert.Equal(1188, employees);
    }
}
