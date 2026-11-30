using System.Globalization;
using System.Net;
using System.Text;
using ClosedXML.Excel;
using Ibr.Application.Vacations.Communication;

namespace Ibr.Infrastructure.Vacations.Communication;

/// <summary>Construye el HTML y el Excel del correo de planificación con los mismos datos.</summary>
internal static class PlanificacionEnvioDocumentBuilder
{
    public const string Asunto = "Tus próximas vacaciones planificadas";

    public static string BuildHtml(
        string employeeName,
        string managerName,
        IReadOnlyList<PlanificacionEnvioSnapshotDto> plans,
        PlanificacionEnvioOptions options,
        DateOnly emissionDate)
    {
        var total = plans.Sum(plan => plan.Days);
        var company = WebUtility.HtmlEncode(options.NombreEmpresa);
        var employee = WebUtility.HtmlEncode(employeeName);
        var manager = WebUtility.HtmlEncode(managerName);
        var color = WebUtility.HtmlEncode(options.ColorCorporativo);
        var rows = new StringBuilder();

        foreach (var plan in plans.OrderBy(plan => plan.StartDate).ThenBy(plan => plan.PlanId))
        {
            rows.Append($"""
                <tr>
                  <td style="padding:10px 12px;border-bottom:1px solid #e2e8f0;color:#0f172a;font-size:13px;">{plan.StartDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}</td>
                  <td style="padding:10px 12px;border-bottom:1px solid #e2e8f0;color:#0f172a;font-size:13px;">{plan.EndDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}</td>
                  <td style="padding:10px 12px;border-bottom:1px solid #e2e8f0;color:#0f172a;font-size:13px;text-align:center;">{plan.DiasTexto}</td>
                  <td style="padding:10px 12px;border-bottom:1px solid #e2e8f0;color:#475569;font-size:12px;">{WebUtility.HtmlEncode(plan.Periodo)}</td>
                  <td style="padding:10px 12px;border-bottom:1px solid #e2e8f0;color:#475569;font-size:12px;">{WebUtility.HtmlEncode(plan.TipoVacaciones)}</td>
                </tr>
                """);
        }

        return $"""
            <!DOCTYPE html>
            <html lang="es">
            <body style="margin:0;padding:0;background:#f1f5f9;font-family:Segoe UI,Arial,sans-serif;color:#0f172a;">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background:#f1f5f9;padding:24px 12px;">
                <tr><td align="center">
                  <table role="presentation" width="640" cellspacing="0" cellpadding="0" style="max-width:640px;width:100%;background:#ffffff;border:1px solid #e2e8f0;border-radius:12px;overflow:hidden;">
                    <tr><td style="padding:20px 24px;background:{color};color:#ffffff;">
                      <div style="font-size:12px;letter-spacing:.08em;text-transform:uppercase;opacity:.85;">{company}</div>
                      <div style="font-size:22px;font-weight:700;margin-top:4px;">Tus próximas vacaciones planificadas</div>
                    </td></tr>
                    <tr><td style="padding:24px;">
                      <p style="margin:0 0 12px;font-size:14px;line-height:1.55;">Hola <strong>{employee}</strong>:</p>
                      <p style="margin:0 0 16px;font-size:14px;line-height:1.55;color:#334155;">
                        Te compartimos las fechas que tu jefe directo planificó para que las registres en BUK.
                      </p>
                      <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="border-collapse:collapse;border:1px solid #e2e8f0;border-radius:8px;overflow:hidden;">
                        <thead>
                          <tr style="background:#eff6ff;">
                            <th align="left" style="padding:9px 12px;font-size:11px;text-transform:uppercase;color:#1e3a8a;">Inicio</th>
                            <th align="left" style="padding:9px 12px;font-size:11px;text-transform:uppercase;color:#1e3a8a;">Fin</th>
                            <th align="center" style="padding:9px 12px;font-size:11px;text-transform:uppercase;color:#1e3a8a;">Días</th>
                            <th align="left" style="padding:9px 12px;font-size:11px;text-transform:uppercase;color:#1e3a8a;">Planificación histórica</th>
                            <th align="left" style="padding:9px 12px;font-size:11px;text-transform:uppercase;color:#1e3a8a;">Tipo</th>
                          </tr>
                        </thead>
                        <tbody>{rows}</tbody>
                        <tfoot>
                          <tr style="background:#f8fafc;">
                            <td colspan="2" style="padding:10px 12px;font-size:12px;font-weight:700;color:#334155;">Total planificado</td>
                            <td style="padding:10px 12px;font-size:14px;font-weight:700;color:#1e3a8a;text-align:center;">{total.ToString("0.##", CultureInfo.InvariantCulture)}</td>
                            <td colspan="2" style="padding:10px 12px;font-size:12px;color:#64748b;">días calendario</td>
                          </tr>
                        </tfoot>
                      </table>
                      <div style="margin-top:18px;padding:14px 16px;background:#fffbeb;border:1px solid #fde68a;border-radius:8px;font-size:13px;line-height:1.55;color:#92400e;">
                        <strong>Importante:</strong> registra tus solicitudes en BUK usando exactamente estas fechas.
                        Cualquier cambio debe coordinarse previamente con tu jefe directo.
                        Esta planificación no equivale a una aprobación oficial de vacaciones.
                      </div>
                      <p style="margin:18px 0 0;font-size:13px;line-height:1.55;color:#475569;">
                        Responsable de la planificación: <strong>{manager}</strong><br />
                        Fecha de emisión: <strong>{emissionDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}</strong>
                      </p>
                      <p style="margin:20px 0 0;font-size:11px;line-height:1.5;color:#94a3b8;">
                        Este correo se generó automáticamente. No respondas a este mensaje.
                      </p>
                    </td></tr>
                  </table>
                </td></tr>
              </table>
            </body>
            </html>
            """;
    }

