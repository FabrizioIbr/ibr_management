using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ibr.Application.Ceses;

/// <summary>
/// Claves deterministas del módulo. Se calculan con SHA-256 para que la sincronización sea
/// idempotente sin usar DNI, serial o EmployeeID como identificador único de una asignación.
/// </summary>
public static class CesesClaves
{
    public static string Sha256(params object?[] parts)
    {
        var canonical = string.Join("|", parts.Select(FormatPart));
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(bytes);
    }

    private static string FormatPart(object? part) => part switch
    {
        null => string.Empty,
        string text => text.Trim(),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime dateTime => dateTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => part.ToString() ?? string.Empty
    };

    public static string VinculoLaboralId(int employeeId, DateOnly? fechaIngreso) =>
        $"BUK:{employeeId}:{Format(fechaIngreso)}";

    public static string ExpedienteClave(int employeeId, DateOnly? fechaIngreso, DateOnly? fechaCese, int? companyId) =>
        Sha256(
            employeeId.ToString(),
            Format(fechaIngreso),
            Format(fechaCese),
            (companyId ?? 0).ToString());

    /// <summary>El evento incluye fecha/valores para que un ida-vuelta (asignado→desasignado→asignado) no se suprima.</summary>
    public static string EventoClave(string entidad, string identidad, string tipoEvento, DateTime fechaEvento, params object?[] valores) =>
        Sha256([entidad, identidad, tipoEvento, fechaEvento.ToUniversalTime().ToString("O"), .. valores]);

    public static string EvidenciaClave(int cesadoProcesoId, string origen, string? kardexDetalleId, string? tipoActivo, string? identificador, DateOnly? fechaAsignacion, DateOnly? fechaDesasignacion) =>
        Sha256(
            cesadoProcesoId.ToString(),
            origen,
            kardexDetalleId,
            tipoActivo,
            identificador,
            Format(fechaAsignacion),
            Format(fechaDesasignacion));

    private static string Format(DateOnly? value) => value?.ToString("yyyy-MM-dd") ?? string.Empty;
}
