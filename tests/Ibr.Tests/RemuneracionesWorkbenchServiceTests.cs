using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ibr.Tests;

public sealed class RemuneracionesWorkbenchServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 15, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;
    private RemuneracionesWorkbenchService _service = null!;
    private int _legalesId;
    private int _vencidasId;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        _db.Employees.AddRange(
            new Employee
            {
                EmployeeId = 10,
                CompanyId = 2,
                FullName = "Ana Perez",
                Email = "ana@example.test",
                DocumentType = "DNI",
                DocumentNumber = "12345678"
            },
            new Employee
            {
                EmployeeId = 11,
                CompanyId = 2,
                FullName = "Luis Torres",
                Email = "luis@example.test",
                DocumentType = "DNI",
                DocumentNumber = "87654321"
            });

        var legales = new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 5m,
            ExpiredDays = 12m,
            PendingBalance = 25m,
            CalculatedAt = Now.UtcDateTime
        };
        var vencidas = new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2024-2025",
            BagType = VacationLedgerCategory.LegalesVencidas,
            EarnedDays = 30m,
            TakenDays = 10m,
            PendingBalance = 8m,
            CalculatedAt = Now.UtcDateTime
        };
        var legales2024 = new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31),
            MaxUseDate = new DateOnly(2025, 1, 1),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 0m,
            CalculatedAt = Now.UtcDateTime
        };
        _db.LedgerFinales.AddRange(legales, vencidas, legales2024);

        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 100,
            EmployeeId = 10,
            StartDate = new DateOnly(2026, 1, 5),
            EndDate = new DateOnly(2026, 1, 9),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime
        });

        await _db.SaveChangesAsync();
        _legalesId = legales.Id;
        _vencidasId = vencidas.Id;
        _db.ChangeTracker.Clear();

        _factory = new TestDbContextFactory(options);
        _service = new RemuneracionesWorkbenchService(
            _factory,
            new AllowAllWriteGuard(),
            new FixedClock(Now),
            NullLogger<RemuneracionesWorkbenchService>.Instance);
    }

    public async Task DisposeAsync()
    {
        _db = null!;
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task SearchEmployees_returns_employee_without_legacy_discrepancies()
    {
        var employees = await _service.SearchEmployeesAsync("ana");

        var employee = Assert.Single(employees);
        Assert.Equal(10, employee.EmployeeId);
        Assert.Equal(0, employee.Discrepancias);
        Assert.False(employee.TieneDiscrepancias);
    }

    [Fact]
    public async Task GetPeriodos_returns_distinct_periods_descending()
    {
        var periods = await _service.GetPeriodosAsync();

        Assert.Equal(["2025-2026", "2024-2025"], periods.Select(period => period.Periodo));
    }

    [Fact]
    public async Task GetEmpleadoDetalle_returns_the_ledger_requests_and_zero_badge_count()
    {
        var detail = await _service.GetEmpleadoDetalleAsync(10, "2025-2026");

        Assert.NotNull(detail);
        Assert.Equal("Ana Perez", detail.Empleado.NombreCompleto);
        Assert.Equal(0, detail.Empleado.Discrepancias);
        Assert.Single(detail.Ledger);
        Assert.Equal(30m, detail.Ledger[0].Ganadas);
        Assert.Single(detail.Solicitudes);
        Assert.Equal(5m, detail.Solicitudes[0].WorkingDays);
    }

    [Fact]
    public async Task GetEmpleadoDetalle_orders_the_ledger_by_period_start_ascending()
    {
        var detail = await _service.GetEmpleadoDetalleAsync(10, null);

        Assert.NotNull(detail);
        Assert.Equal(["2024-2025", "2024-2025", "2025-2026"], detail.Ledger.Select(row => row.Periodo));
    }

    [Fact]
    public async Task Lectores_operativos_ignoran_filas_desactivadas()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.Legales,
            PendingBalance = 99m,
            IsCurrent = false,
            CalculatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();

        var detail = await _service.GetEmpleadoDetalleAsync(10, null);
        Assert.NotNull(detail);
        Assert.DoesNotContain(detail!.Ledger, row => row.Periodo == "2023-2024");

        var periods = await _service.GetPeriodosAsync();
        Assert.DoesNotContain(periods, row =>
            string.Equals(row.Periodo, "2023-2024", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateLedgerCell_rechaza_una_fila_desactivada()
    {
        var inactive = new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2023-2024",
            BagType = VacationLedgerCategory.Legales,
            PendingBalance = 99m,
            IsCurrent = false,
            CalculatedAt = Now.UtcDateTime
        };
        _db.LedgerFinales.Add(inactive);
        await _db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpdateLedgerCellAsync(inactive.Id, new LedgerCellUpdateRequest(LedgerCampos.Ganadas, 1m)));

        Assert.Contains("vigente", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateLedgerCell_rechaza_una_fila_gobernada_por_movimientos()
    {
        _db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 10,
            Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales,
            Period = "2025-2026",
            Date = new DateOnly(2026, 1, 1),
            Days = 30m,
            ReferenceType = VacationMovementReference.Manual,
            State = VacationMovementState.Vigente,
            CreatedBy = "test",
            CreatedAt = Now.UtcDateTime,
        });
        await _db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpdateLedgerCellAsync(_legalesId, new LedgerCellUpdateRequest(LedgerCampos.Ganadas, 1m)));

        Assert.Contains("Vacaciones_Movimientos", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateLedgerCell_changes_the_value_and_stamps_the_calculation()
    {
        var result = await _service.UpdateLedgerCellAsync(
            _legalesId,
            new LedgerCellUpdateRequest(LedgerCampos.Ganadas, 29m));

        Assert.Equal(30m, result.ValorAnterior);
        Assert.Equal(29m, result.ValorNuevo);

        var ledger = await _db.LedgerFinales.AsNoTracking().SingleAsync(row => row.Id == _legalesId);
        Assert.Equal(29m, ledger.EarnedDays);
        Assert.Equal(Now.UtcDateTime, ledger.CalculatedAt);
    }

    [Fact]
    public async Task UpdateLedgerCell_recalculates_saldo_when_truncas_changes()
    {
        await _service.UpdateLedgerCellAsync(
            _legalesId,
            new LedgerCellUpdateRequest(LedgerCampos.Truncas, 26.5m));

        var ledger = await _db.LedgerFinales.AsNoTracking().SingleAsync(row => row.Id == _legalesId);
        Assert.Equal(26.5m, ledger.TruncatedDays);
        Assert.Equal(39.5m, ledger.PendingBalance);
    }

    [Fact]
    public async Task UpdateLedgerCell_recalculates_saldo_of_vencidas_with_acumuladas()
    {
        await _service.UpdateLedgerCellAsync(
            _vencidasId,
            new LedgerCellUpdateRequest(LedgerCampos.Acumuladas, 2m));

        var ledger = await _db.LedgerFinales.AsNoTracking().SingleAsync(row => row.Id == _vencidasId);
        Assert.Equal(22m, ledger.PendingBalance);
    }

    [Fact]
    public async Task UpdateLedgerCell_saldo_edit_keeps_the_manual_value()
    {
        await _service.UpdateLedgerCellAsync(
            _legalesId,
            new LedgerCellUpdateRequest(LedgerCampos.Saldo, 11m));

        var ledger = await _db.LedgerFinales.AsNoTracking().SingleAsync(row => row.Id == _legalesId);
        Assert.Equal(11m, ledger.PendingBalance);
    }

    [Fact]
    public async Task UpdateLedgerCell_rejects_a_non_editable_field()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpdateLedgerCellAsync(_vencidasId, new LedgerCellUpdateRequest("Periodo", 1m)));

        Assert.Contains("no es editable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetEmpleadoDetalle_marks_the_period_columns_managed_by_local_records()
    {
        _db.ConveniosAcumulacion.Add(new ConvenioAcumulacion
        {
            EmployeeId = 10,
            PeriodoAcumulado = "2024-2025",
            DiasAcumulados = 14m,
            FechaDocumento = new DateOnly(2025, 1, 15),
            Estado = "Activo",
            CreatedAt = Now.UtcDateTime
        });
        _db.AcuerdosCompra.Add(new AcuerdoCompra
        {
            EmployeeId = 10,
            PeriodoComprado = "2024-2025",
            DiasComprados = 15m,
            FechaDocumento = new DateOnly(2025, 3, 1),
            Estado = "Aprobado",
            CreatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var detail = await _service.GetEmpleadoDetalleAsync(10, "2024-2025");

        Assert.NotNull(detail);
        Assert.All(detail.Ledger, row =>
        {
            Assert.True(row.TieneConvenioLocal);
            Assert.True(row.TieneCompraLocal);
        });
    }

    [Fact]
    public async Task UpdateLedgerCell_rejects_accumulated_and_compensated_when_a_local_record_exists()
    {
        _db.ConveniosAcumulacion.Add(new ConvenioAcumulacion
        {
            EmployeeId = 10,
            PeriodoAcumulado = "2024-2025",
            DiasAcumulados = 14m,
            FechaDocumento = new DateOnly(2025, 1, 15),
            Estado = "Activo",
            CreatedAt = Now.UtcDateTime
        });
        _db.AcuerdosCompra.Add(new AcuerdoCompra
        {
            EmployeeId = 10,
            PeriodoComprado = "2024-2025",
            DiasComprados = 15m,
            FechaDocumento = new DateOnly(2025, 3, 1),
            Estado = "Aprobado",
            CreatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();

        var legales = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.Legales);
        var vencidas = await _db.LedgerFinales.AsNoTracking().SingleAsync(row =>
            row.EmployeeId == 10 && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.LegalesVencidas);

        var compraLock = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpdateLedgerCellAsync(legales.Id, new LedgerCellUpdateRequest(LedgerCampos.Compensadas, 1m)));
        var convenioLock = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.UpdateLedgerCellAsync(vencidas.Id, new LedgerCellUpdateRequest(LedgerCampos.Acumuladas, 1m)));

        Assert.Contains("Local", compraLock.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Local", convenioLock.Message, StringComparison.OrdinalIgnoreCase);
    }
}
