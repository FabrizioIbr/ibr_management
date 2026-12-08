using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Ibr.Application.Remuneraciones;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>Evidencia complementaria leída de los Excel (no es un acuerdo ni un convenio).</summary>
public sealed record EvidenciaFuenteHistoricaDto(
    string Tipo,
    string Documento,
    string Periodo,
    decimal Dias,
    string Archivo,
    string Hoja,
    int Fila);

/// <summary>Conflicto detectado entre dos fuentes para el mismo documento y período.</summary>
public sealed record ConflictoFuenteHistoricaDto(string Tipo, string Documento, string Periodo, string Detalle);

public sealed record HistoricalSourceData(
    IReadOnlyList<RegistroFuenteHistoricaDto> Compras,
    IReadOnlyList<RegistroFuenteHistoricaDto> ComprasOriginales,
    IReadOnlyList<RegistroFuenteHistoricaDto> Acumulaciones,
    IReadOnlyList<RegistroFuenteHistoricaDto> AcumulacionesOriginales,
    IReadOnlyList<EvidenciaFuenteHistoricaDto> Evidencia,
    IReadOnlyList<ConflictoFuenteHistoricaDto> Conflictos,
    int EvidenciaDiariaSheet2Registros,
    decimal EvidenciaDiariaSheet2Dias,
    IReadOnlyList<string> Advertencias);

/// <summary>
/// Lector de solo lectura de los Excel maestros. Reutiliza ClosedXML (ya usado por el importador de
/// reportes) y no escribe ni crea un segundo subsistema de importación.
/// </summary>
public static class VacationHistoricalSourceReader
{
    public const string MacroFile = "macro_indemnizable.xlsm";
    public const string AcumuladasFile = "vacaciones_acumuladas_compensadas.xlsx";
    private const string MacroRelative = "docs/arquitectura/macro_indemnizable.xlsm";
    private const string AcumuladasRelative = "docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx";

    public static HistoricalSourceData Read(string? contentRootPath)
    {
        var warnings = new List<string>();
        var macroPath = ResolvePath(contentRootPath, MacroRelative);
        var acumuladasPath = ResolvePath(contentRootPath, AcumuladasRelative);
        if (macroPath is null) warnings.Add($"No se encontró {MacroRelative}.");
        if (acumuladasPath is null) warnings.Add($"No se encontró {AcumuladasRelative}.");

        var comprasOriginales = new List<RegistroFuenteHistoricaDto>();
        var acumulacionesOriginales = new List<RegistroFuenteHistoricaDto>();
        var evidencia = new List<EvidenciaFuenteHistoricaDto>();
        var conflictos = new List<ConflictoFuenteHistoricaDto>();
        var sheet2Registros = 0;
        var sheet2Dias = 0m;

        if (macroPath is not null)
        {
            using var workbook = OpenWorkbook(macroPath, warnings);
            if (workbook is not null)
            {
                ReadSheet1(workbook, comprasOriginales, acumulacionesOriginales, warnings);
                ReadAcVn(workbook, evidencia, warnings);
                ReadIndPendientes(workbook, evidencia, warnings);
                (sheet2Registros, sheet2Dias) = ReadSheet2Evidence(workbook, warnings);
            }
        }

        if (acumuladasPath is not null)
        {
            using var workbook = OpenWorkbook(acumuladasPath, warnings);
            if (workbook is not null)
                ReadAcumuladas(workbook, comprasOriginales, acumulacionesOriginales, warnings);
        }

        var compras = Deduplicate(comprasOriginales, prefer: ComprasPreference, out var comprasDuplicadas);
        var acumulaciones = Deduplicate(acumulacionesOriginales, prefer: AcumulacionesPreference, out var acumulacionesDuplicadas);
        DetectConflicts(comprasOriginales, ConciliacionHistoricaTipo.Compra, conflictos);
        DetectConflicts(acumulacionesOriginales, ConciliacionHistoricaTipo.Acumulacion, conflictos);

        warnings.Add($"Compras: {comprasOriginales.Count} filas originales, {comprasDuplicadas} coincidencias exactas entre fuentes.");
        warnings.Add($"Acumulaciones: {acumulacionesOriginales.Count} filas originales, {acumulacionesDuplicadas} coincidencias exactas entre fuentes.");
        if (sheet2Registros > 0)
            warnings.Add($"Sheet2 contiene {sheet2Registros} filas diarias de acumulación ({sheet2Dias:0.##} días): se usan como evidencia de goce, no como convenios formales.");

        return new HistoricalSourceData(
            compras, comprasOriginales, acumulaciones, acumulacionesOriginales,
            evidencia, conflictos, sheet2Registros, sheet2Dias, warnings);
    }

