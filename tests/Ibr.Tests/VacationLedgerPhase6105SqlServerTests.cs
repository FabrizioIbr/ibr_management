using System.Text.RegularExpressions;
using Ibr.Application.Auth;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Correcciones 6.S.10.5 sobre SQL Server aislado: identidad de goce, reservas proyectadas y
/// disponibilidad de solicitudes en curso. Ninguna prueba usa SQLite ni fórmulas aisladas.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationLedgerPhase6105SqlServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 9);

    [SqlServerFact]
    public async Task Goce_que_consume_un_periodo_anterior_hereda_la_identidad_del_derecho()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        var factory = new Factory(database.Options);
        var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        await SeedEmployeeAsync(database.Options, 17109, "BUK:17109:2025-11-01");
        await SeedRightsAndRequestAsync(database.Options, 17109, "BUK:17109:2025-11-01", 37551,
            new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 6), 3m);

        await service.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
            17109, 37551, new DateOnly(2026, 12, 4), "BUK:17109:2025-11-01", "2026-2027",
            "Goce:6105:1", 3m,
            [new VacationAssignedGoceAllocation(VacationMovementBag.Legales, "2025-2026", 3m)]));

        await using (var db = new IbrDbContext(database.Options))
        {
            var goce = await db.VacationMovements.AsNoTracking().SingleAsync(row =>
                row.EmployeeId == 17109 && row.Type == VacationMovementType.Goce);
            Assert.Equal("2025-2026", goce.Period);
            Assert.Equal("2025-2026", goce.EarningPeriodId);
            var assignment = await db.VacationRequestAssignments.AsNoTracking().SingleAsync(row =>
                row.VacationId == 37551);
            Assert.Equal("2025-2026", assignment.Period);
            Assert.Equal("2025-2026", assignment.EarningPeriodId);
        }

        await using (var db = new IbrDbContext(database.Options))
        {
            var result = await VacationOfficialLedgerProjection.SynchronizeAsync(
                db, [17109], Today, clock);
            Assert.Empty(result.BlockedEmployees);
        }

        await using var verify = new IbrDbContext(database.Options);
        var row = await verify.LedgerFinales.AsNoTracking().SingleAsync(item =>
            item.EmployeeId == 17109 && item.Period == "2025-2026"
            && item.BagType == VacationLedgerCategory.Legales && item.IsCurrent);
        Assert.Equal(3m, row.TakenDays);
    }

    [SqlServerFact]
    public async Task Goce_de_varios_periodos_usa_movimiento_agrupado_y_el_proyector_lo_resuelve()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        var factory = new Factory(database.Options);
        var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        await SeedEmployeeAsync(database.Options, 17110, "BUK:17110:2025-11-01");
        await SeedRightsAndRequestAsync(database.Options, 17110, "BUK:17110:2025-11-01", 37552,
            new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 6), 3m, extraEarned: 30m);

        await service.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
            17110, 37552, new DateOnly(2026, 12, 4), "BUK:17110:2025-11-01", "2026-2027",
            "Goce:6105:2", 3m,
            [
                new VacationAssignedGoceAllocation(VacationMovementBag.Legales, "2025-2026", 2m),
                new VacationAssignedGoceAllocation(VacationMovementBag.Legales, "2026-2027", 1m),
            ]));

        await using (var db = new IbrDbContext(database.Options))
        {
            var goce = await db.VacationMovements.AsNoTracking().SingleAsync(row =>
                row.EmployeeId == 17110 && row.Type == VacationMovementType.Goce);
            Assert.Null(goce.Period);
            Assert.Null(goce.EarningPeriodId);
            var assignments = await db.VacationRequestAssignments.AsNoTracking()
                .Where(row => row.VacationId == 37552).OrderBy(row => row.Period).ToListAsync();
            Assert.Equal(2, assignments.Count);
            Assert.All(assignments, row => Assert.Equal(row.Period, row.EarningPeriodId));
        }

        await using (var db = new IbrDbContext(database.Options))
        {
            var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [17110], Today, clock);
            Assert.Empty(result.BlockedEmployees);
        }

        await using var verify = new IbrDbContext(database.Options);
        var rows = await verify.LedgerFinales.AsNoTracking()
            .Where(item => item.EmployeeId == 17110 && item.IsCurrent
                           && item.BagType == VacationLedgerCategory.Legales)
            .ToDictionaryAsync(item => item.Period, item => item.TakenDays);
        Assert.Equal(2m, rows["2025-2026"]);
        Assert.Equal(1m, rows["2026-2027"]);
    }

    [SqlServerFact]
    public async Task Reserva_futura_se_proyecta_en_C4_y_es_idempotente()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        await SeedEmployeeAsync(database.Options, 17559, "BUK:17559:2025-11-01");
        await SeedRequestAsync(database.Options, 17559, 37254,
            new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 21), 7m);

        await using (var db = new IbrDbContext(database.Options))
        {
            var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [17559], Today, clock);
            Assert.Empty(result.BlockedEmployees);
        }

        await using (var verify = new IbrDbContext(database.Options))
        {
            var rows = await verify.LedgerFinales.AsNoTracking()
                .Where(item => item.EmployeeId == 17559 && item.IsCurrent
                               && item.BagType == VacationLedgerCategory.Legales)
                .ToListAsync();
            Assert.Equal(7m, rows.Sum(item => item.ReservasAprobadas));
        }

        await using (var db = new IbrDbContext(database.Options))
            await VacationOfficialLedgerProjection.SynchronizeAsync(db, [17559], Today, clock);

        await using (var verify = new IbrDbContext(database.Options))
        {
            var rows = await verify.LedgerFinales.AsNoTracking()
                .Where(item => item.EmployeeId == 17559 && item.IsCurrent
                               && item.BagType == VacationLedgerCategory.Legales)
                .ToListAsync();
            Assert.Equal(7m, rows.Sum(item => item.ReservasAprobadas));
            Assert.Equal(0, await verify.VacationMovements.CountAsync(item =>
                item.EmployeeId == 17559 && item.Type == VacationMovementType.Goce));
        }
    }

    [SqlServerFact]
    public async Task Freeze_no_imputa_reservas_a_vencidas_congeladas()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        await SeedEmployeeAsync(database.Options, 17715, "BUK:17715:2025-11-01");
        await SeedVencidasMovementAsync(database.Options, 17715, "BUK:17715:2025-11-01");
        await using (var db = new IbrDbContext(database.Options))
        {
            db.IndicatorPolicies.Add(new IndicatorPolicyMonth
            {
                EffectiveFrom = new DateOnly(2026, 1, 1),
                Policy = IndicatorPolicyCode.Freeze,
                CreatedAt = Now.UtcDateTime,
            });
            await db.SaveChangesAsync();
        }
        await SeedRequestAsync(database.Options, 17715, 36530,
            new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 21), 7m);

        await using (var db = new IbrDbContext(database.Options))
        {
            var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [17715], Today, clock);
            Assert.Empty(result.BlockedEmployees);
        }

        await using var verify = new IbrDbContext(database.Options);
        var legales = await verify.LedgerFinales.AsNoTracking().SingleAsync(item =>
            item.EmployeeId == 17715 && item.Period == "2025-2026"
            && item.BagType == VacationLedgerCategory.Legales && item.IsCurrent);
        var vencidas = await verify.LedgerFinales.AsNoTracking().SingleAsync(item =>
            item.EmployeeId == 17715 && item.Period == "2025-2026"
            && item.BagType == VacationLedgerCategory.LegalesVencidas && item.IsCurrent);
        Assert.Equal(7m, legales.ReservasAprobadas);
        Assert.Equal(0m, vencidas.ReservasAprobadas);
        Assert.Equal(20m, vencidas.PendingBalance);
    }

    [SqlServerFact]
    public async Task Solicitud_en_curso_usa_goce_efectivo_y_reserva_restante_sin_doble_descuento()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        var factory = new Factory(database.Options);
        var movements = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        await SeedEmployeeAsync(database.Options, 17716, "BUK:17716:2025-11-01");
        await SeedPartialRightsAsync(database.Options, 17716, "BUK:17716:2025-11-01");
        await SeedRequestAsync(database.Options, 17716, 36531,
            new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 14), 8m);

        await movements.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(
            17716, 36531, new DateOnly(2026, 12, 7), "BUK:17716:2025-11-01", "2026-2027",
            "Goce:6105:3", 3m,
            [new VacationAssignedGoceAllocation(VacationMovementBag.Legales, "2025-2026", 3m)]));

        var plan = Assert.Single((await new VacationLedgerRegularizationService(factory, clock)
            .RunAsync([17716], apply: false)).Employees);
        Assert.Equal(29.34m, plan.SaldoContable);
        Assert.Equal(5m, plan.ReservasAprobadas);
        Assert.Equal(24.34m, plan.DisponibilidadNeta);
    }

    [SqlServerFact]
    public async Task Fallo_de_reproyeccion_revierte_goce_y_asignacion_y_no_reporta_exito()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        var factory = new Factory(database.Options);
        var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        const string vinculo = "BUK:17200:2025-11-01";
        await SeedEmployeeAsync(database.Options, 17200, vinculo);
        await SeedRequestAsync(database.Options, 17200, 37560,
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), 5m);
        await SeedRequestAsync(database.Options, 17200, 37561,
            new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 9), 2m);
        await SeedLegacyWrongGoceAsync(database.Options, 17200, 37560, 2m, vinculo);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegistrarGoceAsignadoAsync(
            new VacationAssignedGoceInput(
                17200, 37561, new DateOnly(2026, 12, 8), vinculo, "2026-2027", "Goce:fail:6105", 2m,
                [new VacationAssignedGoceAllocation(VacationMovementBag.Legales, "2025-2026", 2m)]),
            cancellationToken: default,
            requireProjection: true));

        await using var verify = new IbrDbContext(database.Options);
        Assert.False(await verify.VacationMovements.AnyAsync(row =>
            row.EmployeeId == 17200 && row.ReferenceId == 37561));
        Assert.False(await verify.VacationRequestAssignments.AnyAsync(row =>
            row.VacationId == 37561));
    }

    [SqlServerFact]
    public async Task Reparacion_de_identidad_anula_el_movimiento_incorrecto_y_reproyecta()
    {
        await using var database = await TempDatabase.CreateAsync();
        var clock = new FixedClock(Now);
        var factory = new Factory(database.Options);
        const string vinculo = "BUK:17720:2025-11-01";
        await SeedEmployeeAsync(database.Options, 17720, vinculo);
        await SeedRequestAsync(database.Options, 17720, 37562,
            new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 6), 3m);
        var legacyId = await SeedLegacyWrongGoceAsync(database.Options, 17720, 37562, 3m, vinculo);

        var regularization = new VacationLedgerRegularizationService(factory, clock);
        await regularization.ReasignarSolicitudAsync(37562, new VacationReassignmentInput(
            "Corrección de identidad contable", "tester", new DateOnly(2026, 12, 9),
            [new VacationReassignmentAllocationInput(VacationMovementBag.Legales, "2025-2026", 3m)]));

        await using var verify = new IbrDbContext(database.Options);
        Assert.Equal(VacationMovementState.Anulado,
            (await verify.VacationMovements.AsNoTracking().SingleAsync(row => row.Id == legacyId)).State);
        var active = await verify.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == 17720 && row.Type == VacationMovementType.Goce
                          && row.State == VacationMovementState.Vigente)
            .ToListAsync();
        var repaired = Assert.Single(active);
        Assert.Equal("2025-2026", repaired.Period);
        Assert.Equal("2025-2026", repaired.EarningPeriodId);
        var assignment = await verify.VacationRequestAssignments.AsNoTracking()
            .SingleAsync(row => row.VacationId == 37562
                                && row.Movement.State == VacationMovementState.Vigente);
        Assert.Equal("2025-2026", assignment.EarningPeriodId);
        Assert.Equal(3m, await verify.LedgerFinales.AsNoTracking()
            .Where(row => row.EmployeeId == 17720 && row.IsCurrent
                          && row.Period == "2025-2026" && row.BagType == VacationLedgerCategory.Legales)
            .SumAsync(row => row.TakenDays));
    }

    private static async Task<int> SeedLegacyWrongGoceAsync(
        DbContextOptions<IbrDbContext> options, int employeeId, int vacationId,
        decimal days, string vinculo)
    {
        await using var db = new IbrDbContext(options);
        var movement = Movement(employeeId, VacationMovementType.Goce,
            VacationMovementBag.Legales, "2025-2026", -days, vinculo);
        movement.EarningPeriodId = "2026-2027";
        movement.ReferenceType = VacationMovementReference.Solicitud;
        movement.ReferenceId = vacationId;
        movement.PostingKey = $"legacy:wrong:{vacationId}";
        db.VacationMovements.Add(movement);
        await db.SaveChangesAsync();
        db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = vacationId, MovementId = movement.Id,
            Bag = VacationMovementBag.Legales, Period = "2025-2026", Days = days,
            VinculoLaboralId = vinculo, EarningPeriodId = "2025-2026",
            CreatedAt = Now.UtcDateTime,
        });
        await db.SaveChangesAsync();
        return movement.Id;
    }

    private static async Task SeedEmployeeAsync(DbContextOptions<IbrDbContext> options, int employeeId, string vinculo)
    {
        await using var db = new IbrDbContext(options);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = employeeId, CompanyId = 2, FullName = $"Emp {employeeId}",
            Email = $"{employeeId}@example.test", Status = "activo",
            HireDate = new DateOnly(2025, 11, 1),
        });
        db.LedgerFinales.AddRange(
            Ledger(employeeId, "2025-2026", VacationLedgerCategory.Legales, 30m, vinculo),
            Ledger(employeeId, "2026-2027", VacationLedgerCategory.Legales, 5m, vinculo),
            Ledger(employeeId, "2025-2026", VacationLedgerCategory.LegalesVencidas, 20m, vinculo));
        db.VacationMovements.AddRange(
            Movement(employeeId, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m, vinculo),
            Movement(employeeId, VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 5m, vinculo));
        await db.SaveChangesAsync();
    }

    private static async Task SeedRightsAsync(DbContextOptions<IbrDbContext> options, int employeeId, string vinculo)
    {
        await using var db = new IbrDbContext(options);
        db.VacationMovements.AddRange(
            Movement(employeeId, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m, vinculo),
            Movement(employeeId, VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 5m, vinculo),
            Movement(employeeId, VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2025-2026", 20m, vinculo));
        await db.SaveChangesAsync();
    }

    private static async Task SeedVencidasMovementAsync(DbContextOptions<IbrDbContext> options, int employeeId, string vinculo)
    {
        await using var db = new IbrDbContext(options);
        db.VacationMovements.Add(Movement(employeeId, VacationMovementType.Vencimiento,
            VacationMovementBag.LegalesVencidas, "2025-2026", 20m, vinculo));
        await db.SaveChangesAsync();
    }

    private static async Task SeedPartialRightsAsync(DbContextOptions<IbrDbContext> options, int employeeId, string vinculo)
    {
        await using var db = new IbrDbContext(options);
        db.LedgerFinales.RemoveRange(db.LedgerFinales.Where(row => row.EmployeeId == employeeId));
        db.VacationMovements.RemoveRange(db.VacationMovements.Where(row => row.EmployeeId == employeeId));
        db.PeriodosApiBuk.AddRange(
            new VacationApiBuk
            {
                EmployeeId = employeeId, VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 11, 1), PeriodEndDate = new DateOnly(2026, 10, 31),
                EarnedDays = 29.9167m, IsProportional = false, SyncedAt = Now.UtcDateTime,
            },
            new VacationApiBuk
            {
                EmployeeId = employeeId, VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2026, 11, 1), PeriodEndDate = new DateOnly(2027, 10, 31),
                EarnedDays = 2.42m, IsProportional = true, SyncedAt = Now.UtcDateTime,
            });
        db.LedgerFinales.AddRange(
            Ledger(employeeId, "2025-2026", VacationLedgerCategory.Legales, 29.92m, vinculo),
            Ledger(employeeId, "2026-2027", VacationLedgerCategory.Legales, 2.42m, vinculo, truncas: 2.42m));
        db.VacationMovements.AddRange(
            Movement(employeeId, VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 29.92m, vinculo),
            Movement(employeeId, VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 2.42m, vinculo));
        await db.SaveChangesAsync();
    }

    private static async Task SeedRightsAndRequestAsync(
        DbContextOptions<IbrDbContext> options, int employeeId, string vinculo, int vacationId,
        DateOnly start, DateOnly end, decimal days, decimal extraEarned = 0m)
    {
        await using var db = new IbrDbContext(options);
        if (extraEarned > 0m)
            db.VacationMovements.Add(Movement(employeeId, VacationMovementType.Devengo,
                VacationMovementBag.Legales, "2026-2027", extraEarned, vinculo));
        await db.SaveChangesAsync();
        await SeedRequestAsync(options, employeeId, vacationId, start, end, days);
    }

    private static async Task SeedRequestAsync(
        DbContextOptions<IbrDbContext> options, int employeeId, int vacationId,
        DateOnly start, DateOnly end, decimal days)
    {
        await using var db = new IbrDbContext(options);
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = vacationId, EmployeeId = employeeId,
            StartDate = start, EndDate = end, CalendarDays = days, WorkingDays = days,
            Status = "approved", RequestedAt = Now.UtcDateTime,
            EstadoMapeo = VacationRequestMapeoEstado.Mapeada, RequiereAuditoria = false,
        });
        await db.SaveChangesAsync();
    }

    private static VacationLedgerFinal Ledger(
        int employeeId, string period, string bag, decimal earned, string vinculo, decimal truncas = 0m) => new()
    {
        EmployeeId = employeeId, Period = period, BagType = bag,
        EarnedDays = earned, PendingBalance = earned, TruncatedDays = truncas,
        PeriodStartDate = period == "2025-2026" ? new DateOnly(2025, 11, 1) : new DateOnly(2026, 11, 1),
        PeriodEndDate = period == "2025-2026" ? new DateOnly(2026, 10, 31) : new DateOnly(2027, 10, 31),
        IsCurrent = true, CalculatedAt = Now.UtcDateTime, VinculoLaboralId = vinculo,
        EarningPeriodId = period, Confidence = "Alta",
    };

    private static VacationMovement Movement(
        int employeeId, string type, string bag, string period, decimal days, string vinculo) => new()
    {
        EmployeeId = employeeId, Type = type, Bag = bag, Period = period,
        EarningPeriodId = period, Date = new DateOnly(2026, 1, 1), Days = days,
        State = VacationMovementState.Vigente, VinculoLaboralId = vinculo,
        CreatedBy = "test", CreatedAt = Now.UtcDateTime, PostingKey = $"seed:{employeeId}:{type}:{bag}:{period}",
        SourceSystem = VacationMovementSource.Opening,
    };

    private sealed class Factory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class TempDatabase : IAsyncDisposable
    {
        private readonly string _master;
        private readonly string _name;
        private TempDatabase(string master, string name, DbContextOptions<IbrDbContext> options)
        {
            _master = master; _name = name; Options = options;
        }

        public DbContextOptions<IbrDbContext> Options { get; }

        public static async Task<TempDatabase> CreateAsync()
        {
            var configured = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
            var builder = new SqlConnectionStringBuilder(configured);
            var name = $"ibr_6105_{Guid.NewGuid():N}";
            var master = new SqlConnectionStringBuilder(configured) { InitialCatalog = "master" };
            var test = new SqlConnectionStringBuilder(configured) { InitialCatalog = name };
            await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{name}];");
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(test.ConnectionString, sql => sql.EnableRetryOnFailure(3))
                .Options;
            await using (var db = new IbrDbContext(options))
                await CreateSchemaAsync(db);
            return new TempDatabase(master.ConnectionString, name, options);
        }

        public async ValueTask DisposeAsync() =>
            await ExecuteAsync(_master, $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}];");

        private static async Task CreateSchemaAsync(IbrDbContext db)
        {
            var script = db.Database.GenerateCreateScript();
            var withoutFk = Regex.Replace(script,
                @",\s*CONSTRAINT \[FK_Portals_Roles_RoleID\][\s\S]*?\)\r?\n", "\r\n",
                RegexOptions.IgnoreCase);
            var tablesOnly = Regex.Replace(withoutFk, @"ALTER TABLE[\s\S]*?;", string.Empty,
                RegexOptions.IgnoreCase);
            var connection = db.Database.GetDbConnection();
            await connection.OpenAsync();
            foreach (var batch in Regex.Split(tablesOnly, @"^\s*GO\s*$",
                         RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(batch)) continue;
                await using var command = connection.CreateCommand();
                command.CommandText = batch;
                await command.ExecuteNonQueryAsync();
            }
        }

        private static async Task ExecuteAsync(string connectionString, string command)
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var sql = new SqlCommand(command, connection) { CommandTimeout = 120 };
            await sql.ExecuteNonQueryAsync();
        }
    }
}
