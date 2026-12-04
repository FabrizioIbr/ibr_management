using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class OfficialV2PlanningLedgerReaderTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 4);

    [Fact]
    public async Task Recupera_de_c4_la_bolsa_vencida_y_el_derecho_ac_vn_de_la_apertura()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.AddRange(
            Employee(7147, new DateOnly(2021, 2, 1)),
            Employee(6761, new DateOnly(2019, 2, 4)));

        db.VacationMovements.AddRange(
            OpeningAdjustment(7147, "2024-2025", VacationOpeningComponent.Derechos, 30m),
            OpeningAdjustment(7147, "2024-2025", VacationOpeningComponent.Goce, -29m),
            OpeningAdjustment(6761, "2024-2025", VacationOpeningComponent.Derechos, 4m),
            OpeningAdjustment(6761, "2024-2025", VacationOpeningComponent.Goce, -3m));

        db.LedgerFinales.AddRange(
            Ledger(7147, "2024-2025", VacationLedgerCategory.LegalesVencidas,
                earned: 30m, taken: 29m, pending: 1m, accumulated: 0m, maxUse: new DateOnly(2026, 1, 31)),
            Ledger(6761, "2024-2025", VacationLedgerCategory.LegalesVencidas,
                earned: 4m, taken: 3m, pending: 1m, accumulated: 1m, maxUse: new DateOnly(2026, 2, 3)));
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [7147, 6761], AsOf);

        var angel = Assert.Single(snapshot.Rows, row => row.EmployeeId == 7147);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, angel.BagType);
        Assert.Equal(1m, angel.PendingBalance);
        Assert.Equal(0m, angel.AccumulatedDays);

        var jenni = Assert.Single(snapshot.Rows, row => row.EmployeeId == 6761);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, jenni.BagType);
        Assert.Equal(1m, jenni.PendingBalance);
        Assert.Equal(1m, jenni.AccumulatedDays);

        var angelBags = VacationBagFifo.FromLedger([angel]);
        Assert.Equal(1m, angelBags.Vencida);
        Assert.Equal(0m, angelBags.Acumulada);
        Assert.Equal(0m, angelBags.Disponible);

        var jenniBags = VacationBagFifo.FromLedger([jenni]);
        Assert.Equal(0m, jenniBags.Vencida);
        Assert.Equal(1m, jenniBags.Acumulada);
        Assert.Equal(0m, jenniBags.Disponible);

        var angelBuckets = VacationPlanningDataSource.Classify(
            [LedgerRow(angel)], ExpiredDaysPolicy.Carry);
        Assert.Equal(0m, PlanningCents.ToDays(angelBuckets.LegalCurrentCents));
        Assert.Equal(1m, PlanningCents.ToDays(angelBuckets.LegalExpiredCents));

        var jenniBuckets = VacationPlanningDataSource.Classify(
            [LedgerRow(jenni)], ExpiredDaysPolicy.Carry);
        Assert.Equal(0m, PlanningCents.ToDays(jenniBuckets.LegalExpiredCents));
        Assert.Equal(1m, PlanningCents.ToDays(jenniBuckets.AcumuladasExpiredCents));
    }

    private static Employee Employee(int id, DateOnly hireDate) =>
        new()
        {
            EmployeeId = id,
            CompanyId = 2,
            FullName = $"Empleado {id}",
            Email = $"empleado{id}@ibr.test",
            HireDate = hireDate,
            Status = "Activo",
            LastSyncAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        };

    private static VacationMovement OpeningAdjustment(
        int employeeId,
        string period,
        string component,
        decimal days) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = period,
            Date = new DateOnly(2026, 11, 30),
            Days = days,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = component,
            OpeningRunId = 847,
            VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
            EarningPeriodId = period,
            PostingKey = $"Opening:847:{employeeId}:{period}:{component}",
            CreatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal earned,
        decimal taken,
        decimal pending,
        decimal accumulated,
        DateOnly maxUse) =>
        new()
        {
            EmployeeId = employeeId,
            Period = period,
            BagType = bagType,
            EarnedDays = earned,
            TakenDays = taken,
            AccumulatedDays = accumulated,
            PendingBalance = pending,
            MaxUseDate = maxUse,
            IsCurrent = true,
            OpeningRunId = 847,
            CalculatedAt = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
        };

    private static LedgerBalanceRow LedgerRow(VacationLedgerFinal row) =>
        new(row.BagType, row.PendingBalance, row.TruncatedDays, row.AccumulatedDays);
}
