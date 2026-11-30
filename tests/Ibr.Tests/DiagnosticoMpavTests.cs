using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Test de diagnóstico. NO afirma valores esperados: imprime los números que usa el
/// flujo real (matriz -> disponibilidad -> postergación) antes y después de un plan.
/// </summary>
public sealed class DiagnosticoMpavTests(ITestOutputHelper output)
{
    private static readonly DateOnly Today = new(2026, 11, 29);

    [Fact]
    public async Task Caso_27d_por_vencer_plan_17d()
    {
        await RunScenarioAsync(
            "CASO 1: 27 d por vencer, vencimiento 28/04/2027, plan 17 d",
            27m,
            new DateOnly(2027, 4, 28),
            17);
    }

    [Fact]
    public async Task Caso_30d_saldo_vencimiento_60d_sin_plan()
    {
        await RunScenarioAsync(
            "CASO 2: saldo 30 d, vencimiento a 60 días, plan 0 d",
            30m,
            Today.AddDays(60),
            0);
    }

    private async Task RunScenarioAsync(string title, decimal balance, DateOnly maxUse, int planDays)
    {
        output.WriteLine($"=== {title} ===");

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
            seed.Employees.AddRange(
                new Employee
                {
                    EmployeeId = 1,
                    CompanyId = 2,
                    FullName = "Jefe Diagnóstico",
                    Email = "jefe.diag@example.test",
                    Status = "activo",
                    HireDate = new DateOnly(2018, 1, 1)
                },
                new Employee
                {
                    EmployeeId = 10,
                    CompanyId = 2,
                    FullName = "Colaborador Diagnóstico",
                    Email = "colaborador.diag@example.test",
                    Status = "activo",
                    BossId = 1,
                    HireDate = new DateOnly(2020, 1, 1)
                });

            seed.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 10,
                Period = "2026-2027",
                PeriodStartDate = new DateOnly(2026, 1, 19),
                PeriodEndDate = new DateOnly(2027, 1, 18),
                MaxUseDate = maxUse,
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = balance,
                IsCurrent = true,
                CalculatedAt = DateTime.UtcNow
            });

            await seed.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(options);
        var service = new VacationTeamService(
            factory,
            new FakeSettings(),
            new FakeAdminService(),
            new FixedClock(new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero)),
            new MemoryCache(new MemoryCacheOptions()),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<VacationTeamService>.Instance);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DiagnosticoMpav"] = "true" })
            .Build();
        var dataSource = new VacationPlanningDataSource(
            factory,
            service,
            NullLogger<VacationPlanningDataSource>.Instance,
            configuration);

        var before = await SnapshotAsync("ANTES", service, dataSource);
        PrintTable("ANTES", before);

        if (planDays > 0)
        {
            var start = Today;
            var end = Today.AddDays(planDays - 1);
            var plan = await service.PlanificarAsync(1, 10, start, end, unrestricted: true);
            output.WriteLine($"PlanificarAsync({start:yyyy-MM-dd}..{end:yyyy-MM-dd}, {planDays} d): Succeeded={plan.Succeeded}, Error={plan.Error ?? "—"}");
        }

        var after = await SnapshotAsync("DESPUÉS", service, dataSource);
        PrintTable("DESPUÉS", after);
        output.WriteLine("");
    }

    private async Task<Snapshot> SnapshotAsync(string momento, VacationTeamService service, VacationPlanningDataSource dataSource)
    {
        var matrix = await service.GetMatrizAsync(1, unrestricted: false, horizonMonths: 12);
        var row = matrix.Rows.FirstOrDefault(candidate => candidate.EmployeeId == 10);
        if (row is null)
        {
            return new Snapshot(momento, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, 0);
        }

        var period = row.PeriodsCoverage.FirstOrDefault();
        RitmoInput? input = null;
        if (period is not null)
        {
            input = await dataSource.GetRitmoInputAsync(
                1,
                10,
                unrestricted: false,
                asOf: Today,
                horizonMonths: 12,
                period: new RitmoPeriodInput(
                    period.Label,
                    period.Start,
                    period.Limit,
                    period.SaldoPeriodo,
                    period.Faltante,
                    period.EsTrunco));
        }

        ResultadoRitmo? result = null;
        CurvaPisoItem? now = null;
        if (input is not null)
        {
            var existenteCents = input.Existentes.Sum(item =>
                PlanningCents.FromDays(item.Fin.DayNumber - item.Inicio.DayNumber + 1));
            var sNeto = Math.Max(0, input.SBrutoCents - existenteCents);
            result = MotorRitmoForma.Calcular(new EntradaRitmo(
                input.FechaReferencia,
                input.FechaLimite,
                PlanningCents.ToDays(input.SBrutoCents),
                PlanningCents.ToDays(input.UsableNowCents),
                Nivel: input.Nivel,
                SeparacionMinimaDias: input.SeparacionMinimaDias,
                MaxDiasEleccion: input.MaxDiasEleccion) with { DiasEnRiesgo = PlanningCents.ToDays(sNeto) });
            now = result.CurvaPiso.FirstOrDefault();
        }

        return new Snapshot(
            momento,
            row.MetaPlanificacion,
            row.PlanCoveredDays,
            period?.Faltante ?? 0m,
            period?.SaldoPeriodo ?? 0m,
            row.RemainingDays,
            row.FaltanteMeta,
            input is null ? 0m : PlanningCents.ToDays(input.UsableNowCents),
            period?.Faltante ?? row.RemainingDays,
            now?.Obligatorio ?? 0m,
            now?.Eleccion ?? 0m,
            0,
            result is null ? 0 : (int)result.Holgura);
    }

    private void PrintTable(string momento, Snapshot snapshot)
    {
        output.WriteLine($"--- {momento} ---");
        output.WriteLine("Variable | Valor | Origen");
        output.WriteLine($"meta | {snapshot.Meta:0.##} d | VacationTeamDtos.cs:480 MetaPlanificacion");
        output.WriteLine($"planificado | {snapshot.Planificado:0.##} d | VacationTeamDtos.cs:462 PlanCoveredDays");
        output.WriteLine($"period.Faltante | {snapshot.PeriodFaltante:0.##} d | VacationTeamService.cs:1399");
        output.WriteLine($"period.SaldoPeriodo | {snapshot.PeriodSaldo:0.##} d | VacationTeamService.cs:1392");
        output.WriteLine($"row.RemainingDays | {snapshot.RowRemaining:0.##} d | VacationTeamService.cs:1277");
        output.WriteLine($"row.FaltanteMeta | {snapshot.RowFaltanteMeta:0.##} d | VacationTeamDtos.cs:483");
        output.WriteLine($"usableNow | {snapshot.UsableNow:0.##} d | VacationPlanningDataSource.cs:122");
        output.WriteLine($"riskNow | {snapshot.RiskNow:0.##} d | VacationPlanningDataSource.cs:131");
        output.WriteLine($"mandatory | {snapshot.Mandatory:0.##} d | MotorRitmoForma.CurvaPiso.Obligatorio");
        output.WriteLine($"choice | {snapshot.Choice:0.##} d | MotorRitmoForma.CurvaPiso.Eleccion");
        output.WriteLine($"maxBlock | {snapshot.MaxBlockCents:0.##} centésimas ({snapshot.MaxBlockCents / 100m:0.##} d) | VacationPlanningDataSource.cs:191");
        output.WriteLine($"holgura | {snapshot.Holgura} d | MotorRitmoForma.ResultadoRitmo.Holgura");
    }

    private sealed record Snapshot(
        string Momento,
        decimal Meta,
        decimal Planificado,
        decimal PeriodFaltante,
        decimal PeriodSaldo,
        decimal RowRemaining,
        decimal RowFaltanteMeta,
        decimal UsableNow,
        decimal RiskNow,
        decimal Mandatory,
        decimal Choice,
        int MaxBlockCents,
        int Holgura);

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);
        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FakeAdminService : IVacationAdminService
    {
        public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationKpisDto(0, 0, 0, 0));

        public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationRequestDto>>([]);

        public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSearchDto>>([]);

        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmployeeVacationDto?>(null);

        public Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationAuditDto>>([]);
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
