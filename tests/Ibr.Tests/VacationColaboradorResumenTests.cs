using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

/// <summary>
/// Detalle del colaborador (modal de Planificación): las cuatro bolsas salen del mismo balance
/// que la grilla y la auditoría FIFO se alimenta del Historial Corregido (Vacaciones_LedgerFinal).
/// </summary>
public sealed class VacationColaboradorResumenTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private VacationTeamService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú", IsActive = true });
        _db.Employees.AddRange(
            Employee(1, "Jefa Uno", bossId: null, hireDate: new DateOnly(2018, 1, 1)),
            Employee(10, "Erick Vencido", bossId: 1, hireDate: new DateOnly(2025, 1, 1)));

        _db.LedgerFinales.AddRange(
            // 2025-2026: 10 días normales que vencen en 7 meses (fuera de la ventana de riesgo).
            Ledger(10, "2025-2026", VacationLedgerCategory.Legales, pending: 10m,
                start: new DateOnly(2025, 1, 1), expires: new DateOnly(2027, 6, 30)),
            // 2026-2027: 5 días normales que vencen en la ventana crítica, con 3 truncas ganadas.
            Ledger(10, "2026-2027", VacationLedgerCategory.Legales, pending: 5m,
                start: new DateOnly(2026, 1, 1), expires: new DateOnly(2026, 12, 31), truncated: 3m),
            // Vencidas: 3 días pendientes ya vencidos.
            Ledger(10, "2024-2025", VacationLedgerCategory.LegalesVencidas, pending: 3m,
                start: new DateOnly(2024, 1, 1), expires: null),
            // Vencidas con convenio de acumulación: 2 días en su última oportunidad.
            Ledger(10, "2023-2024", VacationLedgerCategory.LegalesVencidas, pending: 0m,
                start: new DateOnly(2023, 1, 1), expires: new DateOnly(2027, 5, 1), accumulated: 2m));

        _db.VacationRequests.AddRange(
            // Anterior al ingreso vigente: ruido de un reingreso, no debe aparecer.
            Request(1, 10, new DateOnly(2024, 6, 1), "approved"),
            Request(2, 10, new DateOnly(2025, 3, 1), "rejected"),
            Request(3, 10, new DateOnly(2026, 5, 1), "submitted"));

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var factory = new TestDbContextFactory(options);
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _service = new VacationTeamService(
            factory,
            new FakeSettings(),
            new FakeAdminService(),
            new FixedClock(Now),
            new MemoryCache(new MemoryCacheOptions()),
            scopeFactory,
            NullLogger<VacationTeamService>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Resumen_splits_the_four_bags_and_lists_the_corrected_history()
    {
        var resumen = await _service.GetColaboradorResumenAsync(1, 10, unrestricted: false);

        Assert.NotNull(resumen);
        Assert.Equal(3m, resumen!.DiasVencidos);
        Assert.Equal(2m, resumen.DiasAcumulados);
        Assert.Equal(5m, resumen.DiasProximosAVencer);
        Assert.Equal(8m, resumen.DiasDisponibles);
        Assert.Equal(10m, resumen.DiasEnRiesgo);

        // Auditoría FIFO: una fila por periodo y bolsa del Historial Corregido, ordenada por periodo.
        Assert.Equal(4, resumen.LedgerRows.Count);
        Assert.Equal(
            ["2023-2024", "2024-2025", "2025-2026", "2026-2027"],
            resumen.LedgerRows.Select(row => row.Periodo));
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, resumen.LedgerRows[0].Tipo);
        Assert.Equal(2m, resumen.LedgerRows[0].Acumuladas);
        Assert.Equal(VacationLedgerCategory.LegalesVencidas, resumen.LedgerRows[1].Tipo);
        Assert.Equal(3m, resumen.LedgerRows[1].Saldo);
        Assert.Equal(5m, resumen.LedgerRows[3].Saldo);
        Assert.Equal(3m, resumen.LedgerRows[3].Truncas);
        Assert.Equal(new DateOnly(2026, 12, 31), resumen.LedgerRows[3].MaximoGoce);
    }

    [Fact]
    public async Task Solicitudes_only_lists_requests_from_the_current_hire_date()
    {
        var resumen = await _service.GetColaboradorResumenAsync(1, 10, unrestricted: false);

        Assert.NotNull(resumen);
        Assert.Equal(2, resumen!.Solicitudes.Count);
        Assert.DoesNotContain(resumen.Solicitudes, solicitud => solicitud.StartDate.Year == 2024);
        Assert.Contains(resumen.Solicitudes, solicitud => solicitud.Status == "rejected");
        Assert.Contains(resumen.Solicitudes, solicitud => solicitud.Status == "submitted");
        Assert.Equal(new DateOnly(2026, 5, 1), resumen.Solicitudes[0].StartDate);
    }

    private static Employee Employee(int id, string name, int? bossId, DateOnly? hireDate) => new()
    {
        EmployeeId = id,
        CompanyId = 2,
        FullName = name,
        Email = $"user{id}@example.test",
        Status = "activo",
        BossId = bossId,
        HireDate = hireDate
    };

    private static VacationLedgerFinal Ledger(
        int employeeId,
        string period,
        string bagType,
        decimal pending,
        DateOnly start,
        DateOnly? expires,
        decimal truncated = 0m,
        decimal accumulated = 0m) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        BagType = bagType,
        EarnedDays = 30m,
        TruncatedDays = truncated,
        AccumulatedDays = accumulated,
        PendingBalance = pending,
        MaxUseDate = expires,
        PeriodStartDate = start,
        PeriodEndDate = start.AddYears(1).AddDays(-1),
        CalculatedAt = Now.UtcDateTime
    };

    private static VacationRequest Request(int id, int employeeId, DateOnly start, string status) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = start.AddDays(14),
        CalendarDays = 15m,
        WorkingDays = 11m,
        Status = status
    };

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    /// <summary>La auditoría y las bolsas se leen del ledger (C4); el resto del admin no aplica aquí.</summary>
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
}
