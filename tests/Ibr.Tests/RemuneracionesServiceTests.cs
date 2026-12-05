using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class RemuneracionesServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private RemuneracionesService _service = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        // Las columnas CreatedAt tienen default SQL Server; en SQLite se emulan.
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 1, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            new Employee
            {
                EmployeeId = 10,
                CompanyId = 1,
                FullName = "Ana Pérez",
                Email = "ana@example.test",
                DocumentType = "DNI",
                DocumentNumber = "12345678"
            },
            new Employee
            {
                EmployeeId = 11,
                CompanyId = 1,
                FullName = "Luis Torres",
                Email = "luis@example.test",
                DocumentType = "DNI",
                DocumentNumber = "87654321"
            });

        _db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = 10,
                Period = "2024-2025",
                PeriodStartDate = new DateOnly(2024, 1, 1),
                PeriodEndDate = new DateOnly(2024, 12, 31),
                MaxUseDate = new DateOnly(2027, 1, 1),
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = 30m,
                IsCurrent = true,
                CalculatedAt = Now.UtcDateTime
            },
            new VacationLedgerFinal
            {
                EmployeeId = 10,
                Period = "2024-2025",
                PeriodStartDate = new DateOnly(2024, 12, 31),
                PeriodEndDate = new DateOnly(2025, 12, 31),
                BagType = VacationLedgerCategory.LegalesVencidas,
                EarnedDays = 30m,
                PendingBalance = 30m,
                IsCurrent = true,
                CalculatedAt = Now.UtcDateTime
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        _service = new RemuneracionesService(new TestDbContextFactory(options), new AllowAllWriteGuard(), new FixedClock(Now));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Write_is_denied_under_impersonation()
    {
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        var service = new RemuneracionesService(
            new TestDbContextFactory(options), new DenyWriteGuard(), new FixedClock(Now));

        var input = new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), false, false, "Activo");

        await Assert.ThrowsAsync<ImpersonationWriteDeniedException>(
            () => service.SaveConvenioAsync(input));
    }

    [Fact]
    public async Task SearchEmployees_matches_by_name_or_dni_without_case_sensitivity()
    {
        var byName = await _service.SearchEmployeesAsync("ana");
        var byLastName = await _service.SearchEmployeesAsync("torres");
        var byDni = await _service.SearchEmployeesAsync("8765");

        Assert.Single(byName);
        Assert.Equal(10, byName[0].EmployeeId);
        Assert.Equal("Luis Torres", Assert.Single(byLastName).NombreCompleto);
        Assert.Equal(11, Assert.Single(byDni).EmployeeId);
    }

    [Fact]
    public async Task SearchEmployees_returns_empty_when_nothing_matches()
    {
        Assert.Empty(await _service.SearchEmployeesAsync("zzzz"));
    }

    [Theory]
    [InlineData(2026, "2023-2024", "2027-2028")]
    [InlineData(2028, "2025-2026", "2029-2030")]
    public void Period_window_is_a_five_year_moving_window(int anioActual, string primero, string ultimo)
    {
        var periodos = PeriodosRemuneracion.VentanaMovil(anioActual);

        Assert.Equal(5, periodos.Count);
        Assert.Equal(primero, periodos[0]);
        Assert.Equal(ultimo, periodos[^1]);
    }

    [Fact]
    public async Task SaveConvenio_creates_the_record_with_an_utc_created_at()
    {
        var result = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 15.5m, new DateOnly(2025, 1, 15), true, false, "Activo"));

        Assert.True(result.Succeeded);
        var convenio = await _db.ConveniosAcumulacion.SingleAsync();
        Assert.Equal(10, convenio.EmployeeId);
        Assert.Equal("2024-2025", convenio.PeriodoAcumulado);
        Assert.Equal(15.5m, convenio.DiasAcumulados);
        Assert.Equal(new DateOnly(2025, 1, 15), convenio.FechaDocumento);
        Assert.True(convenio.DocumentoSubidoBuk);
        Assert.False(convenio.DocumentoFirmado);
        Assert.Equal("Activo", convenio.Estado);
        Assert.Equal(Now.UtcDateTime, convenio.CreatedAt);
    }

    [Fact]
    public async Task SaveConvenio_rejects_an_unknown_employee_and_an_invalid_state()
    {
        var unknown = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 999, "2024-2025", 10m, new DateOnly(2025, 1, 15), false, false, "Activo"));
        var invalidState = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 10m, new DateOnly(2025, 1, 15), false, false, "Aprobado"));

        Assert.False(unknown.Succeeded);
        Assert.Contains("empleado", unknown.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(invalidState.Succeeded);
        Assert.Contains("estado", invalidState.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await _db.ConveniosAcumulacion.ToListAsync());
    }

    [Fact]
    public async Task SaveAcuerdo_updates_an_existing_record()
    {
        await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2025-2026", 5m, 1000m, new DateOnly(2025, 3, 1), true, false, "Aprobado"));

        var created = await _db.AcuerdosCompra.SingleAsync();
        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            created.Id, 10, "2025-2026", 7m, 1500m, new DateOnly(2025, 3, 1), true, true, "Pagado"));

        Assert.True(result.Succeeded);
        // AsNoTracking: el servicio escribe en su propio contexto; el tracker de _db conservaría
        // la instancia precargada en la lectura anterior y no vería el valor nuevo.
        var updated = await _db.AcuerdosCompra.AsNoTracking().SingleAsync();
        Assert.Equal(created.Id, updated.Id);
        Assert.Equal(7m, updated.DiasComprados);
        Assert.Equal(1500m, updated.MontoPagado);
        Assert.True(updated.DocumentoSubidoBuk);
        Assert.True(updated.DocumentoFirmado);
        Assert.Equal("Pagado", updated.Estado);
    }

    [Fact]
    public async Task Delete_removes_the_record_and_fails_when_it_no_longer_exists()
    {
        await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 12m, new DateOnly(2025, 1, 15), false, true, "Activo"));
        var convenio = await _db.ConveniosAcumulacion.SingleAsync();

        Assert.True((await _service.DeleteConvenioAsync(convenio.Id)).Succeeded);
        Assert.Empty(await _db.ConveniosAcumulacion.ToListAsync());
        Assert.False((await _service.DeleteConvenioAsync(convenio.Id)).Succeeded);
    }

    [Fact]
    public async Task SaveConvenio_overwrites_accumulated_days_and_extends_MaxUseDate()
    {
        var result = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), true, true, "Activo"));

        Assert.True(result.Succeeded);

        var vencidas = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.LegalesVencidas);

        Assert.Equal(14m, vencidas.AccumulatedDays);
        Assert.Equal(new DateOnly(2028, 1, 1), vencidas.MaxUseDate);
    }

    [Fact]
    public async Task SaveConvenio_on_a_different_period_recomputes_the_previous_period()
    {
        await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), false, false, "Activo"));
        var created = await _db.ConveniosAcumulacion.AsNoTracking().SingleAsync();

        var result = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            created.Id, 10, "2025-2026", 5m, new DateOnly(2025, 2, 1), false, false, "Activo"));

        Assert.True(result.Succeeded);
        var previous = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(0m, previous.AccumulatedDays);
        Assert.Equal(new DateOnly(2027, 1, 1), previous.MaxUseDate);
    }

    [Fact]
    public async Task DeleteConvenio_reverts_accumulated_days_and_MaxUseDate()
    {
        await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), false, false, "Activo"));
        var created = await _db.ConveniosAcumulacion.AsNoTracking().SingleAsync();

        var result = await _service.DeleteConvenioAsync(created.Id);

        Assert.True(result.Succeeded);
        var vencidas = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(0m, vencidas.AccumulatedDays);
        Assert.Equal(new DateOnly(2027, 1, 1), vencidas.MaxUseDate);
    }

    [Fact]
    public async Task SaveAcuerdo_overwrites_compensated_days_and_Delete_reverts_them()
    {
        await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        var legales = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(15m, legales.CompensatedDays);

        var created = await _db.AcuerdosCompra.AsNoTracking().SingleAsync();
        Assert.True((await _service.DeleteAcuerdoAsync(created.Id)).Succeeded);

        var reverted = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(0m, reverted.CompensatedDays);
    }

    [Fact]
    public async Task SaveConvenio_blocks_a_second_active_convenio_for_the_same_period()
    {
        var first = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), false, false, "Activo"));
        var second = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 9m, new DateOnly(2025, 1, 20), false, false, "Activo"));

        Assert.True(first.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Contains("ya existe", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await _db.ConveniosAcumulacion.ToListAsync());
    }

    [Fact]
    public async Task SaveAcuerdo_blocks_a_second_active_purchase_for_the_same_period()
    {
        var first = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1000m, new DateOnly(2025, 3, 1), false, false, "Aprobado"));
        var second = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 5m, 500m, new DateOnly(2025, 3, 2), false, false, "Aprobado"));

        Assert.True(first.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Contains("ya existe", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await _db.AcuerdosCompra.ToListAsync());
    }

    [Fact]
    public async Task GetConvenios_filters_by_employee()
    {
        await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), false, false, "Activo"));
        await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 11, "2024-2025", 7m, new DateOnly(2025, 1, 16), false, false, "Activo"));

        var fromEmployee10 = await _service.GetConveniosAsync(10);
        var fromEmployee11 = await _service.GetConveniosAsync(11);

        Assert.Equal(10, Assert.Single(fromEmployee10).EmployeeId);
        Assert.Equal(11, Assert.Single(fromEmployee11).EmployeeId);
    }
}
