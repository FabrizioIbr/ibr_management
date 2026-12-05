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

    [Fact]
    public async Task Reclasifica_tambien_el_goce_de_solicitud_publicado_por_la_apertura()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(6761, new DateOnly(2019, 2, 4)));

        var rights = OpeningAdjustment(6761, "2024-2025", VacationOpeningComponent.Derechos, 4m);
        var goce = new VacationMovement
        {
            EmployeeId = 6761,
            Type = VacationMovementType.Goce,
            Bag = null,
            Period = null,
            Date = new DateOnly(2026, 11, 30),
            Days = -3m,
            ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 9001,
            State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = VacationOpeningComponent.GoceSolicitud,
            OpeningRunId = 847,
            VinculoLaboralId = "BUK:6761:2020-01-01",
            PostingKey = "Opening847:Goce:9001",
            CreatedAt = now,
        };
        db.VacationMovements.AddRange(rights, goce);
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 9001,
            EmployeeId = 6761,
            StartDate = new DateOnly(2024, 7, 1),
            EndDate = new DateOnly(2024, 7, 3),
            CalendarDays = 3m,
            WorkingDays = 3m,
            Status = "approved",
            CreatedAt = now,
        });
        db.LedgerFinales.Add(Ledger(6761, "2024-2025", VacationLedgerCategory.LegalesVencidas,
            earned: 4m, taken: 3m, pending: 1m, accumulated: 1m, maxUse: new DateOnly(2026, 2, 3)));
        await db.SaveChangesAsync();

        db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = 9001,
            MovementId = goce.Id,
            Bag = VacationMovementBag.Legales,
            Period = "2024-2025",
            Days = 3m,
            VinculoLaboralId = "BUK:6761:2020-01-01",
            CreatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [6761], AsOf);

        var row = Assert.Single(snapshot.Rows, item => item.Period == "2024-2025");
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(4m, row.EarnedDays);
        Assert.Equal(3m, row.TakenDays);
        Assert.Equal(1m, row.AccumulatedDays);
        Assert.Equal(1m, row.PendingBalance);
    }

    [Fact]
    public async Task Proyecta_la_evidencia_C4_cuando_todavia_no_hay_movimientos_V2()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(6761, new DateOnly(2019, 2, 4)));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 6761,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 2, 4),
            PeriodEndDate = new DateOnly(2025, 2, 3),
            MaxUseDate = new DateOnly(2026, 2, 3),
            BagType = VacationLedgerCategory.LegalesVencidas,
            EarnedDays = 30m,
            TakenDays = 25m,
            TruncatedDays = 2m,
            AccumulatedDays = 3m,
            PendingBalance = 5m,
            Confidence = "Media",
            IsCurrent = false,
            OpeningRunId = 847,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var reader = new OfficialV2PlanningLedgerReader(TimeProvider.System);
        var snapshot = await reader.LoadAsync(db, [6761], AsOf);

        var row = Assert.Single(snapshot.Rows);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(new DateOnly(2024, 2, 4), row.PeriodStartDate);
        Assert.Equal(new DateOnly(2025, 2, 3), row.PeriodEndDate);
        Assert.Equal(new DateOnly(2026, 2, 3), row.MaxUseDate);
        Assert.Equal(30m, row.EarnedDays);
        Assert.Equal(25m, row.TakenDays);
        Assert.Equal(2m, row.TruncatedDays);
        Assert.Equal(3m, row.AccumulatedDays);
        Assert.Equal(5m, row.PendingBalance);
        Assert.Equal("Media", row.Confidence);
        Assert.True(row.IsCurrent);
        Assert.Empty(snapshot.BlockedEmployees);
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
