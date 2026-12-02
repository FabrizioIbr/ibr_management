using System.Globalization;
using Ibr.Application.Ceses;
using Ibr.Application.Time;
using Ibr.Domain.Entities;

namespace Ibr.Web.Components.Portals.CesesLiquidaciones;

/// <summary>Etiquetas y tonos del portal de ceses. No decide reglas de negocio: solo traduce estados persistidos.</summary>
public static class CesesUi
{
    public const int IbrCompanyId = 2;
    public const string Accent = "#0F766E";

    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-PE");

    public static string Date(DateOnly? value) => value?.ToString("dd/MM/yyyy", Culture) ?? "—";

    public static string Date(DateTime? value) =>
        value is null ? "—" : PeruDate(value.Value).ToString("dd/MM/yyyy", Culture);

    public static string DateTime(DateTime? value) =>
        value is null ? "—" : PeruDateTime(value.Value).ToString("dd/MM/yyyy HH:mm", Culture);

    public static string Neto(decimal? value) =>
        value is null ? "—" : value.Value.ToString("C2", Culture);

    public static string EmployeeId(int value) => $"#{value}";

    public static CesesStatus BukStatus(CesadoExpedienteResumenDto item) =>
        BukStatus(item.EstadoVerificacionBUK, item.EmpleadoStatusActual);

    public static CesesStatus BukStatus(CesadoExpedienteDetalleDto item) =>
        BukStatus(item.EstadoVerificacionBUK, item.EmpleadoStatusActual);

    private static CesesStatus BukStatus(string? verificationState, string? employeeStatus)
    {
        if (string.Equals(verificationState, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase))
        {
            return new("Revisar vínculo en BUK", "warning", "BUK reporta una inconsistencia que requiere revisión.");
        }

        if (string.Equals(verificationState, CesadoProcesoEstado.NoEncontrado, StringComparison.OrdinalIgnoreCase))
        {
            return new("Revisar vínculo en BUK", "warning", "BUK no devolvió una relación inequívoca.");
        }

        if (string.Equals(employeeStatus?.Trim(), "activo", StringComparison.OrdinalIgnoreCase)
            || string.Equals(employeeStatus?.Trim(), "active", StringComparison.OrdinalIgnoreCase))
        {
            return new("Colaborador activo en BUK", "warning", "El vínculo figura activo en BUK.");
        }

        return new("Información laboral confirmada en BUK", "success");
    }

    public static string VerificationBuk(CesadoExpedienteResumenDto item) =>
        string.IsNullOrWhiteSpace(item.EstadoVerificacionBUK) ? "Sin verificar" : item.EstadoVerificacionBUK;

    public static string VerificationBuk(string? state) =>
        string.IsNullOrWhiteSpace(state) ? "Sin verificar" : state;

    public static CesesStatus VerificationBukStatus(string? state) => state?.Trim().ToLowerInvariant() switch
    {
        "confirmado" => new("BUK confirmado", "success"),
        "discrepancia" => new("Discrepancia BUK", "danger"),
        "no encontrado" => new("No encontrado en BUK", "warning"),
        _ => new("BUK sin verificar", "neutral")
    };

    public static CesesStatus Activos(CesadoExpedienteResumenDto item)
    {
        if (EstaEnError(item.ObservacionVerificacion))
        {
            return new("Error de verificación", "danger", "La última consulta reportó un error; no equivale a ausencia.");
        }

        var state = item.EstadoVerificacionActivos?.Trim() ?? string.Empty;
        return state.ToLowerInvariant() switch
        {
            "con activos" => new("Activos pendientes", "danger",
                $"{item.ActivosPendientes} pendiente(s) · verificado"),
            "en devolucion" => new("En devolución", "warning",
                $"{item.ActivosPendientes} pendiente(s) · verificado"),
            "sin activos confirmados" => new(
                item.ActivosTotal > 0 ? "Activos devueltos" : "Sin activos", "success",
                item.ActivosTotal > 0 ? "Equipos devueltos; sin pendientes" : "Confirmado en Zoho; no requiere devolución"),
            "discrepancia" => new("Requiere revisión", "danger", "Los datos de activos requieren revisión administrativa"),
            "sin evidencia" => new("Requiere revisión", "warning", "La consulta a Zoho no se completó o hay datos contradictorios"),
            "liberado" => new("Sin activos pendientes", "success", "Liberación administrativa registrada"),
            _ => new("Pendiente de verificación", "warning", DeclaredHint(item))
        };
    }

