using ClosedXML.Excel;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.MasterData;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Tests;

/// <summary>
/// Capa 1 (reset 4 capas): verifica que el importador guarda el Excel <b>crudo</b>, sin fusionar
/// las bolsas "Legales" y "Legales vencidas", con los decimales intactos y el DNI resuelto.
/// </summary>
public sealed class ReporteExcelImportServiceTests : IAsyncLifetime
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 18, 15, 0, 0, TimeSpan.Zero));
    private readonly string _tempDir = Path.Combine(AppContext.BaseDirectory, $"tmp-reporte-excel-{Guid.NewGuid():N}");
    private readonly string _excelPath = Path.Combine(AppContext.BaseDirectory, $"reporte-{Guid.NewGuid():N}.xlsx");
    private string? _originalTemp;
    private string? _originalTmp;
    private SqliteConnection _connection = null!;
    private IbrDbContext _db = null!;
    private TestDbContextFactory _factory = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDir);
        _originalTemp = Environment.GetEnvironmentVariable("TEMP");
        _originalTmp = Environment.GetEnvironmentVariable("TMP");
        Environment.SetEnvironmentVariable("TEMP", _tempDir);
        Environment.SetEnvironmentVariable("TMP", _tempDir);

        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.Now);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _factory = new TestDbContextFactory(options);
        _db = new IbrDbContext(options);
        await _db.Database.EnsureCreatedAsync();

        _db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Peru", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        _db.Employees.AddRange(
            new Employee { EmployeeId = 10, CompanyId = 2, DocumentNumber = "07000001", FullName = "Sintetico Uno", Email = "sintetico1@example.test", Status = "activo" },
            new Employee { EmployeeId = 11, CompanyId = 2, DocumentNumber = "07000002", FullName = "Sintetico Dos", Email = "sintetico2@example.test", Status = "activo" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (File.Exists(_excelPath)) File.Delete(_excelPath);
        Environment.SetEnvironmentVariable("TEMP", _originalTemp);
        Environment.SetEnvironmentVariable("TMP", _originalTmp);
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Import_keeps_every_excel_row_raw_without_merging_bags()
    {
        CreateWorkbook();
        var service = CreateService();

        var result = await service.ImportarCrudoAsync(new DateOnly(2026, 11, 18));

        Assert.Equal(4, result.FilasInsertadas);
        // El empleado sintético 7000001 (DNI 07000001) tiene dos bolsas distintas: se guardan las dos, no se fusionan.
        var ana = await _db.ReporteExcels
            .Where(r => r.DocumentCanonical == "7000001")
            .OrderBy(r => r.BagType)
            .ToListAsync();
        Assert.Equal(2, ana.Count);
        Assert.Contains(ana, r => r.BagType == "Legales");
        Assert.Contains(ana, r => r.BagType == "Legales vencidas");

        var legales = ana.Single(r => r.BagType == "Legales");
        Assert.Equal(10, legales.EmployeeId);                       // DNI resuelto al activo
        Assert.Equal(30m, legales.EarnedDays);
        Assert.Equal(5m, legales.TakenDays);
        Assert.Equal(2m, legales.AdvancedDays);                     // Adelantadas pasa intacta
        Assert.Equal(23m, legales.PendingBalance);                  // Saldo pasa intacto (sin recalcular)
        Assert.Equal(new DateOnly(2024, 1, 1), legales.PeriodStartDate);
        Assert.Equal(new DateOnly(2024, 12, 31), legales.PeriodEndDate);
        Assert.Equal(new DateOnly(2025, 12, 31), legales.MaxUseDate);

        var vencidas = ana.Single(r => r.BagType == "Legales vencidas");
        Assert.Equal(0m, vencidas.EarnedDays);
        Assert.Null(vencidas.PeriodEndDate);                        // el Excel viene vacío en esa celda
    }

    [Fact]
    public async Task Import_leaves_unknown_dni_without_employee_but_still_stores_the_row()
    {
        CreateWorkbook();
        var service = CreateService();

        var result = await service.ImportarCrudoAsync(new DateOnly(2026, 11, 18));

        var suelta = await _db.ReporteExcels.SingleAsync(r => r.DocumentCanonical == "7999999");
        Assert.Null(suelta.EmployeeId);
        Assert.Contains("07999999", result.DnisSinMatch);
    }

    [Fact]
    public async Task Second_import_creates_a_new_lote_and_appends()
    {
        CreateWorkbook();
        var service = CreateService();

        var first = await service.ImportarCrudoAsync(new DateOnly(2026, 11, 18));
        var second = await service.ImportarCrudoAsync(new DateOnly(2026, 12, 18));

        Assert.Equal(1, first.LoteId);
        Assert.Equal(2, second.LoteId);
        Assert.Equal(8, await _db.ReporteExcels.CountAsync());      // 4 + 4, histórico conservado
    }

    [Fact]
    public async Task Preview_reads_without_writing()
    {
        CreateWorkbook();
        var service = CreateService();

        var preview = await service.PrevisualizarAsync();

        Assert.Equal(4, preview.FilasConDni);
        Assert.Equal(1, preview.DnisSinMatchEnEmpleados);           // solo el DNI 07999999 no está en Empleados
        Assert.Equal(0, await _db.ReporteExcels.CountAsync());
    }

    [Fact]
    public async Task Large_synthetic_workbook_loads_into_c1()
    {
        // Sustituye la dependencia del Excel real (data_master.xlsx) por un fixture
        // completamente sintético generado por la propia prueba. Conserva el escenario
        // de volumen y de bolsas distintas que validaba el archivo real.
        const int syntheticRows = 4200;
        var syntheticPath = Path.Combine(_tempDir, "data_master.xlsx");
        CreateLargeWorkbook(syntheticPath, syntheticRows);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ReporteExcelImportService.PathConfigurationKey] = syntheticPath,
            })
            .Build();
        var service = new ReporteExcelImportService(_factory, _clock, configuration, null, _tempDir);

        var result = await service.ImportarCrudoAsync(new DateOnly(2026, 11, 18));

        Assert.Equal(syntheticRows, result.FilasInsertadas);
        Assert.Equal("data_master.xlsx", result.Archivo);
        var bolsas = await _db.ReporteExcels.Select(r => r.BagType).Distinct().ToListAsync();
        Assert.Contains("Legales", bolsas);
        Assert.Contains("Legales vencidas", bolsas);
    }

    private ReporteExcelImportService CreateService()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ReporteExcelImportService.PathConfigurationKey] = _excelPath,
            })
            .Build();
        return new ReporteExcelImportService(_factory, _clock, configuration, null, _tempDir);
    }

    private static void WriteRow(IXLWorksheet sheet, int row, string tipo, string documento, string estado, string nombre,
        string periodo, DateTime? inicio, DateTime? fin, DateTime? maxGoce, string bolsa,
        double ganadas, double tomadas, double compensadas, double adelantadas, double vencidas, double truncas, double saldo)
    {
        object?[] values =
        [
            tipo, documento, "F1", estado, nombre, "Analista", "TI", "CC-100",
            new DateTime(2020, 1, 1), null, periodo, inicio, fin, maxGoce, bolsa,
            ganadas, tomadas, compensadas, adelantadas, vencidas, truncas, saldo,
        ];
        for (var column = 0; column < values.Length; column++)
        {
            var cell = sheet.Cell(row, column + 1);
            switch (values[column])
            {
                case null: break;
                case DateTime date: cell.Value = date; break;
                case double number: cell.Value = number; break;
                default: cell.Value = (string)values[column]!; break;
            }
        }
    }

    private void CreateWorkbook()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Reporte");

        string[] headers =
        [
            "TIPO DE DOCUMENTO", "NÚMERO DOCUMENTO", "CÓDIGO FICHA", "ESTADO", "NOMBRE", "CARGO", "AREA", "CENTRO DE COSTO",
            "FECHA DE INGRESO", "FECHA DE TÉRMINO", "PERIODO", "INICIO DE PERIODO", "FIN DE PERIODO", "MAXIMO GOCE", "TIPO",
            "GANADAS (+)", "TOMADAS (-)", "COMPENSADAS (-)", "ADELANTADAS (-)", "VENCIDAS (-)", "TRUNCAS (+)", "SALDO PENDIENTE",
        ];
        for (var column = 0; column < headers.Length; column++) sheet.Cell(1, column + 1).Value = headers[column];

        // Empleado sintético 70000001: dos bolsas (Legales con días y Legales vencidas vacía).
        // DNI con cero a la izquierda para preservar el escenario de normalización.
        WriteRow(sheet, 2, "DNI", "07000001", "activo", "Sintetico, Uno", "2024-2025",
            new DateTime(2024, 1, 1), new DateTime(2024, 12, 31), new DateTime(2025, 12, 31), "Legales",
            30, 5, 0, 2, 0, 0, 23);
        WriteRow(sheet, 3, "DNI", "07000001", "activo", "Sintetico, Uno", "2024-2025",
            new DateTime(2024, 12, 31), null, null, "Legales vencidas",
            0, 0, 0, 0, 0, 0, 0);
        // DNI que no está en Empleados → EmployeeId null, la fila se conserva igual.
        WriteRow(sheet, 4, "DNI", "07999999", "activo", "Sintetico, Desconocido", "2023-2024",
            new DateTime(2023, 1, 1), new DateTime(2023, 12, 31), new DateTime(2024, 12, 31), "Legales",
            30, 0, 0, 0, 0, 0, 30);
        // Otro activo sin bolsa vencida.
        WriteRow(sheet, 5, "DNI", "07000002", "activo", "Sintetico, Dos", "2024-2025",
            new DateTime(2024, 1, 1), new DateTime(2024, 12, 31), new DateTime(2025, 12, 31), "Legales",
            30, 10, 0, 0, 0, 0, 20);

        workbook.SaveAs(_excelPath);
    }

    private static void CreateLargeWorkbook(string path, int rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Reporte");

        string[] headers =
        [
            "TIPO DE DOCUMENTO", "NÚMERO DOCUMENTO", "CÓDIGO FICHA", "ESTADO", "NOMBRE", "CARGO", "AREA", "CENTRO DE COSTO",
            "FECHA DE INGRESO", "FECHA DE TÉRMINO", "PERIODO", "INICIO DE PERIODO", "FIN DE PERIODO", "MAXIMO GOCE", "TIPO",
            "GANADAS (+)", "TOMADAS (-)", "COMPENSADAS (-)", "ADELANTADAS (-)", "VENCIDAS (-)", "TRUNCAS (+)", "SALDO PENDIENTE",
        ];
        for (var column = 0; column < headers.Length; column++) sheet.Cell(1, column + 1).Value = headers[column];

        for (var i = 0; i < rows; i++)
        {
            var documento = (70000001 + i).ToString();
            var nombre = $"Sintetico {i + 1:D5}";
            var tipo = i % 2 == 0 ? "Legales" : "Legales vencidas";
            WriteRow(sheet, i + 2, "DNI", documento, "activo", nombre, "2024-2025",
                new DateTime(2024, 1, 1), new DateTime(2024, 12, 31), new DateTime(2025, 12, 31), tipo,
                30, 5, 0, 2, 0, 0, 23);
        }

        workbook.SaveAs(path);
    }
}
