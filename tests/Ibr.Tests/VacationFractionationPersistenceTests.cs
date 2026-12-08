using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationFractionationPersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly AsOf = new(2026, 11, 1);

    [Fact]
    public async Task Politica_persistida_tiene_prioridad_sobre_la_evaluacion_funcional()
    {
        await using var fixture = await Fixture.CreateAsync(taken: 20m, pending: 10m);

        var functional = Assert.Single(await fixture.FunctionalOnly.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.Equal(VacationFractionationPolicy.LegacyFlexible, functional.Policy);

        await fixture.SeedPolicyAsync(VacationFractionationPolicy.FixedFlexible7815);

        var persisted = Assert.Single(await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, persisted.Policy);
        Assert.Contains("política test-v1", persisted.PolicyReason);
    }

    [Fact]
    public async Task La_politica_persistida_es_estable_ante_cambios_posteriores()
    {
        await using var fixture = await Fixture.CreateAsync(taken: 20m, pending: 10m);
        await fixture.SeedPolicyAsync(VacationFractionationPolicy.FixedFlexible7815);

        var first = Assert.Single(await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf));
        var second = Assert.Single(await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf));

        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, first.Policy);
        Assert.Equal(first.Policy, second.Policy);
        Assert.Equal(first.PolicyReason, second.PolicyReason);
    }

    [Fact]
    public async Task La_adopcion_es_idempotente_y_no_duplica_politica()
    {
        await using var fixture = await Fixture.CreateAsync(consolidated: true);
        var created = await fixture.AdoptAsync(VacationFractionationPolicy.FixedFlexible7815);
        var replay = await fixture.AdoptAsync(VacationFractionationPolicy.FixedFlexible7815);

        Assert.Equal(VacationFractionationPolicyAdoptionStatus.Created, created.Status);
        Assert.Equal(VacationFractionationPolicyAdoptionStatus.AlreadyAdopted, replay.Status);
        Assert.Equal(1, await fixture.Db.VacationFractionationPolicies.CountAsync());
    }

    [Fact]
    public async Task Adopcion_revalida_y_rechaza_evidencia_cambiada_antes_de_persistir()
    {
        await using var fixture = await Fixture.CreateAsync(consolidated: true);
        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815,
            Assert.Single(await fixture.FunctionalOnly.BuildAsync([fixture.EmployeeId], AsOf)).Policy);

        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PendingBalance = -1m;
        await fixture.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<VacationFractionationAdoptionRejectedException>(() =>
            fixture.AdoptAsync(VacationFractionationPolicy.FixedFlexible7815));
        Assert.Equal(0, await fixture.Db.VacationFractionationPolicies.CountAsync());
    }

    [Fact]
    public async Task Una_politica_adoptada_no_se_reemplaza_por_otra_adopcion()
    {
        await using var fixture = await Fixture.CreateAsync(consolidated: true);
        await fixture.SeedPolicyAsync(VacationFractionationPolicy.FixedFlexible7815);

        await Assert.ThrowsAsync<VacationFractionationAdoptionConflictException>(() =>
            fixture.AdoptAsync(VacationFractionationPolicy.LegacyFlexible));

        var persisted = Assert.Single(await fixture.Db.VacationFractionationPolicies.ToListAsync());
        Assert.Equal(nameof(VacationFractionationPolicy.FixedFlexible7815), persisted.Policy);
    }

    [Fact]
    public async Task ReviewRequired_no_se_persiste_como_politica()
    {
        await using var fixture = await Fixture.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.AdoptAsync(VacationFractionationPolicy.ReviewRequired));
        Assert.Equal(0, await fixture.Db.VacationFractionationPolicies.CountAsync());
    }

    [Fact]
    public async Task Atribucion_confirmada_prevalece_sobre_la_inferencia()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SeedPolicyAsync(VacationFractionationPolicy.FixedFlexible7815);
        var request = fixture.Request(1, new DateOnly(2026, 11, 10), days: 7);
        fixture.Db.VacationRequests.Add(request);
        await fixture.Db.SaveChangesAsync();

        var before = Assert.Single(await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.Equal(7m, before.Fixed7.Reserved);

        await fixture.Attribution.SaveAsync(new VacationFractionationAttributionWriteRequest(
            fixture.EmployeeId,
            fixture.Vinculo,
            "2025-2026",
            VacationFractionationOriginType.Request,
            request.VacationId,
            VacationFractionationBlock.Flexible,
            7m,
            VacationFractionationAttribution.Confirmed,
            """{"origen":"prueba"}""",
            ActorEmployeeId: 9001,
            ActorEmail: "auditor@ibr.test"));

        var after = Assert.Single(await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.Equal(0m, after.Fixed7.Reserved);
        Assert.Equal(7m, after.Flexible.Reserved);
        Assert.Equal(7m, after.Flexible.ConfirmedReserved);
    }

    [Fact]
    public async Task Solicitud_revertida_no_conserva_consumo_por_atribucion()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SeedPolicyAsync(VacationFractionationPolicy.FixedFlexible7815);
        var request = fixture.Request(1, new DateOnly(2026, 11, 10), days: 7);
        fixture.Db.VacationRequests.Add(request);
        await fixture.Db.SaveChangesAsync();

        await fixture.Attribution.SaveAsync(new VacationFractionationAttributionWriteRequest(
            fixture.EmployeeId,
            fixture.Vinculo,
            "2025-2026",
            VacationFractionationOriginType.Request,
            request.VacationId,
            VacationFractionationBlock.Fixed7,
            7m,
            VacationFractionationAttribution.Confirmed,
            """{"origen":"prueba"}""",
            ActorEmployeeId: 9001,
            ActorEmail: "auditor@ibr.test"));

        request.Status = "cancelled";
        await fixture.Db.SaveChangesAsync();

        var diagnostic = Assert.Single(await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.Equal(0m, diagnostic.Fixed7.Reserved);
        Assert.Equal(0m, diagnostic.Flexible.Reserved);
    }

    [Fact]
    public async Task La_capacidad_fija_agregada_rechaza_un_segundo_bloque_7()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SeedPolicyAsync(VacationFractionationPolicy.FixedFlexible7815);
        var first = fixture.Request(1, new DateOnly(2026, 11, 10), days: 7);
        var second = fixture.Request(2, new DateOnly(2026, 11, 20), days: 7);
        fixture.Db.VacationRequests.AddRange(first, second);
        await fixture.Db.SaveChangesAsync();

        await fixture.Attribution.SaveAsync(new VacationFractionationAttributionWriteRequest(
            fixture.EmployeeId, fixture.Vinculo, "2025-2026",
            VacationFractionationOriginType.Request, first.VacationId,
            VacationFractionationBlock.Fixed7, 7m,
            VacationFractionationAttribution.Confirmed, null, 9001, "auditor@ibr.test"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Attribution.SaveAsync(new VacationFractionationAttributionWriteRequest(
                fixture.EmployeeId, fixture.Vinculo, "2025-2026",
                VacationFractionationOriginType.Request, second.VacationId,
                VacationFractionationBlock.Fixed7, 7m,
                VacationFractionationAttribution.Confirmed, null, 9001, "auditor@ibr.test")));
    }

    [Fact]
    public async Task La_consulta_de_diagnostico_no_persiste_politicas_ni_atribuciones()
    {
        await using var fixture = await Fixture.CreateAsync();

        _ = await fixture.WithMetadata.BuildAsync([fixture.EmployeeId], AsOf);

        Assert.Equal(0, await fixture.Db.VacationFractionationPolicies.CountAsync());
        Assert.Equal(0, await fixture.Db.VacationFractionationAttributions.CountAsync());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            SqliteConnection connection,
            IbrDbContext db,
            DbContextOptions<IbrDbContext> options)
        {
            Connection = connection;
            Db = db;
            Options = options;
            Factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            Policy = new VacationFractionationPolicyService(Factory, new AllowAllWriteGuard(), clock);
            Reader = new VacationFractionationAttributionReader(Factory);
            FunctionalOnly = new VacationFractionationService(Factory, clock);
            WithMetadata = new VacationFractionationService(Factory, clock, null, Policy, Reader);
            Attribution = new VacationFractionationAttributionService(
                Factory, new AllowAllWriteGuard(), clock, WithMetadata);
        }

        public SqliteConnection Connection { get; }
        public IbrDbContext Db { get; }
        public DbContextOptions<IbrDbContext> Options { get; }
        public TestDbContextFactory Factory { get; }
        public VacationFractionationPolicyService Policy { get; }
        public VacationFractionationAttributionReader Reader { get; }
        public VacationFractionationAttributionService Attribution { get; }
        public VacationFractionationService FunctionalOnly { get; }
        public VacationFractionationService WithMetadata { get; }
        public int EmployeeId => 100;
        public string Vinculo => "BUK:100:2020-01-01";

        public static async Task<Fixture> CreateAsync(
            decimal taken = 0m,
            decimal pending = 30m,
            bool consolidated = false)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction("getdate", () => DateTime.UtcNow);
            connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
            var db = new IbrDbContext(options);
            await db.Database.EnsureCreatedAsync();

            db.Companies.Add(new Company
            {
                CompanyId = 2,
                Name = "IBR",
                IsActive = true,
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            });
            db.Employees.Add(new Employee
            {
                EmployeeId = 100,
                CompanyId = 2,
                FullName = "Empleado Persistencia",
                Email = "persistencia@ibr.test",
                HireDate = new DateOnly(2020, 1, 1),
                Status = "Activo",
                DiasVacacionesAnuales = 30m,
                LastSyncAt = Now.UtcDateTime
            });
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 100,
                Period = "2025-2026",
                PeriodStartDate = new DateOnly(2025, 12, 5),
                PeriodEndDate = consolidated ? new DateOnly(2026, 10, 31) : new DateOnly(2026, 12, 4),
                MaxUseDate = new DateOnly(2027, 12, 4),
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                TakenDays = taken,
                PendingBalance = pending,
                IsCurrent = true,
                VinculoLaboralId = "BUK:100:2020-01-01",
                EarningPeriodId = "2025-2026",
                CalculatedAt = Now.UtcDateTime
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            return new Fixture(connection, db, options);
        }

        public VacationRequest Request(int id, DateOnly start, int days) =>
            new()
            {
                VacationId = id,
                EmployeeId = EmployeeId,
                StartDate = start,
                EndDate = start.AddDays(days - 1),
                CalendarDays = days,
                WorkingDays = days,
                Status = "approved",
                CreatedAt = Now.UtcDateTime
            };

        public Task<VacationFractionationPolicyAdoptionResult> AdoptAsync(
            VacationFractionationPolicy policy) =>
            Policy.AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
                EmployeeId,
                Vinculo,
                "2025-2026",
                policy,
                "test-v1",
                policy == VacationFractionationPolicy.CustomEntitlement ? 10m : null,
                "Motivo de prueba",
                VacationFractionationPolicyOrigin.Confirmed,
                9001,
                "auditor@ibr.test"));

        public async Task SeedPolicyAsync(VacationFractionationPolicy policy)
        {
            Db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
            {
                EmployeeId = EmployeeId,
                VinculoLaboralId = Vinculo,
                EarningPeriodId = "2025-2026",
                Policy = VacationFractionationPersistenceMap.PolicyToDb(policy),
                PolicyVersion = "test-v1",
                AdoptedAt = Now.UtcDateTime,
                Reason = "Semilla de política ya persistida",
                Origin = VacationFractionationPolicyOrigin.Confirmed,
                ResponsibleEmployeeId = 9001,
                ResponsibleEmail = "auditor@ibr.test",
                CreatedAt = Now.UtcDateTime
            });
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
