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
                DocumentNumber = "12345678",
                HireDate = new DateOnly(2020, 1, 1)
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
    public async Task SaveConvenio_ignora_acumuladas_desactivadas_y_publica_el_vinculo()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.LegalesVencidas,
            AccumulatedDays = 10m,
            PendingBalance = 10m,
            IsCurrent = false,
            CalculatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();

        var result = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), true, true, "Activo"));

        Assert.True(result.Succeeded);
        var movement = await _db.VacationMovements.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.ReferenceType == "Convenio");
        Assert.Equal("BUK:10:2020-01-01", movement.VinculoLaboralId);
        Assert.Equal("2024-2025", movement.EarningPeriodId);
    }

    [Fact]
    public async Task SaveAcuerdo_ignora_compensadas_desactivadas_y_publica_el_vinculo()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.Legales,
            CompensatedDays = 10m,
            PendingBalance = 10m,
            IsCurrent = false,
            CalculatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 5m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        Assert.True(result.Succeeded);
        var movement = await _db.VacationMovements.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.ReferenceType == "Compra");
        Assert.Equal("BUK:10:2020-01-01", movement.VinculoLaboralId);
        Assert.Equal("2024-2025", movement.EarningPeriodId);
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
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), true, true, "Activo"));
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
            null, 10, "2024-2025", 14m, new DateOnly(2025, 1, 15), true, true, "Activo"));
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
    public async Task SaveAcuerdo_allows_multiple_purchases_within_the_accumulated_15_day_cap()
    {
        await SetLegalesPendingAsync("2024-2025", 30m);

        var first = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 10m, 1000m, new DateOnly(2025, 3, 1), false, true, "Aprobado"));
        var second = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 5m, 500m, new DateOnly(2025, 3, 2), false, true, "Aprobado"));
        var third = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 1m, 100m, new DateOnly(2025, 3, 3), false, true, "Aprobado"));

        Assert.True(first.Succeeded, first.Error);
        Assert.True(second.Succeeded, second.Error);
        Assert.False(third.Succeeded);
        Assert.Contains("máximo", third.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, await _db.AcuerdosCompra.CountAsync());
    }

    [Fact]
    public async Task SaveAcuerdo_counts_already_posted_historical_compensations_toward_the_cap()
    {
        await SetLegalesPendingAsync("2024-2025", 40m);
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 10,
            Type = VacationMovementType.Compensacion,
            Bag = VacationMovementBag.Legales,
            Period = "2024-2025",
            Date = new DateOnly(2025, 1, 1),
            Days = -10m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = "BUK:10:2020-01-01",
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var allowed = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 5m, 500m, new DateOnly(2025, 3, 1), false, true, "Aprobado"));
        var rejected = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 8m, 800m, new DateOnly(2025, 3, 2), false, true, "Aprobado"));

        Assert.True(allowed.Succeeded, allowed.Error);
        Assert.False(rejected.Succeeded);
        Assert.Contains("máximo", rejected.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Historical_compensation_from_another_vinculo_does_not_count_toward_the_cap()
    {
        await SetLegalesPendingAsync("2024-2025", 40m);
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 10,
            Type = VacationMovementType.Compensacion,
            Bag = VacationMovementBag.Legales,
            Period = "2024-2025",
            Date = new DateOnly(2025, 1, 1),
            Days = -10m,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = "BUK:10:9999-01-01",
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1500m, new DateOnly(2025, 3, 1), false, true, "Aprobado"));

        Assert.True(result.Succeeded, result.Error);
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

    // ---- Fase 3.1: acuerdos de compra y convenios de acumulación contra Ledger V2 ----

    private static VacationMovement Movimiento(
        string type, string? bag, string period, decimal days, bool esAcumulada = false) =>
        new()
        {
            EmployeeId = 10,
            Type = type,
            Bag = bag,
            Period = period,
            Date = new DateOnly(2025, 1, 1),
            Days = days,
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
            EsAcumulada = esAcumulada,
            VinculoLaboralId = "BUK:10:2020-01-01",
            EarningPeriodId = period,
        };

    private async Task SetLegalesPendingAsync(string period, decimal pending)
    {
        var row = await _db.LedgerFinales.SingleAsync(item =>
            item.EmployeeId == 10 && item.Period == period
            && item.BagType == VacationLedgerCategory.Legales && item.IsCurrent);
        row.PendingBalance = pending;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Compra_de_15_sobre_22_legales_deja_7()
    {
        await SetLegalesPendingAsync("2024-2025", 22m);
        _db.VacationMovements.AddRange(
            Movimiento(VacationMovementType.Devengo, VacationMovementBag.Legales, "2024-2025", 30m),
            Movimiento(VacationMovementType.Goce, VacationMovementBag.Legales, "2024-2025", -8m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        Assert.True(result.Succeeded, result.Error);
        var legales = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025"
            && row.BagType == VacationLedgerCategory.Legales && row.IsCurrent);
        Assert.Equal(30m, legales.EarnedDays);
        Assert.Equal(8m, legales.TakenDays);
        Assert.Equal(15m, legales.CompensatedDays);
        Assert.Equal(7m, legales.PendingBalance);
    }

    [Fact]
    public async Task Compra_superior_al_maximo_de_15_es_rechazada()
    {
        await SetLegalesPendingAsync("2024-2025", 30m);

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 16m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        Assert.False(result.Succeeded);
        Assert.Contains("máximo", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());
    }

    [Fact]
    public async Task Compra_sobre_Legales_Vencidas_es_rechazada()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.LegalesVencidas,
            ExpiredDays = 21m,
            PendingBalance = 21m,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2023-2024", 5m, 500m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        Assert.False(result.Succeeded);
        Assert.Contains("Legales_Vencidas", result.Error, StringComparison.Ordinal);
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());
    }

    [Fact]
    public async Task Compra_superior_al_saldo_disponible_es_rechazada()
    {
        await SetLegalesPendingAsync("2024-2025", 10m);

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        Assert.False(result.Succeeded);
        Assert.Contains("Saldo insuficiente", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());
    }

    [Fact]
    public async Task Documento_sin_firma_no_modifica_el_ledger()
    {
        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2025-2026", 10m, 1000m, new DateOnly(2025, 3, 1), true, false, "Aprobado"));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(0, await _db.VacationMovements.CountAsync(row => row.ReferenceType == "Compra"));
    }

    [Fact]
    public async Task Confirmar_firma_contabiliza_una_sola_vez()
    {
        Assert.True((await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2025-2026", 10m, 1000m, new DateOnly(2025, 3, 1), true, false, "Aprobado"))).Succeeded);
        var created = await _db.AcuerdosCompra.AsNoTracking().SingleAsync();

        var signed = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            created.Id, 10, "2025-2026", 10m, 1000m, new DateOnly(2025, 3, 1), true, true, "Pagado"));
        var resaved = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            created.Id, 10, "2025-2026", 10m, 1000m, new DateOnly(2025, 3, 1), true, true, "Pagado"));

        Assert.True(signed.Succeeded, signed.Error);
        Assert.True(resaved.Succeeded, resaved.Error);
        var compras = await _db.VacationMovements.AsNoTracking()
            .Where(row => row.ReferenceType == "Compra" && row.State == VacationMovementState.Vigente)
            .ToListAsync();
        Assert.Single(compras);
        Assert.Null(compras[0].ReversalOfMovementId);
    }

    [Fact]
    public async Task Convenio_sobre_21_vencidos_protege_sin_reducir_el_saldo()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.LegalesVencidas,
            ExpiredDays = 21m,
            PendingBalance = 21m,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationMovements.Add(Movimiento(
            VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2023-2024", 21m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2023-2024", 21m, new DateOnly(2025, 1, 15), true, true, "Activo"));

        Assert.True(result.Succeeded, result.Error);
        var vencidas = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2023-2024"
            && row.BagType == VacationLedgerCategory.LegalesVencidas && row.IsCurrent);
        Assert.Equal(21m, vencidas.PendingBalance);
        Assert.Equal(21m, vencidas.AccumulatedDays);
    }

    [Fact]
    public async Task No_se_duplican_dias_protegidos_por_convenio()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.LegalesVencidas,
            ExpiredDays = 21m,
            PendingBalance = 21m,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationMovements.Add(Movimiento(
            VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2023-2024", 21m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        Assert.True((await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2023-2024", 21m, new DateOnly(2025, 1, 15), true, true, "Activo"))).Succeeded);
        var created = await _db.ConveniosAcumulacion.AsNoTracking().SingleAsync();

        var duplicate = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2023-2024", 10m, new DateOnly(2025, 1, 20), true, true, "Activo"));
        var over = await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            created.Id, 10, "2023-2024", 30m, new DateOnly(2025, 1, 20), true, true, "Activo"));

        Assert.False(duplicate.Succeeded);
        Assert.False(over.Succeeded);
        Assert.Contains("superan", over.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await _db.ConveniosAcumulacion.ToListAsync());
    }

    [Fact]
    public async Task Anulacion_de_compra_restaura_el_saldo_mediante_reverso()
    {
        await SetLegalesPendingAsync("2024-2025", 22m);
        _db.VacationMovements.AddRange(
            Movimiento(VacationMovementType.Devengo, VacationMovementBag.Legales, "2024-2025", 30m),
            Movimiento(VacationMovementType.Goce, VacationMovementBag.Legales, "2024-2025", -8m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        Assert.True((await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado"))).Succeeded);
        var created = await _db.AcuerdosCompra.AsNoTracking().SingleAsync();

        var deleted = await _service.DeleteAcuerdoAsync(created.Id);

        Assert.True(deleted.Succeeded, deleted.Error);
        var legales = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025"
            && row.BagType == VacationLedgerCategory.Legales && row.IsCurrent);
        Assert.Equal(0m, legales.CompensatedDays);
        Assert.Equal(22m, legales.PendingBalance);
        Assert.True(await _db.VacationMovements.AsNoTracking().AnyAsync(row =>
            row.ReferenceType == "Compra" && row.ReversalOfMovementId != null));
    }

    [Fact]
    public async Task Anulacion_de_convenio_retira_la_proteccion_sin_cambiar_el_saldo()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.LegalesVencidas,
            ExpiredDays = 21m,
            PendingBalance = 21m,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        _db.VacationMovements.Add(Movimiento(
            VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2023-2024", 21m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        Assert.True((await _service.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2023-2024", 21m, new DateOnly(2025, 1, 15), true, true, "Activo"))).Succeeded);
        var created = await _db.ConveniosAcumulacion.AsNoTracking().SingleAsync();

        var deleted = await _service.DeleteConvenioAsync(created.Id);

        Assert.True(deleted.Succeeded, deleted.Error);
        var vencidas = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2023-2024"
            && row.BagType == VacationLedgerCategory.LegalesVencidas && row.IsCurrent);
        Assert.Equal(21m, vencidas.PendingBalance);
        Assert.Equal(0m, vencidas.AccumulatedDays);
        Assert.True(await _db.VacationMovements.AsNoTracking().AnyAsync(row =>
            row.ReferenceType == "Convenio" && row.ReversalOfMovementId != null));
    }

    // ---- Fase 3.2: simulación, conciliación histórica y planificación ----

    [Fact]
    public async Task Compra_sobre_vencidas_se_rechaza_aunque_otro_periodo_tenga_legales()
    {
        // 2024-2025 tiene Legales, pero la compra es sobre 2023-2024 que solo tiene vencidas.
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.LegalesVencidas,
            ExpiredDays = 21m,
            PendingBalance = 21m,
            IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SaveAcuerdoAsync(new AcuerdoCompraInput(
            null, 10, "2023-2024", 5m, 500m, new DateOnly(2025, 3, 1), true, true, "Aprobado"));

        Assert.False(result.Succeeded);
        Assert.Contains("Legales_Vencidas", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Simulacion_no_escribe_y_coincide_con_la_confirmacion()
    {
        await SetLegalesPendingAsync("2024-2025", 22m);
        _db.VacationMovements.AddRange(
            Movimiento(VacationMovementType.Devengo, VacationMovementBag.Legales, "2024-2025", 30m),
            Movimiento(VacationMovementType.Goce, VacationMovementBag.Legales, "2024-2025", -8m));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var input = new AcuerdoCompraInput(
            null, 10, "2024-2025", 15m, 1000m, new DateOnly(2025, 3, 1), true, true, "Aprobado");
        var agreementsBefore = await _db.AcuerdosCompra.CountAsync();
        var movementsBefore = await _db.VacationMovements.CountAsync();

        var simulation = await _service.SimularAcuerdoAsync(input);

        Assert.Equal(agreementsBefore, await _db.AcuerdosCompra.CountAsync());
        Assert.Equal(movementsBefore, await _db.VacationMovements.CountAsync());
        Assert.True(simulation.EsElegible, string.Join(" | ", simulation.Advertencias));
        Assert.Equal(22m, simulation.SaldoActual);
        Assert.Equal(7m, simulation.SaldoProyectado);
        Assert.Equal(-15m, simulation.Diferencia);
        Assert.Equal(15m, simulation.DiasComprados);

        var saved = await _service.SaveAcuerdoAsync(input);
        Assert.True(saved.Succeeded, saved.Error);
        var legales = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025"
            && row.BagType == VacationLedgerCategory.Legales && row.IsCurrent);
        Assert.Equal(simulation.SaldoProyectado, legales.PendingBalance);
    }

    [Fact]
    public async Task Simulacion_detecta_conflicto_con_planificacion_y_bloquea_la_confirmacion()
    {
        var legales = await _db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025"
            && row.BagType == VacationLedgerCategory.Legales);
        var vencidas = await _db.LedgerFinales.SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025"
            && row.BagType == VacationLedgerCategory.LegalesVencidas);
        legales.PendingBalance = 5m;
        vencidas.PendingBalance = 0m;
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 900,
            EmployeeId = 10,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 10),
            CalendarDays = 10m,
            WorkingDays = 10m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var input = new AcuerdoCompraInput(
            null, 10, "2024-2025", 5m, 500m, new DateOnly(2025, 3, 1), true, true, "Aprobado");
        var simulation = await _service.SimularAcuerdoAsync(input);

        Assert.False(simulation.EsElegible);
        Assert.Contains(simulation.ConflictosPlanificacion, conflict => conflict.VacationId == 900);
        Assert.Contains("sin cobertura", Assert.Single(simulation.ConflictosPlanificacion).Detalle);
        Assert.Empty(await _db.AcuerdosCompra.ToListAsync());

        var saved = await _service.SaveAcuerdoAsync(input);
        Assert.False(saved.Succeeded);
        Assert.Contains("planificación", saved.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Simulacion_de_convenio_no_reduce_el_saldo_ni_escribe()
    {
        var input = new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 20m, new DateOnly(2025, 1, 15), true, true, "Activo");

        var simulation = await _service.SimularConvenioAsync(input);

        Assert.True(simulation.EsElegible, string.Join(" | ", simulation.Advertencias));
        Assert.Equal(simulation.SaldoActual, simulation.SaldoProyectado);
        Assert.Equal(0m, simulation.Diferencia);
        Assert.Empty(await _db.ConveniosAcumulacion.ToListAsync());
        Assert.Empty(await _db.VacationMovements.ToListAsync());
    }

    [Fact]
    public async Task Conciliacion_historica_preserva_el_saldo_global_sin_doble_descuento()
    {
        _db.LedgerFinales.AddRange(
            new VacationLedgerFinal
            {
                EmployeeId = 11,
                Period = "2025-2026",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                TakenDays = 7m,
                PendingBalance = 23m,
                IsCurrent = true,
                CalculatedAt = Now.UtcDateTime,
            },
            new VacationLedgerFinal
            {
                EmployeeId = 11,
                Period = string.Empty,
                BagType = VacationLedgerCategory.Legales,
                PendingBalance = -15m,
                SuspenseDays = 15m,
                IsCurrent = true,
                CalculatedAt = Now.UtcDateTime,
            });
        var suspense = new VacationMovement
        {
            EmployeeId = 11,
            Type = VacationMovementType.Compensacion,
            Bag = VacationMovementBag.Legales,
            Period = null,
            Date = new DateOnly(2025, 6, 1),
            Days = -15m,
            ReferenceType = VacationMovementReference.Apertura,
            SourceRecordKey = VacationOpeningComponent.Suspense,
            PostingKey = "Opening:Suspense:11",
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        _db.VacationMovements.Add(suspense);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var simulation = await _service.SimularConciliacionHistoricaAsync(
            new ConciliacionHistoricaInput(11, suspense.Id, "2025-2026"));

        Assert.True(simulation.PuedeConciliar, simulation.Detalle);
        Assert.Equal(8m, simulation.SaldoGlobalAntes);
        Assert.Equal(simulation.SaldoGlobalAntes, simulation.SaldoGlobalDespues);
        Assert.Equal(0m, simulation.Diferencia);
        Assert.Equal(DiagnosticoHistoricoEstado.PendienteImputacion, simulation.Estado);
    }

    [Fact]
    public async Task Conciliacion_historica_ya_imputada_no_se_recontabiliza()
    {
        var movement = new VacationMovement
        {
            EmployeeId = 11,
            Type = VacationMovementType.Compensacion,
            Bag = VacationMovementBag.Legales,
            Period = "2025-2026",
            Date = new DateOnly(2025, 6, 1),
            Days = -15m,
            ReferenceType = "Compra",
            ReferenceId = 1,
            PostingKey = "Compra:11:2025-2026",
            State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        };
        _db.VacationMovements.Add(movement);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var simulation = await _service.SimularConciliacionHistoricaAsync(
            new ConciliacionHistoricaInput(11, movement.Id, "2025-2026"));

        Assert.False(simulation.PuedeConciliar);
        Assert.Equal(DiagnosticoHistoricoEstado.Contabilizada, simulation.Estado);
        Assert.Equal(0m, simulation.Diferencia);
    }

    [Fact]
    public async Task Diagnostico_historico_marca_posible_duplicidad_de_evidencia()
    {
        _db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = 11,
                Type = VacationMovementType.Compensacion,
                Bag = VacationMovementBag.Legales,
                Period = null,
                Date = new DateOnly(2025, 6, 1),
                Days = -15m,
                SourceRecordKey = VacationOpeningComponent.Suspense,
                PostingKey = "Opening:Suspense:11",
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = 11,
                Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.Legales,
                Period = "2025-2026",
                Date = new DateOnly(2025, 6, 1),
                Days = -15m,
                SourceRecordKey = "C4Evidence:Neto",
                PostingKey = "C4Evidence:11:2025-2026:Legales:Neto",
                State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var diagnostics = await _service.GetDiagnosticoHistoricoAsync(11);

        Assert.Equal(2, diagnostics.Count(row => row.Estado == DiagnosticoHistoricoEstado.PosibleDuplicidad));
    }
}
