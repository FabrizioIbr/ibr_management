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
