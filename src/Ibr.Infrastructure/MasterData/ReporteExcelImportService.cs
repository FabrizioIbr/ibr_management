using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Ibr.Application.Auth;
using Ibr.Application.MasterData;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Infrastructure.MasterData;

/// <summary>
/// Capa 1: lee el Excel maestro y guarda sus filas <b>tal cual</b> en <c>Vacaciones_ReporteExcel</c>.
/// No hace cálculos de bolsas, no fusiona "Legales" con "Legales vencidas" y no escribe en las demás
/// capas: una fila del Excel = una fila en la tabla. Solo resuelve el DNI a <c>EmployeeID</c>
/// (nullable) como columna derivada para poder cruzar más adelante.
/// </summary>
public sealed class ReporteExcelImportService : IReporteExcelImportService
{
    public const string DefaultRelativePath = "docs/arquitectura/data_master.xlsx";
    public const string PathConfigurationKey = "MasterData:ExcelPath";

    private static readonly string[] RequiredHeaders = ["NUMERODOCUMENTO", "ESTADO", "NOMBRE"];

    private readonly IDbContextFactory<IbrDbContext> _dbContextFactory;
    private readonly TimeProvider _clock;
    private readonly IConfiguration _configuration;
    private readonly string _contentRoot;
    private readonly IImpersonationWriteGuard? _writeGuard;

    public ReporteExcelImportService(
        IDbContextFactory<IbrDbContext> dbContextFactory,
        TimeProvider clock,
        IConfiguration configuration,
        IImpersonationWriteGuard? writeGuard = null,
        string? contentRootPath = null)
    {
        _dbContextFactory = dbContextFactory;
        _clock = clock;
        _configuration = configuration;
        _writeGuard = writeGuard;
        _contentRoot = string.IsNullOrWhiteSpace(contentRootPath)
            ? Directory.GetCurrentDirectory()
            : contentRootPath;
    }

    public async Task<ReporteExcelPreview> PrevisualizarAsync(CancellationToken cancellationToken = default)
    {
        var path = ResolveExcelPath();
        var fileName = Path.GetFileName(path);
        var read = await Task.Run(() => ReadExcel(path, fileName, cancellationToken), cancellationToken);

        var employeeByDni = await LoadActiveEmployeesByDniAsync(cancellationToken);
        var sinMatch = read.Rows
            .Where(row => row.EmployeeId is null)
            .Select(row => row.DocumentNumber)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new ReporteExcelPreview(
            Archivo: fileName,
            FilasConDni: read.Rows.Count,
            DnisUnicos: read.Rows.Select(row => row.DocumentCanonical).Distinct(StringComparer.Ordinal).Count(),
            DnisSinMatchEnEmpleados: sinMatch.Count,
            MuestraSinMatch: sinMatch.Take(15).ToList());
    }