    private static XLWorkbook? OpenWorkbook(string path, List<string> warnings)
    {
        try
        {
            byte[] bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[file.Length];
                file.ReadExactly(bytes);
            }

            return new XLWorkbook(new MemoryStream(bytes));
        }
        catch (Exception ex)
        {
            warnings.Add($"No se pudo leer {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private static void ReadSheet1(
        XLWorkbook workbook,
        List<RegistroFuenteHistoricaDto> compras,
        List<RegistroFuenteHistoricaDto> acumulaciones,
        List<string> warnings)
    {
        var worksheet = FindWorksheet(workbook, "Sheet1");
        if (worksheet is null)
        {
            warnings.Add("macro_indemnizable.xlsm no contiene la hoja Sheet1.");
            return;
        }

        foreach (var row in ReadRows(worksheet))
        {
            var state = NormalizeState(row.Get("ESTADO"));
            if (state.Length == 0) continue;
            var tipo = state switch
            {
                "COMPRA" or "VENTA" => ConciliacionHistoricaTipo.Compra,
                "ACUMULACION" => ConciliacionHistoricaTipo.Acumulacion,
                _ => null,
            };
            if (tipo is null) continue;

            var record = ToRecord(MacroFile, worksheet.Name, row, tipo, state);
            if (record is null) continue;
            (tipo == ConciliacionHistoricaTipo.Compra ? compras : acumulaciones).Add(record);
        }
    }

    private static void ReadAcumuladas(
        XLWorkbook workbook,
        List<RegistroFuenteHistoricaDto> compras,
        List<RegistroFuenteHistoricaDto> acumulaciones,
        List<string> warnings)
    {
        var worksheet = FindWorksheet(workbook, "ACUMULADAS - COMPRAS");
        if (worksheet is null)
        {
            warnings.Add("vacaciones_acumuladas_compensadas.xlsx no contiene la hoja ACUMULADAS - COMPRAS.");
            return;
        }

        foreach (var row in ReadRows(worksheet))
        {
            var state = NormalizeState(row.Get("ESTADO"));
            if (state.Length == 0) continue;
            var tipo = state switch
            {
                "COMPENSADA" or "COMPRA" or "VENTA" => ConciliacionHistoricaTipo.Compra,
                "ACUMULACION" => ConciliacionHistoricaTipo.Acumulacion,
                _ => null,
            };
            if (tipo is null) continue;

            var record = ToRecord(AcumuladasFile, worksheet.Name, row, tipo, state);
            if (record is null) continue;
            (tipo == ConciliacionHistoricaTipo.Compra ? compras : acumulaciones).Add(record);
        }
    }

    private static void ReadAcVn(XLWorkbook workbook, List<EvidenciaFuenteHistoricaDto> evidence, List<string> warnings)
    {
        var worksheet = FindWorksheet(workbook, "AC-VN");
        if (worksheet is null) return;

        foreach (var row in ReadRows(worksheet))
        {
            var documento = CanonicalDocument(row.Get("DNI"));
            var periodo = NormalizePeriod(row.Get("PERIODO"));
            var dias = row.Decimal("DÍAS", "DIAS");
            if (documento.Length == 0 || periodo.Length == 0 || dias <= 0) continue;
            evidence.Add(new EvidenciaFuenteHistoricaDto(
                "AC-VN", documento, periodo, dias, MacroFile, worksheet.Name, row.RowNumber));
        }
    }

    private static void ReadIndPendientes(XLWorkbook workbook, List<EvidenciaFuenteHistoricaDto> evidence, List<string> warnings)
    {
        var worksheet = FindWorksheet(workbook, "IND_PENDIENTES");
        if (worksheet is null) return;

        foreach (var row in ReadRows(worksheet))
        {
            var documento = CanonicalDocument(row.Get("DNI"));
            var periodo = NormalizePeriod(row.Get("PERIODO"));
            if (documento.Length == 0 || periodo.Length == 0) continue;

            var venta = row.Decimal("VENTA");
            if (venta > 0)
                evidence.Add(new EvidenciaFuenteHistoricaDto("IND-PENDIENTES:VENTA", documento, periodo, venta,
                    MacroFile, worksheet.Name, row.RowNumber));

            var acumulacion = row.Decimal("ACUMULACIÓN", "ACUMULACION");
            if (acumulacion > 0)
                evidence.Add(new EvidenciaFuenteHistoricaDto("IND-PENDIENTES:ACUMULACION", documento, periodo, acumulacion,
                    MacroFile, worksheet.Name, row.RowNumber));
        }
    }

    private static (int Registros, decimal Dias) ReadSheet2Evidence(XLWorkbook workbook, List<string> warnings)
    {
        var worksheet = FindWorksheet(workbook, "Sheet2");
        if (worksheet is null) return (0, 0m);

        var registros = 0;
        var dias = 0m;
        foreach (var row in ReadRows(worksheet))
        {
            if (NormalizeState(row.Get("ESTADO")) != "ACUMULACION") continue;
            var value = row.Decimal("DÍAS CORRIDOS", "DIAS CORRIDOS");
            if (value <= 0) continue;
            registros++;
            dias += value;
        }

        return (registros, dias);
    }

    private static RegistroFuenteHistoricaDto? ToRecord(
        string file, string sheet, RowData row, string tipo, string category)
    {
        var documento = CanonicalDocument(row.Get("DNI"));
        var nombre = row.Get("NOMBRE COMPLETO", "NOMBRE");
        var periodo = NormalizePeriod(row.Get("PERIODO DE LA VACACIÓN", "PERIODO"));
        var dias = row.Decimal("DÍAS CORRIDOS", "DIAS CORRIDOS");
        if (documento.Length == 0 || nombre.Length == 0 || dias <= 0) return null;

        var inicio = row.Date("FECHA DE INICIO");
        var fin = row.Date("FECHA FINAL");
        var key = BuildKey(documento, periodo, inicio, fin, dias);
        return new RegistroFuenteHistoricaDto(
            file, sheet, row.RowNumber, tipo, documento, nombre.Trim(), periodo, category, dias,
            inicio, fin, key);
    }

    private static List<RegistroFuenteHistoricaDto> Deduplicate(
        IReadOnlyList<RegistroFuenteHistoricaDto> rows,
        Func<RegistroFuenteHistoricaDto, int> prefer,
        out int duplicates)
    {
        var map = new Dictionary<string, RegistroFuenteHistoricaDto>(StringComparer.Ordinal);
        duplicates = 0;
        foreach (var row in rows.OrderBy(prefer).ThenBy(row => row.Archivo, StringComparer.Ordinal)
                     .ThenBy(row => row.Hoja, StringComparer.Ordinal).ThenBy(row => row.Fila))
        {
            if (map.TryAdd(row.Clave, row))
                continue;
            duplicates++;
        }

        return map.Values
            .OrderBy(row => row.Documento, StringComparer.Ordinal)
            .ThenBy(row => row.Periodo, StringComparer.Ordinal)
            .ThenBy(row => row.Fila)
            .ToList();
    }

    private static int ComprasPreference(RegistroFuenteHistoricaDto row) =>
        string.Equals(row.Archivo, MacroFile, StringComparison.OrdinalIgnoreCase) ? 0 : 1;

    private static int AcumulacionesPreference(RegistroFuenteHistoricaDto row) =>
        string.Equals(row.Archivo, AcumuladasFile, StringComparison.OrdinalIgnoreCase) ? 0 : 1;

    private static void DetectConflicts(
        IReadOnlyList<RegistroFuenteHistoricaDto> rows,
        string tipo,
        List<ConflictoFuenteHistoricaDto> conflicts)
    {
        foreach (var group in rows.GroupBy(row => (row.Documento, row.Periodo)))
        {
            var bySource = group.GroupBy(row => row.Archivo)
                .ToDictionary(g => g.Key, g => (Registros: g.Count(), Dias: g.Sum(row => row.Dias)));
            if (bySource.Count <= 1) continue;

            var totals = bySource.Values.Select(value => value.Dias).Distinct().ToList();
            if (totals.Count <= 1) continue;

            var detail = string.Join("; ", bySource.Select(pair => $"{pair.Key}: {pair.Value.Registros} filas, {pair.Value.Dias:0.##} días"));
            conflicts.Add(new ConflictoFuenteHistoricaDto(tipo, group.Key.Documento, group.Key.Periodo, detail));
        }
    }

    /// <summary>Clave estable y reproducible para la trazabilidad de la incorporación.</summary>
    public static string BuildSourceRecordKey(RegistroFuenteHistoricaDto row) =>
        $"{row.Tipo}|{row.Documento}|{row.Periodo}|{row.FechaInicio:yyyy-MM-dd}|{row.FechaFin:yyyy-MM-dd}|" +
        $"{row.Dias.ToString("0.##", CultureInfo.InvariantCulture)}|{row.CategoriaOriginal}";

    private static string BuildKey(string documento, string periodo, DateOnly? start, DateOnly? end, decimal days) =>
        string.Join('|', documento, periodo, start?.ToString("yyyy-MM-dd") ?? "sin-inicio",
            end?.ToString("yyyy-MM-dd") ?? "sin-fin", days.ToString("0.##", CultureInfo.InvariantCulture));

    private static IXLWorksheet? FindWorksheet(XLWorkbook workbook, string name) =>
        workbook.Worksheets.FirstOrDefault(worksheet =>
            string.Equals(worksheet.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<RowData> ReadRows(IXLWorksheet worksheet)
    {
        var range = worksheet.RangeUsed();
        if (range is null) yield break;
        var headerRow = range.FirstRowUsed()?.RowNumber() ?? 0;
        if (headerRow == 0) yield break;
        var lastRow = range.LastRowUsed()?.RowNumber() ?? 0;
        var lastColumn = range.LastColumnUsed()?.ColumnNumber() ?? 0;
        var headers = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var column = 1; column <= lastColumn; column++)
        {
            var header = NormalizeHeader(worksheet.Cell(headerRow, column).GetFormattedString());
            if (header.Length > 0) headers.TryAdd(header, column);
        }

        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var cells = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (header, column) in headers)
                cells[header] = worksheet.Cell(rowNumber, column).GetFormattedString().Trim();
            yield return new RowData(rowNumber, worksheet, cells);
        }
    }

