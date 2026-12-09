using Ibr.Application.Buk;
using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Vacations;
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
    private VacationLedgerConsolidatorService _consolidator = null!;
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
                FullName = "Ana Pérez",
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

        _db.Conciliaciones.AddRange(
            new VacationConciliacion
            {
                EmployeeId = 10,
                Period = "2025-2026",
                Concept = FiltrosConciliacion.Legales,
                DaysC1 = 30m,
                DaysC3 = 29m,
                Delta = 1m,
                Status = VacationConciliationStatus.Pending,
                Detail = "F1 Legales",
                Date = Now.UtcDateTime
            },
            new VacationConciliacion
            {
                EmployeeId = 10,
                Period = "2025-2026",
                Concept = FiltrosConciliacion.Compras,
                DaysC2 = 3m,
                DaysC3 = 0m,
                Delta = 3m,
                Status = VacationConciliationStatus.Pending,
                Detail = "F4 Compras",
                Date = Now.UtcDateTime
            });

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

        var clock = new FixedClock(Now);
        _factory = new TestDbContextFactory(options);
        _consolidator = new VacationLedgerConsolidatorService(_factory, new AllowAllWriteGuard(), clock);
        _service = new RemuneracionesWorkbenchService(
            _factory,
            new NoopVacationSync(),
            _consolidator,
            new AllowAllWriteGuard(),
            clock,
            NullLogger<RemuneracionesWorkbenchService>.Instance);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task SearchEmployees_returns_the_discrepancy_count()
    {
        var employees = await _service.SearchEmployeesAsync("ana");

        var employee = Assert.Single(employees);
        Assert.Equal(10, employee.EmployeeId);
        Assert.Equal(2, employee.Discrepancias);
        Assert.True(employee.TieneDiscrepancias);
    }

    [Fact]
    public async Task GetPeriodos_returns_distinct_periods_descending()
    {
        var periods = await _service.GetPeriodosAsync();

        Assert.Equal(["2025-2026", "2024-2025"], periods.Select(period => period.Periodo));
    }

    [Fact]
    public async Task GetEmpleadoDetalle_returns_the_ledger_requests_and_badge_count()
    {
        var detail = await _service.GetEmpleadoDetalleAsync(10, "2025-2026");

        Assert.NotNull(detail);
        Assert.Equal("Ana Pérez", detail.Empleado.NombreCompleto);
        Assert.Equal(2, detail.Empleado.Discrepancias);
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
    public void ConciliacionMensajes_compras_explains_the_local_purchase_and_the_missing_days()
    {
        var message = ConciliacionMensajes.Detalle("Compras", "2024-2025", 3m, 1m, 15m, 14m);

        Assert.Contains("compra de 15 días", message);
        Assert.Contains("Buk solo refleja 1", message);
        Assert.Contains("Faltan 14 días", message);
        Assert.Contains("Acción requerida", message);
        Assert.DoesNotContain("Def8", message);
        Assert.DoesNotContain("C4", message);
    }

    [Fact]
    public void ConciliacionMensajes_acumulaciones_explains_the_difference_in_business_language()
    {
        var message = ConciliacionMensajes.Detalle("Acumulaciones", "2024-2025", 11m, null, 14m, -3m);

        Assert.Contains("convenio de acumulación de 14 días", message);
        Assert.Contains("Excel original decía 11", message);
        Assert.Contains("diferencia de 3 días", message);
        Assert.Contains("Acción requerida", message);
        Assert.DoesNotContain("C4", message);
    }

    [Fact]
    public void ConciliacionMensajes_legales_and_solicitudes_use_clear_labels()
    {
        var legales = ConciliacionMensajes.Detalle("Legales", "2024-2025", 60m, 58m, null, -2m);
        var solicitudes = ConciliacionMensajes.Detalle("Solicitudes", "TOTAL", 158m, 150m, null, -8m);

        Assert.Contains("días Ganados", legales);
        Assert.Contains("60", legales);
        Assert.Contains("58", legales);
        Assert.Contains("Acción requerida", legales);

        Assert.Contains("solicitudes en Buk (150 días)", solicitudes);
        Assert.Contains("Excel original (158 días)", solicitudes);
        Assert.Contains("Acción requerida", solicitudes);
    }

    [Fact]
    public async Task GetConciliacion_replaces_technical_details_with_business_messages()
    {
        var conciliation = await _service.GetConciliacionAsync(10);

        Assert.NotNull(conciliation);
        var legales = Assert.Single(conciliation.Filtros.Single(filter => filter.Key == FiltrosConciliacion.Legales).Filas);
        var compras = Assert.Single(conciliation.Filtros.Single(filter => filter.Key == FiltrosConciliacion.Compras).Filas);

        Assert.Contains("Acción requerida", legales.Detalle);
        Assert.DoesNotContain("F1 Legales", legales.Detalle);
        Assert.Contains("compra de 3 días", compras.Detalle);
        Assert.Contains("Acción requerida", compras.Detalle);
    }

    [Fact]
    public async Task GetConciliacion_builds_the_five_filters_and_enables_delete_only_when_empty()
    {
        var conciliation = await _service.GetConciliacionAsync(10);

        Assert.NotNull(conciliation);
        Assert.Equal(5, conciliation.Filtros.Count);
        Assert.Equal(2, conciliation.Total);
        Assert.False(conciliation.PuedeEliminarAuditoria);
        Assert.Equal(1, conciliation.Filtros.Single(filter => filter.Key == FiltrosConciliacion.Legales).Total);
        Assert.Equal(1, conciliation.Filtros.Single(filter => filter.Key == FiltrosConciliacion.Compras).Total);
        Assert.True(conciliation.Filtros.Single(filter => filter.Key == FiltrosConciliacion.Solicitudes).Cuadra);
    }

    [Fact]
    public async Task GetConciliacionPorFiltro_returns_the_employee_name()
    {
        var compras = await _service.GetConciliacionPorFiltroAsync(FiltrosConciliacion.Compras);

        Assert.Equal(1, compras.Total);
        var row = Assert.Single(compras.Filas);
        Assert.Equal("Ana Pérez", row.NombreCompleto);
        Assert.Equal(3m, row.Delta);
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
        // Ganadas 30 − Tomadas 5 − Vencidas 12 + Truncas 26.5 (Adelantadas no entra en el Saldo).
        Assert.Equal(39.5m, ledger.PendingBalance);
    }

    [Fact]
    public async Task UpdateLedgerCell_recalculates_saldo_of_vencidas_with_acumuladas()
    {
        await _service.UpdateLedgerCellAsync(
            _vencidasId,
            new LedgerCellUpdateRequest(LedgerCampos.Acumuladas, 2m));

        var ledger = await _db.LedgerFinales.AsNoTracking().SingleAsync(row => row.Id == _vencidasId);
        // Vencidas: Ganadas 30 − Tomadas 10 − Compensadas 0 + Acumuladas 2.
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
    public async Task DeleteAuditoria_removes_every_conciliation_row_of_the_employee()
    {
        var result = await _service.DeleteAuditoriaAsync(10);

        Assert.Equal(2, result.Eliminados);
        Assert.Empty(await _db.Conciliaciones.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task AuditarEmpleadoContraC4_leaves_zero_discrepancies_when_ApiBuk_matches_the_history()
    {
        _db.PeriodosApiBuk.AddRange(
            new VacationApiBuk
            {
                EmployeeId = 10,
                VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2025, 1, 1),
                EarnedDays = 30m,
                IsProportional = false,
                Compensated = false,
                SyncedAt = Now.UtcDateTime
            },
            new VacationApiBuk
            {
                EmployeeId = 10,
                VacationDefinitionId = 16,
                PeriodStartDate = new DateOnly(2025, 1, 1),
                EarnedDays = 12m,
                IsProportional = false,
                Compensated = false,
                SyncedAt = Now.UtcDateTime
            });
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 101,
            EmployeeId = 10,
            StartDate = new DateOnly(2026, 2, 2),
            EndDate = new DateOnly(2026, 2, 13),
            CalendarDays = 10m,
            WorkingDays = 10m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _consolidator.AuditarEmpleadoContraC4Async(10);

        Assert.Equal(0, result.TotalFilas);
        Assert.Empty(await _db.Conciliaciones.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task SyncEmployee_syncs_then_audits_against_C4_and_returns_the_remaining_count()
    {
        var connection = new IntegrationConnection
        {
            ConnectionName = "Buk Principal",
            Provider = IntegrationProvider.Buk,
            BaseUrl = "https://buk.example.test",
            AuthType = IntegrationAuthType.ApiKeyHeader,
            SecretKey = "Integrations:Buk:Main:Token",
            IsEnabled = true,
            CreatedAt = Now.UtcDateTime
        };
        _db.IntegrationConnections.Add(connection);
        _db.IntegrationEndpoints.Add(new IntegrationEndpoint
        {
            Connection = connection,
            Code = "vacations",
            Path = "vacations",
            IsEnabled = true,
            AllowManualRun = true,
            CreatedAt = Now.UtcDateTime
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var result = await _service.SyncEmployeeAsync(10);

        Assert.True(result.Success);
        Assert.Equal("Empleado sincronizado y auditado", result.Message);
        Assert.Equal(3, result.DiscrepanciasRestantes);
    }

    [Fact]
    public async Task Saving_a_convenio_updates_the_ledger_that_the_workbench_reads()
    {
        // La reproyección exige identidad laboral/período inequívoca en las filas C4.
        await using (var seed = await _factory.CreateDbContextAsync())
        {
            var employee = await seed.Employees.SingleAsync(row => row.EmployeeId == 10);
            employee.HireDate = new DateOnly(2024, 1, 1);
            foreach (var row in await seed.LedgerFinales.Where(item => item.EmployeeId == 10).ToListAsync())
            {
                row.VinculoLaboralId = "BUK:10:2024-01-01";
                row.EarningPeriodId = row.Period;
                row.PeriodStartDate ??= row.Period == "2024-2025"
                    ? new DateOnly(2024, 1, 1) : new DateOnly(2025, 1, 1);
                row.PeriodEndDate ??= row.PeriodStartDate.Value.AddYears(1).AddDays(-1);
            }
            await seed.SaveChangesAsync();
        }

        var remuneration = new RemuneracionesService(_factory, new AllowAllWriteGuard(), new FixedClock(Now));

        var saved = await remuneration.SaveConvenioAsync(new ConvenioAcumulacionInput(
            null, 10, "2024-2025", 8m, new DateOnly(2025, 1, 15), true, true, "Activo"));
        Assert.True(saved.Succeeded, saved.Error);

        var detail = await _service.GetEmpleadoDetalleAsync(10, "2024-2025");
        Assert.NotNull(detail);
        var vencidas = Assert.Single(detail.Ledger, row => row.Bolsa == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(8m, vencidas.Acumuladas);
        Assert.Equal(new DateOnly(2026, 1, 1), vencidas.MaximoGoce);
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

        Assert.Contains("Gestión Local", compraLock.Message, StringComparison.Ordinal);
        Assert.Contains("Gestión Local", convenioLock.Message, StringComparison.Ordinal);
    }

    private sealed class NoopVacationSync : IVacationSyncService
    {
        public Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationSyncResult(0, 0));

        public Task<VacationSyncResult> SyncEmployeeAsync(
            int connectionId,
            int employeeId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationSyncResult(1, 2));

        public Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
