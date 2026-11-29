using Ibr.Application.Vacations.Mpav;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Mpav;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// H4: pruebas que REQUIEREN SQL Server real. Están marcadas Skip para no correr en SQLite.
/// Para ejecutarlas:
///   setx MPAV_SQLSERVER_CONNECTION "Server=...;Database=...;..."
///   dotnet test --filter FullyQualifiedName~MpavSqlServerTests
/// </summary>
public sealed class MpavSqlServerTests
{
    private const string SkipReason =
        "Requiere SQL Server real. Definir MPAV_SQLSERVER_CONNECTION y quitar Skip.";

    [Fact(Skip = SkipReason)]
    public async Task Indice_filtrado_de_bloques_vivos_existe_en_sqlserver()
    {
        var options = SqlOptions();
        await using var db = new IbrDbContext(options);
        var count = await db.Database
            .SqlQueryRaw<int>("""
                SELECT COUNT(*) AS Value
                FROM sys.indexes
                WHERE name = N'UX_MPAV_Bloques_Vivos_Orden'
                  AND object_id = OBJECT_ID(N'dbo.MPAV_Bloques')
                """)
            .SingleAsync();
        Assert.Equal(1, count);
    }

    [Fact(Skip = SkipReason)]
    public async Task Dos_cancelaciones_concurrentes_no_rompen_la_secuencia_en_sqlserver()
    {
        var options = SqlOptions();
        await using (var seed = new IbrDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            var period = new MpavPeriod
            {
                EmployeeId = 1,
                PeriodLabel = $"H4-{Guid.NewGuid():N}",
                TotalCents = 3000,
                AccruedTodayCents = 3000,
                PeriodStartDate = new DateOnly(2026, 1, 1),
                MaxGoceDate = new DateOnly(2028, 12, 31),
                Mode = MpavPlanMode.Fraccionamiento
            };
            seed.MpavPeriods.Add(period);
            seed.MpavConfigs.Add(new MpavConfig { Id = 1, PermiteCancelarObligatorio = true });
            await seed.SaveChangesAsync();

            seed.MpavBlocks.AddRange(
                new MpavBlock { PeriodId = period.Id, Order = 1, DaysCents = 700, State = MpavBlockState.Planned },
                new MpavBlock { PeriodId = period.Id, Order = 2, DaysCents = 700, State = MpavBlockState.Planned });
            await seed.SaveChangesAsync();
        }

        var service = new MpavService(new TestDbContextFactory(options), TimeProvider.System);
        await using var db = new IbrDbContext(options);
        var periodId = await db.MpavPeriods.OrderByDescending(period => period.Id).Select(period => period.Id).FirstAsync();
        var blocks = await db.MpavBlocks.Where(block => block.PeriodId == periodId).ToListAsync();

        await Task.WhenAll(
            service.CancelBlockAsync(blocks[0].Id, null, "a", "concurrente"),
            service.CancelBlockAsync(blocks[1].Id, null, "b", "concurrente"));

        var live = await db.MpavBlocks
            .Where(block => block.PeriodId == periodId && block.State != MpavBlockState.Cancelled)
            .OrderBy(block => block.Order)
            .Select(block => block.Order)
            .ToListAsync();
        Assert.Equal(Enumerable.Range(1, live.Count).ToList(), live);
    }

    private static DbContextOptions<IbrDbContext> SqlOptions()
    {
        var connection = Environment.GetEnvironmentVariable("MPAV_SQLSERVER_CONNECTION")
            ?? throw new InvalidOperationException("Falta MPAV_SQLSERVER_CONNECTION.");
        return new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer(connection)
            .Options;
    }
}
