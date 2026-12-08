using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationOfficialLedgerProjectionTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 6);

    [Fact]
    public async Task Conserva_la_trazabilidad_de_la_fila_vigente_al_proyectar()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        SqliteFunctions(connection);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(6887, new DateOnly(2021, 1, 1)));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 6887,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 5m,
            PendingBalance = 5m,
            IsCurrent = true,
            OpeningRunId = 847,
            VinculoLaboralId = "BUK:6887:2021-01-01",
            EarningPeriodId = "2024-2025",
            CalculatedAt = now,
        });
        db.VacationMovements.Add(Movement(6887, "2024-2025", 10m, 847));
        await db.SaveChangesAsync();

        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [6887], AsOf, new FixedClock(new DateTimeOffset(now)));

        var row = await db.LedgerFinales.AsNoTracking().SingleAsync(item =>
            item.EmployeeId == 6887
            && item.Period == "2024-2025"
            && item.BagType == VacationLedgerCategory.Legales
            && item.IsCurrent);
        Assert.Equal(847, row.OpeningRunId);
        Assert.Equal("BUK:6887:2021-01-01", row.VinculoLaboralId);
        Assert.Equal("2024-2025", row.EarningPeriodId);
        Assert.Equal(10m, row.PendingBalance);
    }

    [Fact]
    public async Task Propaga_vinculo_y_periodo_desde_el_movimiento_sin_inventar_apertura()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        SqliteFunctions(connection);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(7001, new DateOnly(2020, 5, 1)));
        db.VacationMovements.Add(Movement(7001, "2025-2026", 8m, openingRunId: null));
        await db.SaveChangesAsync();

        await VacationOfficialLedgerProjection.SynchronizeAsync(
            db, [7001], AsOf, new FixedClock(new DateTimeOffset(now)));

        var row = await db.LedgerFinales.AsNoTracking().SingleAsync(item =>
            item.EmployeeId == 7001
            && item.Period == "2025-2026"
            && item.BagType == VacationLedgerCategory.Legales
            && item.IsCurrent);
        Assert.Equal("BUK:7001:2020-05-01", row.VinculoLaboralId);
        Assert.Equal("2025-2026", row.EarningPeriodId);
        Assert.Null(row.OpeningRunId);
    }

    [Fact]
    public async Task Proyeccion_repetida_es_idempotente_y_no_archiva_periodos_ausentes()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        SqliteFunctions(connection);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(7002, new DateOnly(2020, 5, 1)));
        db.VacationMovements.Add(Movement(7002, "2025-2026", 8m, null));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 7002, Period = "2024-2025", BagType = VacationLedgerCategory.Legales,
            EarnedDays = 3m, PendingBalance = 3m, IsCurrent = true,
            VinculoLaboralId = "BUK:7002:2020-05-01", EarningPeriodId = "2024-2025", CalculatedAt = now,
        });
        await db.SaveChangesAsync();
        var clock = new FixedClock(new DateTimeOffset(now));

        var first = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [7002], AsOf, clock);
        var calculatedAt = await db.LedgerFinales.AsNoTracking().Where(row => row.EmployeeId == 7002
            && row.Period == "2025-2026").Select(row => row.CalculatedAt).SingleAsync();
        var second = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [7002], AsOf, clock);

        Assert.Equal(1, first.Inserted);
        Assert.Equal(1, second.Unchanged);
        Assert.Equal(0, second.Updated);
        Assert.True(await db.LedgerFinales.AsNoTracking().AnyAsync(row => row.EmployeeId == 7002
            && row.Period == "2024-2025" && row.IsCurrent));
        Assert.Equal(calculatedAt, await db.LedgerFinales.AsNoTracking().Where(row => row.EmployeeId == 7002
            && row.Period == "2025-2026").Select(row => row.CalculatedAt).SingleAsync());
    }

    [Fact]
    public async Task Dry_run_informa_diferencias_sin_persistir_ni_proponer_archivos()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        SqliteFunctions(connection);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(7003, new DateOnly(2020, 5, 1)));
        db.VacationMovements.Add(Movement(7003, "2025-2026", 8m, null));
        await db.SaveChangesAsync();

        var dryRun = await VacationOfficialLedgerProjection.DryRunAsync(
            db, AsOf, new FixedClock(new DateTimeOffset(now)));

        var difference = Assert.Single(dryRun.Differences);
        Assert.Equal("Insertar", difference.Status);
        Assert.Empty(dryRun.BlockedEmployees);
        Assert.Empty(await db.LedgerFinales.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Evidencia_de_baja_confianza_bloquea_escrituras_del_colaborador()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        SqliteFunctions(connection);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(Employee(7004, new DateOnly(2020, 5, 1)));
        db.VacationMovements.Add(Movement(7004, "2025-2026", 8m, null));
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 7004, Period = "2024-2025", BagType = VacationLedgerCategory.Legales,
            EarnedDays = 3m, PendingBalance = 3m, IsCurrent = true,
            VinculoLaboralId = "BUK:7004:2020-05-01", EarningPeriodId = "2024-2025",
            Confidence = VacationOpeningReviewPolicy.LowConfidence, CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            VacationOfficialLedgerProjection.SynchronizeAsync(
                db, [7004], AsOf, new FixedClock(new DateTimeOffset(now)), throwOnBlocked: true));

        Assert.Contains("EmployeeID 7004", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, await db.LedgerFinales.CountAsync(row => row.EmployeeId == 7004));
        Assert.True(await db.LedgerFinales.AnyAsync(row => row.EmployeeId == 7004
            && row.Period == "2024-2025" && row.IsCurrent && row.PendingBalance == 3m));
    }

    private static void SqliteFunctions(SqliteConnection connection)
    {
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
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
        };

    private static VacationMovement Movement(int employeeId, string period, decimal days, int? openingRunId) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Ajuste,
            Bag = VacationMovementBag.Legales,
            Period = period,
            Date = AsOf,
            Days = days,
            ReferenceType = openingRunId is null ? VacationMovementReference.Manual : VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            SourceSystem = openingRunId is null ? VacationMovementSource.Ibr : VacationMovementSource.Opening,
            SourceRecordKey = openingRunId is null ? "Manual" : VacationOpeningComponent.Derechos,
            OpeningRunId = openingRunId,
            VinculoLaboralId = $"BUK:{employeeId}:{(employeeId == 6887 ? "2021-01-01" : "2020-05-01")}",
            EarningPeriodId = period,
            PostingKey = $"Test:{employeeId}:{period}:{Guid.NewGuid():N}",
            CreatedAt = AsOf.ToDateTime(TimeOnly.MinValue),
        };
}
