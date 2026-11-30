using Ibr.Application.Vacations.Mpav;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations.Mpav;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// H4: invariantes del motor MPAV que antes requerían SQL Server real.
/// Ahora corren en SQLite: el índice filtrado se valida contra el modelo EF y
/// la concurrencia se valida con el gate por periodo + transacción serializable.
/// </summary>
public sealed class MpavSqlServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Indice_filtrado_de_bloques_vivos_existe_en_el_modelo()
    {
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;

        using var db = new IbrDbContext(options);
        var entity = db.Model.FindEntityType(typeof(MpavBlock));
        Assert.NotNull(entity);

        var index = entity!.GetIndexes()
            .Single(candidate => candidate.GetDatabaseName() == "UX_MPAV_Bloques_Vivos_Orden");

        Assert.True(index.IsUnique);
        Assert.Equal(new[] { "PeriodId", "Order" }, index.Properties.Select(property => property.Name).ToArray());
        Assert.Contains("State", index.GetFilter());
    }

    [Fact]
    public async Task Dos_cancelaciones_concurrentes_no_rompen_la_secuencia()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using (var seed = new IbrDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
            seed.Employees.Add(new Employee
            {
                EmployeeId = 1,
                CompanyId = 2,
                FullName = "Colaborador MPAV",
                Email = "mpav@example.test",
                Status = "activo",
                HireDate = new DateOnly(2020, 1, 1)
            });
            await seed.SaveChangesAsync();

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

        var service = new MpavService(new TestDbContextFactory(options), new FixedClock(Now));
        await using var db = new IbrDbContext(options);
        var periodId = await db.MpavPeriods.OrderByDescending(period => period.Id).Select(period => period.Id).FirstAsync();
        var blocks = await db.MpavBlocks.Where(block => block.PeriodId == periodId).ToListAsync();

        await Task.WhenAll(
            service.CancelBlockAsync(blocks[0].Id, null, "a", "concurrente"),
            service.CancelBlockAsync(blocks[1].Id, null, "a", "concurrente"));

        var live = await db.MpavBlocks
            .Where(block => block.PeriodId == periodId && block.State != MpavBlockState.Cancelled)
            .OrderBy(block => block.Order)
            .Select(block => block.Order)
            .ToListAsync();
        Assert.Equal(Enumerable.Range(1, live.Count).ToList(), live);
    }
}
