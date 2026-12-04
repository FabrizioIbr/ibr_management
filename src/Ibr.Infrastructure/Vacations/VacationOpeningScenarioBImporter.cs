using System.Globalization;
using System.Security.Cryptography;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Microsoft.VisualBasic.FileIO;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lee los CSV de Escenario B como evidencia de partida. No escribe, no replica la investigación
/// y no conserva DNI ni nombres en memoria más allá de la lectura de la fila.
/// </summary>
public sealed class VacationOpeningScenarioBImporter : IVacationOpeningScenarioBImporter
{
    private const string ScenarioFolder =
        "db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones";

    private static readonly IReadOnlyDictionary<string, string> ExpectedHashes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["db/db_queries/empleados.csv"] = "420B626414A2EDE34EF336448D9F2839DF37FD862CD114FC954DE347565974F5",
            ["db/db_queries/empleados_primer_periodo.csv"] = "ED09945592A1BF53561831F4E66DC6E5C0FF82ADB5ADAD0F3B9700994144E056",
            ["db/db_queries/ledger_final_completo.csv"] = "6A89D6AA5FB49641C6101666E31F352D307F02CEC0B0577E25F308847AA0EC5D",
            ["db/db_queries/reservas_aprobadas.csv"] = "89158946A90F33DD343CC0FB61CEB2D1C0459E4D37BF5308FEAFEAF71175926A",
            ["db/db_queries/solicitudes.csv"] = "E3CB81C3BC01DC4F6B88EB71E9A2444795C4761F9CA5BD6DFC0C2EF8C2517ADA",
            ["db/db_queries/truncas.csv"] = "B13C1C9D9F0660BE18E7524D0FFC50B26CC16E4C24D50567142E2C002FED701A",
            ["docs/arquitectura/macro_indemnizable.xlsm"] = "79A326B8F08C92407329D603827EAE380325EF9895B4B801F2DAC5BF248C5E5F",
            ["docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx"] = "661A0202DA03BE68FD883788249CD7B8FCD796A5CF0355ABB72814148F5F889D",
            ["db/db_queries/auditoria_reconstruccion/Generar-EscenarioB846.ps1"] = "3BECF1A3BFF6A77288C798CB84C863289216B1BC86C58893758A39A7FE558FD7",
            [$"{ScenarioFolder}/REPORTE_CIERRE_AUDITORIA_ESCENARIO_B_846.md"] = "4AC66FBC2BF0014C84FC82870C14D2CF5E6897CC54C7019A46E6AE4E4E5097B2",
            [$"{ScenarioFolder}/escenarioB846_por_empleado_periodo.csv"] = "7EC4B903ED7ECCF1CC88E735C543316BDBD0C8E7D99ECEEE650C0B08CFEF0C4E",
            [$"{ScenarioFolder}/escenarioB846_por_empleado.csv"] = "1382C3D775D22D321642699CC2D352223954A74135EA549BF508BE8113E1479B",
            [$"{ScenarioFolder}/escenarioB846_alternativa_derechos_por_empleado_periodo.csv"] = "80D67F024BD0ECD93A67212F225C10BED5A96C804D9B82FB1B5BF6034A4F61AA",
            [$"{ScenarioFolder}/escenarioB846_alternativa_derechos_por_empleado.csv"] = "4C61FF72AA394F6E323B6D5B9F3DFEF43BE68622DDF8C5D2A4D6448E870B11F6",
            [$"{ScenarioFolder}/evidencia_manual_derechos_reducidos.csv"] = "2F4EBCB5AFFC14FE6033DA86B82076ECCA414CD4D517DB4AFF3A0E449E1EA992",
            [$"{ScenarioFolder}/compensaciones_globales_sin_periodo.csv"] = "BB48A21809959E3F863A5C60D955B80B63B30A6286C87024B38FD47E9BE6DA7D",
            [$"{ScenarioFolder}/solicitudes_escenarioB_detalle.csv"] = "983A52C353FC8B156B906FE0EC3589CFD188D942EB7F905B3B42589A27183440",
            [$"{ScenarioFolder}/reservas_escenarioB_detalle.csv"] = "C7A214EC07D985C8684D716808879C68143082BFA0D0A2AE7417A29AD143B82B",
        };

    public Task<VacationOpeningScenarioBData> LoadAsync(
        string sourceRoot,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(sourceRoot);
        var missing = new List<string>();
        var mismatches = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (relative, expected) in ExpectedHashes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                missing.Add(path);
                continue;
            }

            var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            hashes[relative] = actual;
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                mismatches.Add($"{relative}: esperado {expected}, actual {actual}");
        }

        var employeePath = Path.Combine(root, "db/db_queries/empleados.csv");
        var scenarioEmployeePath = Path.Combine(root, ScenarioFolder.Replace('/', Path.DirectorySeparatorChar),
            "escenarioB846_por_empleado.csv");
        var scenarioPeriodPath = Path.Combine(root, ScenarioFolder.Replace('/', Path.DirectorySeparatorChar),
            "escenarioB846_por_empleado_periodo.csv");
        var suspensePath = Path.Combine(root, ScenarioFolder.Replace('/', Path.DirectorySeparatorChar),
            "compensaciones_globales_sin_periodo.csv");

        var employeeMap = ReadEmployees(scenarioEmployeePath);
        var candidates = new List<VacationOpeningCandidate>();
        var goceEvidence = new Dictionary<(int EmployeeId, string Period), decimal>();

        if (File.Exists(scenarioPeriodPath))
        {
            foreach (var row in ReadCsv(scenarioPeriodPath))
            {
                if (!TryInt(row, "EmployeeID", out var employeeId)) continue;
                var hireDate = ParseDate(Get(row, "HireDate"));
                var period = Get(row, "Periodo");
                if (hireDate is null || string.IsNullOrWhiteSpace(period)) continue;

                var confidence = employeeMap.TryGetValue(employeeId, out var employee)
                    ? employee.Confidence
                    : NormalizeConfidence(Get(row, "ConfianzaDerecho"));

                var solicitudesGoce = Decimal(row, "SolicitudesGoceEfectivoHasta03DicNoDuplicadas");
                if (solicitudesGoce != 0m)
                    goceEvidence[(employeeId, period)] = solicitudesGoce;

                candidates.Add(new VacationOpeningCandidate(
                    employeeId,
                    $"BUK:{employeeId}:{hireDate:yyyy-MM-dd}",
                    period,
                    VacationMovementBag.Legales,
                    Decimal(row, "DerechosAnualesAl30Nov"),
                    Decimal(row, "TruncasAl30Nov"),
                    Decimal(row, "MacroGoce") + solicitudesGoce,
                    Decimal(row, "CompensacionesMacro"),
                    Decimal(row, "ReservasAprobadasUnicasPost03Dic"),
                    confidence,
                    $"{employeeId}:{period}",
                    $"{ScenarioFolder}/escenarioB846_por_empleado_periodo.csv",
                    GoceMacro: Decimal(row, "MacroGoce"),
                    GoceSolicitudes: solicitudesGoce));
            }
        }

        if (File.Exists(suspensePath))
        {
            var rowNumber = 0;
            foreach (var row in ReadCsv(suspensePath))
            {
                rowNumber++;
                if (!TryInt(row, "EmployeeID", out var employeeId)) continue;
                var days = Math.Abs(Decimal(row, "Dias"));
                if (days == 0m) continue;
                var confidence = employeeMap.TryGetValue(employeeId, out var employee)
                    ? employee.Confidence
                    : VacationOpeningConfidence.Media;

                candidates.Add(new VacationOpeningCandidate(
                    employeeId,
                    employeeMap.TryGetValue(employeeId, out var emp)
                        ? $"BUK:{employeeId}:{emp.HireDate:yyyy-MM-dd}"
                        : string.Empty,
                    string.Empty,
                    VacationMovementBag.Legales,
                    0m, 0m, 0m,
                    days,
                    0m,
                    confidence,
                    $"{employeeId}:suspense:{rowNumber}",
                    $"{ScenarioFolder}/compensaciones_globales_sin_periodo.csv",
                    CompensationWithoutPeriod: true));
            }
        }

        var requests = new List<VacationOpeningRequestEvidence>();
        var assignments = new List<VacationOpeningStageAssignment>();
        var solicitudesPath = Path.Combine(root, ScenarioFolder.Replace('/', Path.DirectorySeparatorChar),
            "solicitudes_escenarioB_detalle.csv");
        if (File.Exists(solicitudesPath))
        {
            foreach (var row in ReadCsv(solicitudesPath))
            {
                if (!TryInt(row, "EmployeeID", out var employeeId)) continue;
                if (!TryInt(row, "VacationID", out var vacationId)) continue;
                if (!employeeMap.TryGetValue(employeeId, out var employee)) continue;
                var start = ParseDate(Get(row, "Inicio"));
                var end = ParseDate(Get(row, "Fin"));
                if (start is null || end is null) continue;

                var daysSource = Decimal(row, "DiasFuente");
                var daysGoce = Decimal(row, "DiasGoceHasta03DicNoCubiertosMacro");
                var daysMacro = Decimal(row, "DiasMacroSuperpuestos");
                requests.Add(new VacationOpeningRequestEvidence(
                    employeeId, vacationId, start.Value, end.Value,
                    daysSource, daysGoce, daysMacro,
                    $"{ScenarioFolder}/solicitudes_escenarioB_detalle.csv"));

                if (daysGoce <= 0m) continue;
                var vinculo = $"BUK:{employeeId}:{employee.HireDate:yyyy-MM-dd}";
                assignments.AddRange(VacationOpeningAssignmentDistributor.Distribute(
                    employeeId,
                    vacationId,
                    start.Value,
                    end.Value,
                    daysGoce,
                    employee.HireDate,
                    vinculo,
                    VacationMovementBag.Legales));
            }
        }

        var assignmentMismatches = ValidateAssignments(assignments, goceEvidence);
        var acVnProtected = ReadAcVnProtectedPeriods(
            Path.Combine(root, "db/db_queries/ledger_final_completo.csv"));

        var reservationRequests = 0;
        var reservationDays = 0m;
        var reservationsPath = Path.Combine(root, ScenarioFolder.Replace('/', Path.DirectorySeparatorChar),
            "reservas_escenarioB_detalle.csv");
        if (File.Exists(reservationsPath))
        {
            foreach (var row in ReadCsv(reservationsPath))
            {
                reservationRequests++;
                reservationDays += Decimal(row, "DiasReservadosUnicosPost03Dic");
            }
        }

        var employees = employeeMap.Values
            .OrderBy(employee => employee.EmployeeId)
            .ToList();

        _ = employeePath; // La fuente se valida por hash; no se persisten DNI/nombres.

        return Task.FromResult(new VacationOpeningScenarioBData(
            root, candidates, employees, hashes, missing, mismatches, assignmentMismatches,
            acVnProtected, requests, assignments, reservationRequests, reservationDays));
    }

    private static IReadOnlySet<(int EmployeeId, string Period)> ReadAcVnProtectedPeriods(string path)
    {
        var result = new HashSet<(int, string)>();
        if (!File.Exists(path)) return result;

        using var parser = new TextFieldParser(path, System.Text.Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true,
        };
        parser.SetDelimiters(";");

        var headers = parser.ReadFields();
        if (headers is null) return result;
        var employeeIndex = Array.FindIndex(headers, header => header.Equals("EmployeeID", StringComparison.OrdinalIgnoreCase));
        var periodIndex = Array.FindIndex(headers, header => header.Equals("Periodo", StringComparison.OrdinalIgnoreCase));
        var typeIndex = Array.FindIndex(headers, header => header.Equals("Tipo", StringComparison.OrdinalIgnoreCase));
        var accumulatedIndex = Array.FindIndex(headers, header => header.Equals("Acumuladas", StringComparison.OrdinalIgnoreCase));
        if (employeeIndex < 0 || periodIndex < 0 || typeIndex < 0 || accumulatedIndex < 0) return result;

        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields();
            if (fields is null || fields.Length <= Math.Max(
                    Math.Max(employeeIndex, periodIndex),
                    Math.Max(typeIndex, accumulatedIndex)))
                continue;

            if (!int.TryParse(fields[employeeIndex], out var employeeId)) continue;
            if (!fields[typeIndex].Contains("VENCIDA", StringComparison.OrdinalIgnoreCase)) continue;
            if (!decimal.TryParse(fields[accumulatedIndex], NumberStyles.Any, CultureInfo.InvariantCulture,
                    out var accumulated) || accumulated <= 0m)
                continue;

            var period = fields[periodIndex].Trim();
            if (!string.IsNullOrWhiteSpace(period)) result.Add((employeeId, period));
        }

        return result;
    }

    private static IReadOnlyList<string> ValidateAssignments(
        IReadOnlyList<VacationOpeningStageAssignment> assignments,
        IReadOnlyDictionary<(int EmployeeId, string Period), decimal> goceEvidence)
    {
        var mismatches = new List<string>();
        var assignmentTotals = assignments
            .GroupBy(assignment => (assignment.EmployeeId, assignment.Period))
            .ToDictionary(group => group.Key, group => group.Sum(assignment => assignment.Days));

        var keys = assignmentTotals.Keys
            .Concat(goceEvidence.Keys)
            .Distinct()
            .OrderBy(key => key.EmployeeId)
            .ThenBy(key => key.Period, StringComparer.Ordinal);

        foreach (var key in keys)
        {
            var assigned = assignmentTotals.GetValueOrDefault(key);
            var evidence = goceEvidence.GetValueOrDefault(key);
            if (Math.Abs(assigned - evidence) <= 0.005m) continue;

            mismatches.Add(
                $"Empleado {key.EmployeeId}, período {key.Period}: asignaciones {assigned:0.##} " +
                $"distintas de evidencia {evidence:0.##}.");
        }

        return mismatches;
    }

    private static Dictionary<int, VacationOpeningEmployeeSource> ReadEmployees(string path)
    {
        var result = new Dictionary<int, VacationOpeningEmployeeSource>();
        if (!File.Exists(path)) return result;

        foreach (var row in ReadCsv(path))
        {
            if (!TryInt(row, "EmployeeID", out var employeeId)) continue;
            var hireDate = ParseDate(Get(row, "HireDate"));
            if (hireDate is null) continue;

            result[employeeId] = new VacationOpeningEmployeeSource(
                employeeId,
                hireDate.Value,
                TryDecimal(row, "SaldoBukAPI"),
                NormalizeConfidence(Get(row, "Confianza")));
        }

        return result;
    }

    private static IEnumerable<Dictionary<string, string>> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, System.Text.Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false,
        };
        parser.SetDelimiters(",");

        var headers = parser.ReadFields();
        if (headers is null) yield break;

        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields();
            if (fields is null) continue;
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < headers.Length; index++)
                row[headers[index]] = index < fields.Length ? fields[index] : string.Empty;
            yield return row;
        }
    }

    private static string Get(Dictionary<string, string> row, string key) =>
        row.TryGetValue(key, out var value) ? value.Trim() : string.Empty;

    private static decimal Decimal(Dictionary<string, string> row, string key) =>
        TryDecimal(row, key) ?? 0m;

    private static decimal? TryDecimal(Dictionary<string, string> row, string key) =>
        decimal.TryParse(Get(row, key), NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static bool TryInt(Dictionary<string, string> row, string key, out int value) =>
        int.TryParse(Get(row, key), NumberStyles.Any, CultureInfo.InvariantCulture, out value);

    private static DateOnly? ParseDate(string value) =>
        DateOnly.TryParse(value, CultureInfo.InvariantCulture, out var date) ? date : null;

    private static string NormalizeConfidence(string value) =>
        value.Trim().ToUpperInvariant() switch
        {
            "ALTA" => VacationOpeningConfidence.Alta,
            "BAJA" => VacationOpeningConfidence.Baja,
            "MEDIA" => VacationOpeningConfidence.Media,
            _ => VacationOpeningConfidence.Media,
        };
}