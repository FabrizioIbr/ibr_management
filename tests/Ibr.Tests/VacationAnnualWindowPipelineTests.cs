using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// INC-05A: diagnóstico, simulación y confirmación deben resolver la misma ventana anual
/// (28/02–27/02 contra 01/03–29/02) y conservar la cantidad exacta de Buk.
/// </summary>
public sealed class VacationAnnualWindowPipelineTests : IAsyncLifetime
{
    private const int EmployeeId = 12670;
    private const string Link = "BUK:12670:2022-03-01";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private DbContextOptions<IbrDbContext> _options = null!;
    private VacationManagementService _service = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _connection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        _connection.CreateFunction("getdate", () => Now.UtcDateTime);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using (var db = new IbrDbContext(_options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            db.Employees.Add(new Employee
            {
                EmployeeId = EmployeeId,
                CompanyId = 2,
                FullName = "Milagros Gago",
                Email = "milagros@test.local",
                HireDate = new DateOnly(2022, 3, 1),
                Status = "activo",
            });
            db.VacationDefinitions.Add(new VacationDefinition
            {
                DefinitionId = 8,
                Code = "general",
                Name = "General",
                VacationTypeCode = "legales",
            });
            db.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = EmployeeId,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2023, 2, 28),
                PeriodEndDate = new DateOnly(2024, 2, 27),
                EarnedDays = 29.9167m,
                IsProportional = false,
                Compensated = false,
                SyncedAt = Now.UtcDateTime,
            });
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = EmployeeId,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2023-2024",
                EarningPeriodId = "2023-2024",
                VinculoLaboralId = Link,
                Date = new DateOnly(2023, 3, 1),
                Days = 30m,
                State = VacationMovementState.Vigente,
                PostingKey = "INC05A:devengo",
                CreatedAt = Now.UtcDateTime,
                CreatedBy = "test",
            });
            await db.SaveChangesAsync();
        }

        _service = new VacationManagementService(new TestDbContextFactory(_options),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Simulacion_y_confirmacion_resuelven_la_ventana_bisiesta_sin_redondear_earned_days()
    {
        var input = new VacationRightAdjustmentInput(
            EmployeeId,
            "2023-2024",
            29.9167m,
            Link,
            "2023-2024",
            "Buk earned_vacations 2023-2024",
            "Corrección de identidad contractual",
            "rrhh@test.local",
            string.Empty);

        var simulation = await _service.SimulateRightAdjustmentAsync(input);
        Assert.True(simulation.CanApply, simulation.Detail);
        Assert.Equal(29.9167m, simulation.TargetEarnedDays);
        Assert.Equal(30m, simulation.CurrentEarnedDays);

        var applied = await _service.ApplyRightAdjustmentAsync(
            input with { SimulationKey = simulation.SimulationKey });
        Assert.True(applied.Applied, applied.Message);
        Assert.True(applied.Verified, applied.Message);

        await using var verify = new IbrDbContext(_options);
        Assert.Equal(29.9167m, await verify.VacationMovements
            .Where(row => row.EmployeeId == EmployeeId
                          && row.Bag == VacationMovementBag.Legales
                          && row.Period == "2023-2024"
                          && row.State == VacationMovementState.Vigente)
            .SumAsync(row => row.Days));
    }
}
