using Ibr.Application.Vacations.Mpav;
using Ibr.Application.Auth;
using Ibr.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ibr.Tests;

public sealed class MpavAdvisorDependencyInjectionTests
{
    [Fact]
    public async Task AddInfrastructure_resuelve_todas_las_dependencias_del_asesor_mpav()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Server=localhost;Database=IbrDiResolution;User Id=unused;Password=unused;TrustServerCertificate=True",
                ["Database:CommandTimeoutSeconds"] = "30"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddScoped<IImpersonationWriteGuard, TestWriteGuard>();
        services.AddInfrastructure(configuration, AppContext.BaseDirectory);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true
        });

        using var scope = provider.CreateScope();
        var advisor = scope.ServiceProvider.GetRequiredService<IMpavAdvisorService>();

        Assert.NotNull(advisor);
    }

    private sealed class TestWriteGuard : IImpersonationWriteGuard
    {
        public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
