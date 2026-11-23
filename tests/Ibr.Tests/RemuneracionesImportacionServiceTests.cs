using ClosedXML.Excel;
using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

/// <summary>
/// Paso 1 del asistente de importación: valida las 22 columnas exactas, guarda el lote de staging y
/// devuelve el diff contra la versión vigente (C4 o, en su defecto, el último lote de C1).
/// </summary>
public sealed class RemuneracionesImportacionServiceTests : IAsyncLifetime
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));
    private readonly string _tempDir = Path.Combine(AppContext.BaseDirectory, $"tmp-importacion-{Guid.NewGuid():N}");
    private string? _originalTemp;
    private string? _originalTmp;
    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;

    private static readonly string[] Headers =
    [
        "TIPO DE DOCUMENTO", "NÚMERO DOCUMENTO", "CÓDIGO FICHA", "ESTADO", "NOMBRE", "CARGO", "AREA", "CENTRO DE COSTO",
        "FECHA DE INGRESO", "FECHA DE TÉRMINO", "PERIODO", "INICIO DE PERIODO", "FIN DE PERIODO", "MAXIMO GOCE", "TIPO",
        "GANADAS (+)", "TOMADAS (-)", "COMPENSADAS (-)", "ADELANTADAS (-)", "VENCIDAS (-)", "TRUNCAS (+)", "SALDO PENDIENTE",
    ];

    public async Task InitializeAsync()
    {
        // ClosedXML/OpenXml crea un temporal incluso al leer un stream; se aísla en una carpeta propia.
        Directory.CreateDirectory(_tempDir);
        _originalTemp = Environment.GetEnvironmentVariable("TEMP");
        _originalTmp = Environment.GetEnvironmentVariable("TMP");
        Environment.SetEnvironmentVariable("TEMP", _tempDir);
        Environment.SetEnvironmentVariable("TMP", _tempDir);

        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getdate", () => DateTime.Now);

        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _factory = new TestDbContextFactory(options);
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Peru", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        _db.Employees.Add(new Employee
        {
            EmployeeId = 10,
            CompanyId = 2,
            DocumentNumber = "076985138",
            FullName = "Erick Prueba",
            Email = "erick@example.test",
            Status = "activo",
            HireDate = new DateOnly(2026, 1, 10),
        });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        Environment.SetEnvironmentVariable("TEMP", _originalTemp);
        Environment.SetEnvironmentVariable("TMP", _originalTmp);
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Preview_rejects_workbook_with_missing_columns()
    {
        var workbook = BuildWorkbook(Headers[..^1], includeRow: true);

        var service = CreateService();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.PrevisualizarAsync(new ImportacionArchivo(workbook, "reporte.xlsx"),
                new DateOnly(2026, 11, 23), "tester"));
    }

    [Fact]
    public async Task Preview_detects_changed_earned_days_against_ledger()
    {
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2020-2021",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 0m,
            CalculatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();

        var workbook = BuildWorkbook(Headers, includeRow: true, ganadas: 30, saldo: 30);
        var service = CreateService();

        var result = await service.PrevisualizarAsync(
            new ImportacionArchivo(workbook, "reporte.xlsx"),
            new DateOnly(2026, 11, 23),
            "tester");

        Assert.Equal(1, result.FilasLeidas);
        Assert.Equal(0, result.FilasSinEmpleado);
        var cambio = result.Cambios.Single(diff =>
            diff.Campo == "Ganadas" && diff.EmployeeId == 10 && diff.Periodo == "2020-2021");
        Assert.Equal(0m, cambio.ValorActual);
        Assert.Equal(30m, cambio.ValorNuevo);
        Assert.Equal("Legales", cambio.TipoBolsa);

        // El lote quedó en staging como Borrador, con sus filas crudas.
        var lote = await _db.StgLotes.SingleAsync();
        Assert.Equal(VacationStgLoteEstado.Borrador, lote.Estado);
        Assert.Single(await _db.StgReporteExcels.ToListAsync());
    }

    [Fact]
    public async Task Preview_rejects_compensated_days_in_legales_vencidas()
    {
        var workbook = BuildWorkbook(Headers, includeRow: true, tipo: "Legales vencidas", compensadas: 2);
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.PrevisualizarAsync(new ImportacionArchivo(workbook, "reporte.xlsx"),
                new DateOnly(2026, 11, 23), "tester"));

        Assert.Contains("Legales vencidas", exception.Message);
        Assert.Contains("Compensados", exception.Message);
    }

    [Fact]
    public async Task Mapeo_fifo_clasifica_adelantada_y_legal_sin_sumar_dias()
    {
        var loteId = await SeedLoteAsync(takenDays: 9m, advancedDays: 7m);
        _db.VacationRequests.AddRange(
            new VacationRequest
            {
                VacationId = 1, EmployeeId = 10, StartDate = new DateOnly(2026, 5, 1),
                EndDate = new DateOnly(2026, 5, 7), CalendarDays = 7m, WorkingDays = 5m, Status = "approved",
            },
            new VacationRequest
            {
                VacationId = 2, EmployeeId = 10, StartDate = new DateOnly(2027, 2, 1),
                EndDate = new DateOnly(2027, 2, 2), CalendarDays = 2m, WorkingDays = 2m, Status = "approved",
            });
        await _db.SaveChangesAsync();

        var service = CreateService();
        var result = await service.MapearSolicitudesAsync(loteId);

        Assert.Equal(1, result.Empleados);
        var empleado = result.Detalle.Single();
        Assert.Equal(9m, empleado.DiasTomadas);
        Assert.Equal(2, empleado.SolicitudesMapeadas);
        Assert.Equal(7m, empleado.DiasAdelantadas);
        Assert.Equal(2m, empleado.DiasLegales);
        Assert.Equal(0, empleado.SolicitudesPendientes);
        // Golden rule: Adelantadas es subconjunto de Tomadas; se consumen 9, no 16.
        Assert.Equal(9m, empleado.DiasAdelantadas + empleado.DiasLegales);
        Assert.Contains("9 días en Tomadas", empleado.Resumen);
        Assert.Contains("7 días Adelantadas", empleado.Resumen);
        Assert.Contains("2 días Legales", empleado.Resumen);

        _db.ChangeTracker.Clear();
        var solicitudes = await _db.VacationRequests.AsNoTracking().OrderBy(item => item.VacationId).ToListAsync();
        Assert.All(solicitudes, item => Assert.Equal(VacationRequestMapeoEstado.Mapeada, item.EstadoMapeo));
        Assert.Equal(2, await _db.StgMapeoSolicitudes.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task Mapeo_deja_pendiente_el_sobrante_cuando_el_periodo_ya_cubrio_sus_tomadas()
    {
        var loteId = await SeedLoteAsync(takenDays: 5m, advancedDays: 0m);
        _db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 3, EmployeeId = 10, StartDate = new DateOnly(2026, 5, 1),
            EndDate = new DateOnly(2026, 5, 7), CalendarDays = 7m, WorkingDays = 5m, Status = "approved",
        });
        await _db.SaveChangesAsync();

        var service = CreateService();
        var result = await service.MapearSolicitudesAsync(loteId);

        var empleado = Assert.Single(result.Detalle);
        Assert.Equal(0, empleado.SolicitudesMapeadas);
        Assert.Equal(1, empleado.SolicitudesPendientes);
        Assert.Equal(7m, empleado.DiasPendientes);
        Assert.Contains("1 solicitud pendiente por asignar (7 días)", empleado.Resumen);
    }

    private async Task<int> SeedLoteAsync(decimal takenDays, decimal advancedDays)
    {
        var lote = new VacationStgLote
        {
            FechaCorte = new DateOnly(2026, 11, 23),
            NombreArchivo = "reporte.xlsx",
            HashArchivo = "HASH",
            ImportadoPor = "tester",
            Estado = VacationStgLoteEstado.Borrador,
            ImportadoEl = DateTime.UtcNow,
        };
        _db.StgLotes.Add(lote);
        await _db.SaveChangesAsync();

        _db.StgReporteExcels.Add(new VacationStgReporteExcel
        {
            LoteId = lote.Id,
            FilaExcel = 2,
            EmployeeId = 10,
            DocumentCanonical = "76985138",
            DocumentNumber = "076985138",
            FullName = "Erick Prueba",
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 10),
            PeriodEndDate = new DateOnly(2027, 1, 9),
            HireDate = new DateOnly(2026, 1, 10),
            BagType = "Legales",
            EarnedDays = 30m,
            TakenDays = takenDays,
            AdvancedDays = advancedDays,
        });
        await _db.SaveChangesAsync();
        return lote.Id;
    }

    [Fact]
    public async Task Validar_compras_marca_error_cuando_no_hay_acuerdo()
    {
        var loteId = await CreateLoteAsync();
        var row = await AddStagingRowAsync(loteId, compensated: 5m);

        var result = await CreateService().ValidarComprasAsync(loteId);

        Assert.Equal(1, result.FilasRevisadas);
        Assert.Equal(0, result.FilasCorrectas);
        Assert.Equal(1, result.FilasConError);
        Assert.Equal(row.Id, result.Errores.Single().StagingId);

        _db.ChangeTracker.Clear();
        var saved = await _db.StgReporteExcels.AsNoTracking().SingleAsync(item => item.Id == row.Id);
        Assert.Equal(VacationStgValidationStatus.ErrorCompra, saved.ValidationStatus);
        Assert.Contains("acuerdo", saved.ValidationDetail);
    }

    [Fact]
    public async Task Validar_compras_permite_continuar_cuando_el_acuerdo_coincide()
    {
        var loteId = await CreateLoteAsync();
        await AddStagingRowAsync(loteId, compensated: 5m);
        _db.AcuerdosCompra.Add(new AcuerdoCompra
        {
            EmployeeId = 10,
            PeriodoComprado = "2026-2027",
            DiasComprados = 5m,
            MontoPagado = 100m,
            FechaDocumento = new DateOnly(2026, 5, 1),
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();

        var result = await CreateService().ValidarComprasAsync(loteId);

        Assert.Equal(1, result.FilasRevisadas);
        Assert.Equal(1, result.FilasCorrectas);
        Assert.Equal(0, result.FilasConError);

        _db.ChangeTracker.Clear();
        var saved = await _db.StgReporteExcels.AsNoTracking().SingleAsync();
        Assert.Equal(VacationStgValidationStatus.Ok, saved.ValidationStatus);
    }

    [Fact]
    public async Task Procesar_acumuladas_mueve_los_dias_y_deja_evidencia()
    {
        var loteId = await CreateLoteAsync();
        var row = await AddStagingRowAsync(loteId, bagType: "Legales vencidas", expired: 4m);

        var result = await CreateService().ProcesarAcumuladasAsync(loteId, [row.Id]);

        Assert.Equal(1, result.FilasConvertidas);
        Assert.Equal(4m, result.DiasConvertidos);

        _db.ChangeTracker.Clear();
        var saved = await _db.StgReporteExcels.AsNoTracking().SingleAsync(item => item.Id == row.Id);
        Assert.True(saved.IsAccumulatedConverted);
        Assert.Equal(4m, saved.AccumulatedDays);

        var evidence = await _db.Conciliaciones.AsNoTracking().SingleAsync();
        Assert.Equal(VacationConciliationStatus.Manual, evidence.Status);
        Assert.Contains("\"loteId\"", evidence.EvidenceJson);
        Assert.Contains("\"diasAcumuladasNuevo\":4", evidence.EvidenceJson);
    }

    [Fact]
    public async Task Publicar_marca_la_version_anterior_como_no_vigente_e_inserta_la_nueva()
    {
        var loteId = await CreateLoteAsync();
        await AddStagingRowAsync(loteId, taken: 9m);
        _db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10,
            Period = "2025-2026",
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            CalculatedAt = DateTime.UtcNow,
            IsCurrent = true,
        });
        await _db.SaveChangesAsync();

        var result = await CreateService().PublicarAsync(loteId);

        Assert.Equal(1, result.EmpleadosActualizados);
        Assert.Equal(1, result.FilasInsertadas);

        _db.ChangeTracker.Clear();
        var ledger = await _db.LedgerFinales.AsNoTracking().ToListAsync();
        Assert.Single(ledger, item => item.IsCurrent && item.SourceLoteId == loteId);
        Assert.Single(ledger, item => !item.IsCurrent && item.SourceLoteId is null);
        var lote = await _db.StgLotes.AsNoTracking().SingleAsync(item => item.Id == loteId);
        Assert.Equal(VacationStgLoteEstado.Publicado, lote.Estado);
    }

    [Fact]
    public async Task Publicar_bloquea_el_lote_si_hay_error_compra()
    {
        var loteId = await CreateLoteAsync();
        var row = await AddStagingRowAsync(loteId, compensated: 5m);
        row.ValidationStatus = VacationStgValidationStatus.ErrorCompra;
        await _db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateService().PublicarAsync(loteId));

        _db.ChangeTracker.Clear();
        var lote = await _db.StgLotes.AsNoTracking().SingleAsync(item => item.Id == loteId);
        Assert.Equal(VacationStgLoteEstado.Borrador, lote.Estado);
    }

    private async Task<int> CreateLoteAsync()
    {
        var lote = new VacationStgLote
        {
            FechaCorte = new DateOnly(2026, 11, 23),
            NombreArchivo = "reporte.xlsx",
            HashArchivo = "HASH",
            ImportadoPor = "tester",
            Estado = VacationStgLoteEstado.Borrador,
            ImportadoEl = DateTime.UtcNow,
        };
        _db.StgLotes.Add(lote);
        await _db.SaveChangesAsync();
        return lote.Id;
    }

    private async Task<VacationStgReporteExcel> AddStagingRowAsync(
        int loteId,
        string bagType = "Legales",
        decimal taken = 0m,
        decimal compensated = 0m,
        decimal expired = 0m)
    {
        var row = new VacationStgReporteExcel
        {
            LoteId = loteId,
            FilaExcel = 2,
            EmployeeId = 10,
            DocumentCanonical = "76985138",
            DocumentNumber = "076985138",
            FullName = "Erick Prueba",
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 10),
            PeriodEndDate = new DateOnly(2027, 1, 9),
            HireDate = new DateOnly(2026, 1, 10),
            BagType = bagType,
            EarnedDays = 30m,
            TakenDays = taken,
            CompensatedDays = compensated,
            ExpiredDays = expired,
        };
        _db.StgReporteExcels.Add(row);
        await _db.SaveChangesAsync();
        return row;
    }

    private RemuneracionesImportacionService CreateService() => new(_factory, _clock);

    private static MemoryStream BuildWorkbook(
        IReadOnlyList<string> headers,
        bool includeRow,
        string tipo = "Legales",
        double ganadas = 30,
        double compensadas = 0,
        double saldo = 0)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Reporte");
        for (var column = 0; column < headers.Count; column++) sheet.Cell(1, column + 1).Value = headers[column];

        if (includeRow)
        {
            object?[] values =
            [
                "DNI", "076985138", "F1", "activo", "Erick Prueba", "Analista", "TI", "CC-100",
                new DateTime(2020, 1, 1), null, "2020-2021", new DateTime(2020, 1, 1), new DateTime(2021, 12, 31),
                new DateTime(2022, 12, 31), tipo,
                ganadas, 0d, compensadas, 0d, 0d, 0d, saldo,
            ];
            for (var column = 0; column < values.Length; column++)
            {
                var cell = sheet.Cell(2, column + 1);
                switch (values[column])
                {
                    case null: break;
                    case DateTime date: cell.Value = date; break;
                    case double number: cell.Value = number; break;
                    default: cell.Value = (string)values[column]!; break;
                }
            }
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }
}