    public static byte[] BuildExcel(
        string employeeName,
        string managerName,
        IReadOnlyList<PlanificacionEnvioSnapshotDto> plans,
        PlanificacionEnvioOptions options,
        DateOnly emissionDate,
        string? logoPath)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Planificación");

        var blue = XLColor.FromHtml(options.ColorCorporativo);
        var dark = XLColor.FromHtml("#0F172A");
        var muted = XLColor.FromHtml("#475569");
        var border = XLColor.FromHtml("#DBE3EE");

        var row = 1;
        if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
        {
            try
            {
                using var stream = File.OpenRead(logoPath);
                var picture = sheet.AddPicture(stream);
                picture.MoveTo(sheet.Cell("A1"));
                picture.Width = 118;
                picture.Height = 42;
                row = 3;
            }
            catch (Exception)
            {
                // El adjunto no debe fallar si el logo no está disponible o no es una imagen válida.
                row = 1;
            }
        }

        sheet.Cell(row, 1).Value = options.NombreEmpresa;
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontSize = 11;
        sheet.Cell(row, 1).Style.Font.FontColor = blue;

        row++;
        sheet.Cell(row, 1).Value = "Planificación de vacaciones";
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontSize = 18;
        sheet.Cell(row, 1).Style.Font.FontColor = dark;
        sheet.Range(row, 1, row, 5).Merge();

        row += 2;
        WriteMeta(sheet, row++, "Colaborador", employeeName);
        WriteMeta(sheet, row++, "Responsable de planificación", managerName);
        WriteMeta(sheet, row++, "Fecha de emisión", emissionDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));

        row++;
        var headerRow = row;
        var headers = new[] { "Fecha inicio", "Fecha fin", "Días", "Tipo de vacaciones", "Planificación histórica" };
        for (var column = 0; column < headers.Length; column++)
        {
            var cell = sheet.Cell(headerRow, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = blue;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        foreach (var plan in plans.OrderBy(plan => plan.StartDate).ThenBy(plan => plan.PlanId))
        {
            row++;
            var start = sheet.Cell(row, 1);
            start.Value = plan.StartDate.ToDateTime(TimeOnly.MinValue);
            start.Style.DateFormat.Format = "dd/mm/yyyy";
            var end = sheet.Cell(row, 2);
            end.Value = plan.EndDate.ToDateTime(TimeOnly.MinValue);
            end.Style.DateFormat.Format = "dd/mm/yyyy";
            sheet.Cell(row, 3).Value = plan.Days;
            sheet.Cell(row, 4).Value = plan.TipoVacaciones;
            sheet.Cell(row, 5).Value = plan.Periodo;
            sheet.Range(row, 1, row, 5).Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            sheet.Range(row, 1, row, 5).Style.Border.BottomBorderColor = border;
        }

        row++;
        sheet.Cell(row, 2).Value = "Total de días";
        sheet.Cell(row, 2).Style.Font.Bold = true;
        sheet.Cell(row, 2).Style.Font.FontColor = muted;
        sheet.Cell(row, 3).Value = plans.Sum(plan => plan.Days);
        sheet.Cell(row, 3).Style.Font.Bold = true;
        sheet.Cell(row, 3).Style.Font.FontColor = blue;
        sheet.Range(row, 1, row, 5).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");

        row += 2;
        sheet.Cell(row, 1).Value = "Nota";
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontColor = dark;
        row++;
        sheet.Cell(row, 1).Value = "Registra tus solicitudes en BUK usando exactamente estas fechas. Cualquier cambio debe coordinarse con tu jefe directo. Esta planificación no equivale a una aprobación oficial.";
        sheet.Cell(row, 1).Style.Font.FontColor = muted;
        sheet.Cell(row, 1).Style.Alignment.WrapText = true;
        sheet.Range(row, 1, row, 5).Merge();
        sheet.Row(row).Height = 34;

        sheet.Column(1).Width = 18;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 10;
        sheet.Column(4).Width = 24;
        sheet.Column(5).Width = 24;
        sheet.SheetView.FreezeRows(headerRow);

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    public static string BuildFileName(string employeeName, DateOnly date)
    {
        var safe = string.Concat(employeeName.Select(character =>
            char.IsLetterOrDigit(character) ? character : '_'));
        safe = string.Join('_', safe.Split('_', StringSplitOptions.RemoveEmptyEntries));
        return $"Planificacion_Vacaciones_{safe}_{date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.xlsx";
    }

    private static void WriteMeta(IXLWorksheet sheet, int row, string label, string value)
    {
        sheet.Cell(row, 1).Value = label;
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml("#64748B");
        sheet.Cell(row, 2).Value = value;
        sheet.Cell(row, 2).Style.Font.FontColor = XLColor.FromHtml("#0F172A");
    }
}
