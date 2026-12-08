using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationC4EvidenceIncorporationTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 4);

    [Fact]
    public async Task Incorpora_evidencia_exclusiva_de_C4_una_sola_vez_y_conserva_sus_datos()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 9001,
            CompanyId = 2,
            FullName = "Evidencia C4",
            Email = "evidencia@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9001,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31),
            MaxUseDate = new DateOnly(2027, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 20m,
            TruncatedDays = 2m,
            PendingBalance = 12m,
            Confidence = "Media",
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9001], AsOf, clock.UtcStamp());
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9001], AsOf, clock.UtcStamp());

        var evidence = await db.VacationMovements
            .Where(movement => movement.EmployeeId == 9001
                               && movement.PostingKey != null
                               && movement.PostingKey.StartsWith("C4Evidence:"))
            .ToListAsync();
        Assert.Equal(3, evidence.Count);
        Assert.Contains(evidence, movement => movement.Type == VacationMovementType.Devengo && movement.Days == 30m);
        Assert.Contains(evidence, movement => movement.Type == VacationMovementType.Ajuste
            && movement.Days == -20m
            && movement.SourceRecordKey == VacationOpeningComponent.Goce);
        Assert.Contains(evidence, movement => movement.Type == VacationMovementType.Truncas && movement.Days == 2m);
        Assert.All(evidence, movement =>
        {
            Assert.Equal("BUK:9001:2020-01-01", movement.VinculoLaboralId);
            Assert.Equal("Media", movement.Confidence);
            Assert.Equal(VacationMovementReference.Apertura, movement.ReferenceType);
        });

        var row = await db.LedgerFinales.SingleAsync(item =>
            item.EmployeeId == 9001
            && item.Period == "2024-2025"
            && item.BagType == VacationLedgerCategory.Legales
            && item.IsCurrent);
        Assert.Equal(30m, row.EarnedDays);
        Assert.Equal(20m, row.TakenDays);
        Assert.Equal(12m, row.PendingBalance);
        Assert.Equal(2m, row.TruncatedDays);
        Assert.Equal(new DateOnly(2027, 12, 31), row.MaxUseDate);
        Assert.Equal("Media", row.Confidence);
    }

    [Fact]
    public async Task Incorpora_truncas_de_cuenta_sin_saldo_sin_crear_derechos_artificiales()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 9002,
            CompanyId = 2,
            FullName = "Trunca sin saldo",
            Email = "trunca.sin.saldo@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9002,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31),
            MaxUseDate = new DateOnly(2027, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 2m,
            PendingBalance = 0m,
            Confidence = null,
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9002], AsOf, clock.UtcStamp());
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9002], AsOf, clock.UtcStamp());

        var evidence = await db.VacationMovements
            .Where(movement => movement.EmployeeId == 9002
                               && movement.PostingKey != null
                               && movement.PostingKey.StartsWith("C4Evidence:"))
            .ToListAsync();
        Assert.Equal(2, evidence.Count);
        Assert.Contains(evidence, movement => movement.Type == VacationMovementType.Truncas && movement.Days == 2m);
        Assert.Contains(evidence, movement => movement.Type == VacationMovementType.Ajuste && movement.Days == -2m);
        Assert.DoesNotContain(evidence, movement => movement.Type == VacationMovementType.Devengo);
        Assert.All(evidence, movement => Assert.Null(movement.Confidence));

        var row = await db.LedgerFinales.SingleAsync(item =>
            item.EmployeeId == 9002
            && item.Period == "2024-2025"
            && item.BagType == VacationLedgerCategory.Legales
            && item.IsCurrent);
        Assert.Equal(2m, row.TruncatedDays);
        Assert.Equal(0m, row.PendingBalance);
        Assert.Null(row.Confidence);
    }
    [Fact]
    public async Task No_incorpora_componentes_si_la_cuenta_ya_esta_representada_en_V2()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 9003,
            CompanyId = 2,
            FullName = "Cuenta ya representada",
            Email = "representada@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9003,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 10m,
            TakenDays = 10m,
            PendingBalance = 0m,
            IsCurrent = true,
            CalculatedAt = now,
        });
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = 9003,
                Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                Date = new DateOnly(2024, 1, 1),
                Days = 10m,
                State = VacationMovementState.Vigente,
                CreatedAt = now,
                VinculoLaboralId = "BUK:9003:2020-01-01",
                EarningPeriodId = "2024-2025",
                PostingKey = "Existing:9003:Devengo",
            },
            new VacationMovement
            {
                EmployeeId = 9003,
                Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales,
                Period = "2024-2025",
                Date = new DateOnly(2024, 2, 1),
                Days = -10m,
                State = VacationMovementState.Vigente,
                CreatedAt = now,
                VinculoLaboralId = "BUK:9003:2020-01-01",
                EarningPeriodId = "2024-2025",
                PostingKey = "Existing:9003:Goce",
            });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9003], AsOf, clock.UtcStamp());

        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 9003
            && movement.PostingKey != null
            && movement.PostingKey.StartsWith("C4Evidence:")));
    }
    [Fact]
    public async Task Ignora_filas_C4_no_vigentes_al_incorporar_evidencia()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.Employees.Add(new Employee
        {
            EmployeeId = 9004,
            CompanyId = 2,
            FullName = "Fila C4 no vigente",
            Email = "no.vigente@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9004,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 30m,
            PendingBalance = 0m,
            IsCurrent = false,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9004], AsOf, clock.UtcStamp());

        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 9004
            && movement.PostingKey != null
            && movement.PostingKey.StartsWith("C4Evidence:")));
    }

    // ---- Fase 3.3: períodos anuales irregulares generados por C4 ----

    private static async Task<(SqliteConnection Connection, IbrDbContext Db)> NewDbAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        connection.CreateFunction("getutcdate", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Companies.Add(new Company
            { CompanyId = 2, Name = "IBR", IsActive = true, CreatedAt = now, UpdatedAt = now });
        return (connection, db);
    }

    [Fact]
    public async Task No_incorpora_periodo_anual_invalido_y_conserva_truncas_legitimas()
    {
        var (connection, db) = await NewDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Employees.Add(new Employee
        {
            EmployeeId = 9101,
            CompanyId = 2,
            FullName = "Período irregular",
            Email = "irregular@ibr.test",
            HireDate = new DateOnly(2024, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = 9101,
                Period = "2026-2027",
                PeriodStartDate = new DateOnly(2026, 1, 1),
                PeriodEndDate = new DateOnly(2026, 12, 31),
                BagType = VacationLedgerCategory.Legales,
                TruncatedDays = 27.83m,
                PendingBalance = 27.83m,
                VinculoLaboralId = "BUK:9101:2024-01-01",
                IsCurrent = true,
                CalculatedAt = now,
            },
            new VacationLedgerFinal
            {
                EmployeeId = 9101,
                Period = "2026-2026",
                PeriodStartDate = new DateOnly(2026, 1, 1),
                PeriodEndDate = new DateOnly(2026, 12, 31),
                BagType = VacationLedgerCategory.Legales,
                TruncatedDays = 27.83m,
                PendingBalance = 0m,
                VinculoLaboralId = "BUK:9101:2024-01-01",
                IsCurrent = true,
                CalculatedAt = now,
            });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9101], AsOf, clock.UtcStamp());
        var afterFirst = await db.VacationMovements.CountAsync(movement => movement.EmployeeId == 9101);
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9101], AsOf, clock.UtcStamp());

        var movements = await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == 9101)
            .ToListAsync();

        Assert.Equal(afterFirst, movements.Count);
        Assert.DoesNotContain(movements, movement => movement.Period == "2026-2026");
        Assert.DoesNotContain(movements, movement => movement.Period == "2026-2026" && movement.Days < 0m);
        var truncas = Assert.Single(movements, movement => movement.Type == VacationMovementType.Truncas);
        Assert.Equal("2026-2027", truncas.Period);
        Assert.Equal(27.83m, truncas.Days);

        // Los saldos del Ledger no se alteran por incorporar evidencia.
        var legit = await db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 9101 && row.Period == "2026-2027");
        var irregular = await db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 9101 && row.Period == "2026-2026");
        Assert.Equal(27.83m, legit.PendingBalance);
        Assert.Equal(0m, irregular.PendingBalance);
    }

    [Fact]
    public async Task No_reincorpora_evidencia_invalida_aunque_sus_movimientos_esten_anulados()
    {
        var (connection, db) = await NewDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Employees.Add(new Employee
        {
            EmployeeId = 9102,
            CompanyId = 2,
            FullName = "Movimientos anulados",
            Email = "anulados@ibr.test",
            HireDate = new DateOnly(2024, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9102,
            Period = "2026-2026",
            PeriodStartDate = new DateOnly(2026, 1, 1),
            PeriodEndDate = new DateOnly(2026, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 27.83m,
            PendingBalance = 0m,
            VinculoLaboralId = "BUK:9102:2024-01-01",
            IsCurrent = true,
            CalculatedAt = now,
        });
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = 9102,
                Type = VacationMovementType.Truncas,
                Bag = VacationMovementBag.Truncas,
                Period = "2026-2026",
                Date = new DateOnly(2026, 12, 5),
                Days = 27.83m,
                State = VacationMovementState.Anulado,
                CreatedAt = now,
                PostingKey = "C4Evidence:9102:2026-2026:Legales:Truncas",
            },
            new VacationMovement
            {
                EmployeeId = 9102,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Legales,
                Period = "2026-2026",
                Date = new DateOnly(2026, 12, 5),
                Days = -27.83m,
                State = VacationMovementState.Anulado,
                CreatedAt = now,
                PostingKey = "C4Evidence:9102:2026-2026:Legales:Neto",
            });
        await db.SaveChangesAsync();
        var before = await db.VacationMovements.CountAsync(movement => movement.EmployeeId == 9102);

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9102], AsOf, clock.UtcStamp());

        Assert.Equal(before, await db.VacationMovements.CountAsync(movement => movement.EmployeeId == 9102));
        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 9102
            && movement.State == VacationMovementState.Vigente
            && movement.Period == "2026-2026"));
    }

    [Fact]
    public async Task Periodo_especial_valido_no_resulta_afectado()
    {
        var (connection, db) = await NewDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Employees.Add(new Employee
        {
            EmployeeId = 9103,
            CompanyId = 2,
            FullName = "Régimen especial",
            Email = "especial@ibr.test",
            HireDate = new DateOnly(2020, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9103,
            Period = "Especial-2026",
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 5m,
            PendingBalance = 5m,
            VinculoLaboralId = "BUK:9103:2020-01-01",
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9103], AsOf, clock.UtcStamp());

        var truncas = await db.VacationMovements.AsNoTracking()
            .SingleAsync(movement => movement.EmployeeId == 9103 && movement.Type == VacationMovementType.Truncas);
        Assert.Equal("Especial-2026", truncas.Period);
        Assert.Equal(5m, truncas.Days);
    }

    [Fact]
    public async Task Evidencia_sin_identidad_no_se_asigna_al_vinculo_actual()
    {
        var (connection, db) = await NewDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        const int employeeId = 9201;
        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId,
            CompanyId = 2,
            FullName = "Reingreso ambiguo",
            Email = "ambiguo@ibr.test",
            HireDate = new DateOnly(2026, 12, 2),
            Status = "activo",
        });
        db.EmployeePeriods.Add(new EmployeePeriod
        {
            PeriodId = 1,
            EmployeeId = employeeId,
            PreviousHireDate = new DateOnly(2026, 9, 9),
            TerminationDate = new DateOnly(2026, 11, 30),
            VinculoLaboralId = "BUK:9201:2026-09-09",
            CreadoEl = now,
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 1),
            PeriodEndDate = new DateOnly(2026, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 5m,
            PendingBalance = 5m,
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [employeeId], new DateOnly(2026, 12, 6), clock.UtcStamp());

        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == employeeId
            && movement.PostingKey != null
            && movement.PostingKey.StartsWith("C4Evidence:")));
    }

    [Fact]
    public async Task Evidencia_de_contratacion_anterior_se_asigna_a_su_propio_vinculo()
    {
        var (connection, db) = await NewDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        const int employeeId = 9202;
        const string oldVinculo = "BUK:9202:2026-09-09";
        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId,
            CompanyId = 2,
            FullName = "Reingreso histórico",
            Email = "historico@ibr.test",
            HireDate = new DateOnly(2026, 12, 2),
            Status = "activo",
        });
        db.EmployeePeriods.Add(new EmployeePeriod
        {
            PeriodId = 1,
            EmployeeId = employeeId,
            PreviousHireDate = new DateOnly(2026, 9, 9),
            TerminationDate = new DateOnly(2026, 11, 30),
            VinculoLaboralId = oldVinculo,
            CreadoEl = now,
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 9, 15),
            PeriodEndDate = new DateOnly(2027, 9, 8),
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 5m,
            PendingBalance = 5m,
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [employeeId], new DateOnly(2026, 12, 6), clock.UtcStamp());

        var truncas = await db.VacationMovements.AsNoTracking().SingleAsync(movement =>
            movement.EmployeeId == employeeId && movement.Type == VacationMovementType.Truncas);
        Assert.Equal(oldVinculo, truncas.VinculoLaboralId);
    }

    [Fact]
    public async Task Omite_evidencia_con_vinculo_de_otro_colaborador()
    {
        var (connection, db) = await NewDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        db.Employees.Add(new Employee
        {
            EmployeeId = 9104,
            CompanyId = 2,
            FullName = "Vínculo ajeno",
            Email = "vinculo.ajeno@ibr.test",
            HireDate = new DateOnly(2024, 1, 1),
            Status = "Activo",
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 9104,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 1),
            PeriodEndDate = new DateOnly(2026, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            TruncatedDays = 5m,
            PendingBalance = 5m,
            VinculoLaboralId = "BUK:9999:2024-01-01",
            IsCurrent = true,
            CalculatedAt = now,
        });
        await db.SaveChangesAsync();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        await VacationC4EvidenceIncorporation.EnsureAsync(db, [9104], AsOf, clock.UtcStamp());

        Assert.False(await db.VacationMovements.AnyAsync(movement =>
            movement.EmployeeId == 9104
            && movement.PostingKey != null
            && movement.PostingKey.StartsWith("C4Evidence:")));
    }
}