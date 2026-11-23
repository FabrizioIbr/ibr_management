using Ibr.Application.Auth;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Auth;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

/// <summary>
/// La renovación es un compare-and-swap en el log: dos peticiones simultáneas no pueden superar
/// el máximo de renovaciones ni ambas ganar la misma ventana.
/// </summary>
public sealed class ImpersonationRenewalConcurrencyTests
{
    [Fact]
    public async Task Two_concurrent_renewals_from_one_only_one_wins_and_the_cap_is_respected()
    {
        var connectionString = $"Data Source=file:ibr-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";

        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();

        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(connectionString)
            .Options;

        var now = new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

        await using (var setup = new IbrDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            setup.ImpersonationLogs.Add(new ImpersonationLog
            {
                AdminUserId = 1,
                ImpersonatedEmployeeId = 20,
                StartedAt = now.UtcDateTime,
                Renewals = 1
            });
            await setup.SaveChangesAsync();
        }

        var clock = new FixedClock(now.AddMinutes(59));
        var first = CreateService(options, clock);
        var second = CreateService(options, clock);

        var results = await Task.WhenAll(
            first.RenewAsync(1, 1, 20),
            second.RenewAsync(1, 1, 20));

        Assert.Equal(1, results.Count(result => result.Success));

        await using var verify = new IbrDbContext(options);
        var log = await verify.ImpersonationLogs.AsNoTracking().SingleAsync();
        Assert.Equal(2, log.Renewals);
    }

    private static ImpersonationService CreateService(
        DbContextOptions<IbrDbContext> options,
        TimeProvider clock)
    {
        var factory = new FileDbContextFactory(options);

        return new ImpersonationService(
            factory,
            new AppUserDirectory(factory),
            Options.Create(new SecurityOptions()),
            clock,
            NullLogger<ImpersonationService>.Instance);
    }

    private sealed class FileDbContextFactory(DbContextOptions<IbrDbContext> options)
        : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
    }
}