    private static string? ResolvePath(string? contentRootPath, string relative)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(contentRootPath)) candidates.Add(contentRootPath);
        candidates.Add(Directory.GetCurrentDirectory());
        candidates.Add(AppContext.BaseDirectory);
        foreach (var start in candidates)
        {
            var current = new DirectoryInfo(start);
            while (current is not null)
            {
                var candidate = Path.Combine(current.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate)) return candidate;
                current = current.Parent;
            }
        }

        return null;
    }

    private static string NormalizeHeader(string value) =>
        RemoveDiacritics(value).Trim().ToUpperInvariant().Replace(" ", string.Empty);

    private static string NormalizeState(string? value) =>
        RemoveDiacritics(value ?? string.Empty).Trim().ToUpperInvariant();

    private static string NormalizePeriod(string? value) =>
        (value ?? string.Empty).Replace('–', '-').Replace('—', '-').Replace(" ", string.Empty).Trim();

    private static string CanonicalDocument(string? value) =>
        (value ?? string.Empty).Trim().TrimStart('0');

    private static string RemoveDiacritics(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                builder.Append(ch);
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private sealed record RowData(int RowNumber, IXLWorksheet Worksheet, IReadOnlyDictionary<string, string> Cells)
    {
        public string Get(params string[] names)
        {
            foreach (var name in names)
                if (Cells.TryGetValue(NormalizeHeader(name), out var value))
                    return value;
            return string.Empty;
        }

        public decimal Decimal(params string[] names)
        {
            var raw = Get(names);
            if (decimal.TryParse(raw.Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
                return value;
            return 0m;
        }

        public DateOnly? Date(params string[] names)
        {
            var raw = Get(names);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var formats = new[] { "d/M/yyyy", "M/d/yyyy", "dd/MM/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "d-M-yyyy" };
            if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
                return DateOnly.FromDateTime(exact);
            return DateTime.TryParse(raw, CultureInfo.GetCultureInfo("es-PE"), DateTimeStyles.None, out var parsed)
                ? DateOnly.FromDateTime(parsed)
                : null;
        }
    }
}