    public async Task<ReporteExcelImportResult> ImportarCrudoAsync(
        DateOnly fechaCorte,
        CancellationToken cancellationToken = default)
    {
        if (_writeGuard is not null) await _writeGuard.EnsureCanWriteAsync(cancellationToken);
        var path = ResolveExcelPath();
        var fileName = Path.GetFileName(path);

        var read = await Task.Run(() => ReadExcel(path, fileName, cancellationToken), cancellationToken);
        if (read.Rows.Count == 0)
        {
            throw new InvalidDataException($"El archivo «{fileName}» no contiene filas con «NÚMERO DOCUMENTO».");
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = _clock.UtcStamp();

        // Con EnableRetryOnFailure activo, la transacción explícita debe correr dentro de la
        // estrategia de ejecución: si SQL falla de forma transitoria, se reintenta el lote completo.
        var loteId = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // Reintento limpio: se descartan las filas agregadas por el intento anterior fallido.
            db.ChangeTracker.Clear();

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // Lote correlativo. Un lote por inyección: permite reinyectar sin borrar el histórico.
            var lote = (await db.ReporteExcels.AnyAsync(cancellationToken)
                ? await db.ReporteExcels.MaxAsync(report => report.LoteId, cancellationToken)
                : 0) + 1;

            foreach (var row in read.Rows)
            {
                db.ReporteExcels.Add(new VacationReporteExcel
                {
                    LoteId = lote,
                    CutoffDate = fechaCorte,
                    FileName = fileName,
                    ImportedAt = now,
                    ExcelRow = row.ExcelRow,
                    EmployeeId = row.EmployeeId,
                    DocumentCanonical = row.DocumentCanonical,
                    DocumentType = row.DocumentType,
                    DocumentNumber = row.DocumentNumber,
                    FichaCode = row.FichaCode,
                    State = row.State,
                    FullName = row.FullName,
                    JobTitle = row.JobTitle,
                    Area = row.Area,
                    CostCenter = row.CostCenter,
                    HireDate = row.HireDate,
                    TerminationDate = row.TerminationDate,
                    Period = row.Period,
                    PeriodStartDate = row.PeriodStartDate,
                    PeriodEndDate = row.PeriodEndDate,
                    MaxUseDate = row.MaxUseDate,
                    BagType = row.BagType,
                    EarnedDays = row.EarnedDays,
                    TakenDays = row.TakenDays,
                    CompensatedDays = row.CompensatedDays,
                    AdvancedDays = row.AdvancedDays,
                    ExpiredDays = row.ExpiredDays,
                    TruncatedDays = row.TruncatedDays,
                    PendingBalance = row.PendingBalance,
                });
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return lote;
        });

        var conEmpleado = read.Rows.Count(row => row.EmployeeId is not null);
        var sinMatch = read.Rows
            .Where(row => row.EmployeeId is null)
            .Select(row => row.DocumentNumber)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new ReporteExcelImportResult(
            LoteId: loteId,
            FechaCorte: fechaCorte,
            Archivo: fileName,
            ImportadoEl: now,
            FilasInsertadas: read.Rows.Count,
            FilasConEmpleado: conEmpleado,
            FilasSinEmpleado: read.Rows.Count - conEmpleado,
            DnisSinMatch: sinMatch);
    }