    public static CesesStatus Activos(CesadoExpedienteDetalleDto item)
    {
        if (EstaEnError(item.ObservacionVerificacion))
        {
            return new("Error de verificación", "danger", "La última consulta reportó un error; no equivale a ausencia.");
        }

        var state = item.EstadoVerificacionActivos?.Trim() ?? string.Empty;
        var pending = item.Activos.Count(IsAssigned);
        return state.ToLowerInvariant() switch
        {
            "con activos" => new("Activos pendientes", "danger", $"{pending} pendiente(s) · verificado"),
            "en devolucion" => new("En devolución", "warning", $"{pending} pendiente(s) · verificado"),
            "sin activos confirmados" => new(
                item.Activos.Count > 0 ? "Activos devueltos" : "Sin activos", "success",
                item.Activos.Count > 0 ? "Equipos devueltos; sin pendientes" : "Confirmado en Zoho; no requiere devolución"),
            "discrepancia" => new("Discrepancia", "danger", "Requiere revisión administrativa"),
            "sin evidencia" => new("Requiere revisión", "warning", "La consulta a Zoho no se completó o hay datos contradictorios"),
            "liberado" => new("Sin activos confirmados", "success", "Liberación confirmada"),
            _ => new("Pendiente de verificación", "warning", DeclaredHint(item))
        };
    }

    public static CesesStatus AdministracionCompact(CesadoExpedienteResumenDto item)
    {
        var status = Administracion(item);
        return status.Label switch
        {
            "No requiere liberación por activos" => new("No requiere", "success"),
            "Liberación administrativa registrada" => new("Liberada", "success"),
            "Liberación histórica declarada" => new("Histórica", "info"),
            "Liberación propuesta" => new("Pendiente", "warning"),
            "Requiere revisión" => new("Revisar", "warning"),
            "Pendiente" => new("Pendiente", "neutral"),
            _ => new(status.Label, status.Tone)
        };
    }

    public static string LiquidacionShort(bool? value) => value switch
    {
        true => "Sí",
        false => "No",
        _ => "Por determinar"
    };

    public static CesesStatus Administracion(CesadoExpedienteResumenDto item)
    {
        var verifiedState = item.EstadoVerificacionActivos?.Trim() ?? string.Empty;
        if (string.Equals(verifiedState, CesadoProcesoEstado.Liberado, StringComparison.OrdinalIgnoreCase))
        {
            return new("Liberación administrativa registrada", "success", Date(item.FechaLiberacionAdmin));
        }

        if (item.FechaLiberacionAdmin is not null
            || string.Equals(item.AdministracionPunto?.Trim(), "Liberado", StringComparison.OrdinalIgnoreCase))
        {
            return new("Liberación histórica declarada", "info",
                $"{Date(item.FechaLiberacionAdmin)} · {item.AdministracionPunto ?? "Excel"}");
        }

        if (string.Equals(verifiedState, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase)
            && item.ActivosTotal == 0)
        {
            return new("No requiere liberación por activos", "success", "Zoho no registra activos para este vínculo");
        }

        if (string.Equals(verifiedState, CesadoProcesoEstado.SinActivosConfirmados, StringComparison.OrdinalIgnoreCase))
        {
            return new("Liberación propuesta", "warning", "Lista para evaluación");
        }

        if (string.Equals(verifiedState, CesadoProcesoEstado.Discrepancia, StringComparison.OrdinalIgnoreCase)
            || string.Equals(verifiedState, CesadoProcesoEstado.SinEvidencia, StringComparison.OrdinalIgnoreCase))
        {
            return new("Requiere revisión", "warning", "No liberar sin evidencia");
        }

        return new("Pendiente", "neutral", item.AdministracionPunto ?? "Sin gestión");
    }

    public static CesesStatus Administracion(CesadoExpedienteDetalleDto item, LiberacionEvaluacionDto? evaluation)
    {
        var baseStatus = Administracion(new CesadoExpedienteResumenDto
        {
            FechaLiberacionAdmin = item.FechaLiberacionAdmin,
            AdministracionPunto = item.AdministracionPunto,
            EstadoVerificacionActivos = item.EstadoVerificacionActivos,
            ActivosTotal = item.Activos.Count
        });

        if (baseStatus.Label == "Liberación histórica declarada" && evaluation?.PuedeProponerLiberacion == true)
        {
            return baseStatus with { Hint = $"{baseStatus.Hint} · evaluación actual favorable" };
        }

        return baseStatus;
    }

    public static CesesStatus ActivosEstado(string? state, bool declared, bool? verified)
    {
        var normalized = state?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "con activos" => new("Activos pendientes", "danger"),
            "en devolucion" => new("En devolución", "warning"),
            "sin activos confirmados" => new("Sin activos", "success"),
            "discrepancia" => new("Requiere revisión", "danger"),
            "sin evidencia" => new("Requiere revisión", "warning"),
            "liberado" => new("Sin activos pendientes", "success"),
            _ => new("Pendiente de verificación", "warning", declared ? "Declarado con activos" : "Declarado sin activos")
        };
    }

    public static CesesStatus Conciliacion(string? estado) => estado?.Trim().ToLowerInvariant() switch
    {
        "discrepancia" => new("Discrepancia", "danger"),
        "sin evidencia" => new("Sin evidencia", "info"),
        "pendiente" => new("Pendiente", "warning"),
        "conciliado" => new("Conciliado", "success"),
        _ => new(estado ?? "Sin estado", "neutral")
    };

    public static CesesStatus EquipoEstado(string? estado) => estado?.Trim().ToLowerInvariant() switch
    {
        "asignado" => new("ASIGNADO", "danger"),
        "asignado temporal" => new("ASIGNADO TEMPORAL", "warning"),
        "desasignado" => new("DESASIGNADO", "success"),
        "desasignado temporal" => new("DESASIGNADO TEMPORAL", "warning"),
        "baja" => new("BAJA", "neutral"),
        "cambio" => new("CAMBIO", "info"),
        _ => new("DESCONOCIDO", "neutral")
    };

    public static CesesStatus SolicitudEstado(string? estado)
    {
        var normalized = SolicitudEstadoCatalogo.Normalize(estado);
        if (string.IsNullOrWhiteSpace(normalized) || normalized == "-NONE-")
        {
            return new("Estado no informado", "neutral");
        }

        var known = SolicitudEstadoCatalogo.All.Contains(normalized, StringComparer.OrdinalIgnoreCase);
        var tone = normalized switch
        {
            "CARGO REGISTRADO" => "success",
            "RECHAZADO" or "DESISTIDO" => "danger",
            "ATENDIDO INCONCLUSO" => "warning",
            "SIN CONTABILIZAR" => "neutral",
            _ when SolicitudEstadoCatalogo.EsFinal(normalized) => "success",
            _ when known => "info",
            _ => "neutral"
        };
        return new(normalized, tone, SolicitudEstadoCatalogo.MensajePublico(normalized));
    }

    public static CesesStatus Liquidacion(bool? value) => value switch
    {
        true => new("Sí", "success", "Liquidación registrada"),
        false => new("No", "neutral", "Sin liquidación"),
        null => new("Pendiente de evaluación", "warning", "Dato no informado")
    };

    public static CesesStatus Pago(DateTime? fechaPago) => fechaPago is null
        ? new("Sin pago registrado", "neutral", "No existe fecha de pago")
        : new("Pago registrado", "success", Date(fechaPago));

    public static CesesStatus Pago(DateOnly? fechaPago) => fechaPago is null
        ? new("Sin pago registrado", "neutral", "No existe fecha de pago")
        : new("Pago registrado", "success", Date(fechaPago));

    public static CesesStatus Expediente(string? estado) => estado?.Trim().ToLowerInvariant() switch
    {
        "abierto" => new("Abierto", "info"),
        "enverificacion" => new("En verificación", "warning"),
        "verificado" => new("Verificado", "success"),
        "observado" => new("Observado", "warning"),
        "cerrado" => new("Cerrado", "success"),
        "anulado" => new("Anulado", "danger"),
        _ => new(estado ?? "Sin estado", "neutral")
    };

    public static string Origen(string? origen) => origen?.Trim() switch
    {
        "Excel" => "Excel · declarado",
        "Auto" => "BUK · automático",
        null or "" => "Sin origen",
        _ => origen
    };

    public static string DeclaredHint(CesadoExpedienteResumenDto item) =>
        item.TieneActivoEmpresa
            ? "Declarado con activos · aún no verificado"
            : "Declarado sin activos · aún no verificado";

    public static string DeclaredHint(CesadoExpedienteDetalleDto item) =>
        item.TieneActivoEmpresa
            ? "Declarado con activos · aún no verificado"
            : "Declarado sin activos · aún no verificado";

    public static string Confidence(CesadoExpedienteDetalleDto item)
    {
        if (item.TieneActivoVerificado == true)
        {
            return "Evidencia verificada en el expediente";
        }

        return item.TieneActivoEmpresa
            ? "Dato declarado por Remuneraciones; no verificado"
            : "Dato declarado por Remuneraciones; sin verificación";
    }

    private static DateOnly PeruDate(DateTime value) => Ibr.Application.Time.PeruTime.PeruDate(value);

    private static System.DateTime PeruDateTime(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Utc ? value : System.DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, Ibr.Application.Time.PeruTime.Zone);
    }

    public static readonly IReadOnlyList<CesesFilterOption> DocumentTypes =
    [
        new("dni", "DNI"),
        new("carnet_ext", "Carné de extranjería"),
        new("pasaporte", "Pasaporte"),
        new("ruc", "RUC"),
        new("otro", "Otro documento")
    ];

    public static string DocumentTypeLabel(string? value) =>
        DocumentTypes.FirstOrDefault(item => string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase))?.Text
        ?? (string.IsNullOrWhiteSpace(value) ? "Documento" : value);

    public static bool IsValidDocumentNumber(string? documentType, string? documentNumber)
    {
        var number = documentNumber?.Trim();
        if (string.IsNullOrWhiteSpace(number)) return false;
        return documentType?.Trim().ToLowerInvariant() switch
        {
            "dni" => number.Length == 8 && number.All(char.IsDigit),
            "carnet_ext" => number.Length is >= 9 and <= 12 && number.All(char.IsLetterOrDigit),
            "pasaporte" => number.Length is >= 6 and <= 20 && number.All(char.IsLetterOrDigit),
            "ruc" => number.Length == 11 && number.All(char.IsDigit),
            _ => number.Length <= 20 && number.All(item => char.IsLetterOrDigit(item) || item is '-' or ' ')
        };
    }

    public static string FormatPeriod(DateOnly date) =>
        date.ToString("MMyyyy", CultureInfo.InvariantCulture);

    public static string CurrentPeriod(DateOnly today) => FormatPeriod(today);

    public static bool IsValidPeriod(string? stored)
    {
        var value = stored?.Trim();
        if (value is not { Length: 6 } || !value.All(char.IsDigit)) return false;
        var month = int.Parse(value[..2], CultureInfo.InvariantCulture);
        return month is >= 1 and <= 12;
    }

    public static string PeriodLabel(string? stored)
    {
        var value = stored?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return "—";
        if (IsValidPeriod(value))
        {
            var month = int.Parse(value[..2], CultureInfo.InvariantCulture);
            var year = int.Parse(value[2..], CultureInfo.InvariantCulture);
            return $"{MonthName(month)} {year}";
        }

        for (var month = 1; month <= 12; month++)
        {
            if (string.Equals(MonthName(month), value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Culture.DateTimeFormat.GetMonthName(month), value, StringComparison.OrdinalIgnoreCase))
            {
                return $"{MonthName(month)} (sin año)";
            }
        }

        return value;
    }

    public static IReadOnlyList<CesesFilterOption> PeriodOptions(DateOnly today, bool includeAll)
    {
        var start = new DateOnly(2026, 1, 1);
        var options = new List<CesesFilterOption>();
        if (includeAll) options.Add(new CesesFilterOption(string.Empty, "Todos los periodos"));

        var cursor = new DateOnly(today.Year, today.Month, 1);
        while (cursor >= start)
        {
            var value = FormatPeriod(cursor);
            options.Add(new CesesFilterOption(value, PeriodLabel(value)));
            cursor = cursor.AddMonths(-1);
        }

        return options;
    }

    private static string MonthName(int month)
    {
        var text = new DateOnly(2000, month, 1).ToString("MMMM", Culture);
        return char.ToUpper(text[0], Culture) + text[1..];
    }

    public static string SituationLabel(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "activo" or "active" => "Activo",
        "inactivo" or "inactive" => "Inactivo",
        "pendiente" or "pending" => "Pendiente",
        null or "" => "No informada",
        _ => status!.Trim()
    };

    public static bool EstaEnError(string? observacion) =>
        observacion?.Contains("No se pudo consultar", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsReturned(CesadoProcesoActivoDto activo) =>
        string.Equals(activo.EstadoActivo, ZohoKardexEstado.Desasignado, StringComparison.OrdinalIgnoreCase);

    public static bool IsAssigned(CesadoProcesoActivoDto activo) =>
        string.Equals(activo.EstadoActivo, ZohoKardexEstado.Asignado, StringComparison.OrdinalIgnoreCase)
        || string.Equals(activo.EstadoActivo, ZohoKardexEstado.AsignadoTemporal, StringComparison.OrdinalIgnoreCase);
}

public sealed record CesesStatus(string Label, string Tone, string? Hint = null);

public sealed record CesesFilterOption(string Value, string Text);