    // ----------------------------------------------------------------------
    // Lectura del Excel (cruda). Una fila leída = una fila a insertar.
    // ----------------------------------------------------------------------
    private async Task<Dictionary<string, int>> LoadActiveEmployeesByDniAsync(CancellationToken cancellationToken)
    {
        // Contexto propio: ReadExcel corre en Task.Run (hilo de pool) y esta lectura no debe
        // compartir instancia con otras operaciones del circuito.
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => employee.Status == "activo")
            .Select(employee => new { employee.EmployeeId, employee.DocumentNumber })
            .ToListAsync(cancellationToken);

        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var employee in employees)
        {
            var key = CanonicalDocument(employee.DocumentNumber);
            if (key.Length == 0) continue;
            map.TryAdd(key, employee.EmployeeId); // primer activo con ese documento
        }

        return map;
    }

    private async Task<ExcelReadResult> ReadExcel(string path, string fileName, CancellationToken cancellationToken)
    {
        var employeeByDni = await LoadActiveEmployeesByDniAsync(cancellationToken);

        // ClosedXML es síncrono: se lee a memoria para no bloquear archivo ni crear temporales.
        byte[] bytes;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }

        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheets.FirstOrDefault()
            ?? throw new InvalidDataException($"El archivo «{fileName}» no tiene hojas.");

        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (lastRow < 2 || lastColumn < 1)
        {
            throw new InvalidDataException($"El archivo «{fileName}» está vacío.");
        }

        var (headerRow, headers) = FindHeader(worksheet, lastRow, lastColumn);
        if (headerRow == 0)
        {
            throw new InvalidDataException(
                $"El archivo «{fileName}» no tiene las columnas esperadas: «NÚMERO DOCUMENTO», «ESTADO» y «NOMBRE».");
        }

        int Col(string name) => headers.TryGetValue(name, out var column) ? column : 0;
        string? Text(IXLWorksheet ws, int row, int column) => column > 0 ? CellText(ws.Cell(row, column)) : null;
        DateOnly? Date(IXLWorksheet ws, int row, int column) => column > 0 ? CellDate(ws.Cell(row, column)) : null;
        decimal Number(IXLWorksheet ws, int row, int column) => column > 0 ? CellDecimal(ws.Cell(row, column)) : 0m;

        var documentColumn = headers["NUMERODOCUMENTO"];
        var rows = new List<RawExcelRow>(lastRow - headerRow);

        for (var row = headerRow + 1; row <= lastRow; row++)
        {
            if ((row & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();

            var document = Text(worksheet, row, documentColumn) ?? string.Empty;
            var canonical = CanonicalDocument(document);
            if (canonical.Length == 0) continue; // sin DNI no se puede cruzar; no es una fila de data

            employeeByDni.TryGetValue(canonical, out var resolvedId);

            rows.Add(new RawExcelRow(
                ExcelRow: row,
                EmployeeId: resolvedId == 0 ? null : resolvedId,
                DocumentCanonical: canonical,
                DocumentNumber: document.Trim(),
                DocumentType: Text(worksheet, row, Col("TIPODEDOCUMENTO")),
                FichaCode: Text(worksheet, row, Col("CODIGOFICHA")),
                State: Text(worksheet, row, Col("ESTADO")),
                FullName: Text(worksheet, row, Col("NOMBRE")),
                JobTitle: Text(worksheet, row, Col("CARGO")),
                Area: Text(worksheet, row, Col("AREA")),
                CostCenter: Text(worksheet, row, Col("CENTRODECOSTO")),
                HireDate: Date(worksheet, row, Col("FECHADEINGRESO")),
                TerminationDate: Date(worksheet, row, Col("FECHADETERMINO")),
                Period: Text(worksheet, row, Col("PERIODO")) ?? string.Empty,
                PeriodStartDate: Date(worksheet, row, Col("INICIODEPERIODO")),
                PeriodEndDate: Date(worksheet, row, Col("FINDEPERIODO")),
                MaxUseDate: Date(worksheet, row, Col("MAXIMOGOCE")),
                BagType: Text(worksheet, row, Col("TIPO")) ?? string.Empty,
                EarnedDays: Number(worksheet, row, Col("GANADAS")),
                TakenDays: Number(worksheet, row, Col("TOMADAS")),
                CompensatedDays: Number(worksheet, row, Col("COMPENSADAS")),
                AdvancedDays: Number(worksheet, row, Col("ADELANTADAS")),
                ExpiredDays: Number(worksheet, row, Col("VENCIDAS")),
                TruncatedDays: Number(worksheet, row, Col("TRUNCAS")),
                PendingBalance: Number(worksheet, row, Col("SALDOPENDIENTE"))));
        }

        return new ExcelReadResult(rows);
    }

    private static (int HeaderRow, Dictionary<string, int> Headers) FindHeader(
        IXLWorksheet worksheet, int lastRow, int lastColumn)
    {
        var limit = Math.Min(10, lastRow);
        for (var row = 1; row <= limit; row++)
        {
            var headers = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var column = 1; column <= lastColumn; column++)
            {
                var header = NormalizeText(CellText(worksheet.Cell(row, column)));
                if (header.Length > 0) headers.TryAdd(header, column);
            }

            if (RequiredHeaders.All(headers.ContainsKey)) return (row, headers);
        }

        return (0, new Dictionary<string, int>(StringComparer.Ordinal));
    }

    private static string CellText(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number)
        {
            var number = cell.GetDouble();
            return number >= long.MinValue && number <= long.MaxValue && Math.Floor(number) == number
                ? ((long)number).ToString(CultureInfo.InvariantCulture)
                : number.ToString(CultureInfo.InvariantCulture);
        }

        return cell.GetString().Trim();
    }

    private static DateOnly? CellDate(IXLCell cell)
    {
        if (cell.DataType == XLDataType.DateTime) return DateOnly.FromDateTime(cell.GetDateTime());
        if (cell.DataType == XLDataType.Number)
        {
            var number = cell.GetDouble();
            return number > 0 ? DateOnly.FromDateTime(DateTime.FromOADate(number)) : null;
        }

        var text = cell.GetString().Trim();
        if (text.Length == 0) return null;
        return DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static decimal CellDecimal(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number) return (decimal)cell.GetDouble();
        var text = cell.GetString().Trim();
        return decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? number : 0m;
    }

    /// <summary>Clave del DNI: mayúsculas, sin ceros a la izquierda, espacios, puntos ni guiones.</summary>
    internal static string CanonicalDocument(string? document)
    {
        if (string.IsNullOrWhiteSpace(document)) return string.Empty;
        var raw = document.Trim().TrimStart('\'', '=').Replace(" ", string.Empty).Replace("-", string.Empty);
        if (raw.EndsWith(".0", StringComparison.Ordinal) && raw[..^2].Length > 0 && raw[..^2].All(char.IsDigit))
        {
            raw = raw[..^2];
        }

        var normalized = NormalizeText(raw);
        if (normalized.Length == 0) return string.Empty;
        if (normalized.All(char.IsDigit))
        {
            var trimmed = normalized.TrimStart('0');
            return trimmed.Length == 0 ? "0" : trimmed;
        }

        return normalized;
    }

    /// <summary>Mayúsculas, sin tildes y solo letras/dígitos.</summary>
    internal static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            if (!char.IsLetterOrDigit(character)) continue;
            builder.Append(char.ToUpperInvariant(character));
        }

        return builder.ToString();
    }

    private string ResolveExcelPath()
    {
        var configured = _configuration[PathConfigurationKey];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var value = Environment.ExpandEnvironmentVariables(configured.Trim());
            var configuredPath = Path.IsPathRooted(value)
                ? value
                : Path.GetFullPath(Path.Combine(_contentRoot, value));
            if (File.Exists(configuredPath)) return configuredPath;
            throw new FileNotFoundException($"No existe el Excel configurado en «{PathConfigurationKey}»: {configuredPath}");
        }

        var candidates = new List<string>();
        var directory = _contentRoot;
        for (var level = 0; level < 8 && !string.IsNullOrWhiteSpace(directory); level++)
        {
            candidates.Add(Path.Combine(directory, "docs", "arquitectura", "data_master.xlsx"));
            directory = Path.GetDirectoryName(directory);
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "docs", "arquitectura", "data_master.xlsx"));

        var found = candidates.FirstOrDefault(File.Exists);
        if (found is not null) return found;

        throw new FileNotFoundException(
            $"No se encontró el Excel de la Base Maestra. Configura «{PathConfigurationKey}» con la ruta o colócalo " +
            $"en {DefaultRelativePath}. Rutas probadas: " + string.Join(" | ", candidates.Distinct(StringComparer.OrdinalIgnoreCase)));
    }

    private sealed record ExcelReadResult(IReadOnlyList<RawExcelRow> Rows);

    /// <summary>Fila cruda del Excel, lista para insertar sin transformar.</summary>
    private sealed record RawExcelRow(
        int ExcelRow,
        int? EmployeeId,
        string DocumentCanonical,
        string DocumentNumber,
        string? DocumentType,
        string? FichaCode,
        string? State,
        string? FullName,
        string? JobTitle,
        string? Area,
        string? CostCenter,
        DateOnly? HireDate,
        DateOnly? TerminationDate,
        string Period,
        DateOnly? PeriodStartDate,
        DateOnly? PeriodEndDate,
        DateOnly? MaxUseDate,
        string BagType,
        decimal EarnedDays,
        decimal TakenDays,
        decimal CompensatedDays,
        decimal AdvancedDays,
        decimal ExpiredDays,
        decimal TruncatedDays,
        decimal PendingBalance);
}
