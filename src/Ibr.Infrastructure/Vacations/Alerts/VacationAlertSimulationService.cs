using Ibr.Application.Auth;
using Ibr.Application.Mail;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ibr.Infrastructure.Vacations.Alerts;

/// <summary>
/// Simulador del informe inicial. Reutiliza el cálculo real y el generador de plantilla, pero
/// no escribe alertas ni notificaciones: solo devuelve la vista previa y envía una copia a un
/// destinatario de prueba autorizado.
/// </summary>
internal sealed class VacationAlertSimulationService(
    VacationAlertReportBuilder reportBuilder,
    IMailService mailService,
    IOptions<VacationAlertsOptions> options,
    IImpersonationWriteGuard writeGuard,
    TimeProvider clock,
    ILogger<VacationAlertSimulationService> logger) : IVacationAlertSimulationService
{
    public Task<IReadOnlyList<VacationAlertSimulationApproverDto>> GetApproversAsync(
        CancellationToken cancellationToken = default) =>
        reportBuilder.GetApproversAsync(cancellationToken);

    public async Task<VacationAlertSimulationPreviewDto?> PrepareAsync(
        int aprobadorEmployeeId,
        string? destinatarioPrueba = null,
        CancellationToken cancellationToken = default)
    {
        var period = VacationAlertCalendar.PeriodoDe(clock.PeruToday());
        var build = await reportBuilder.BuildAsync(period, aprobadorEmployeeId, cancellationToken);
        var report = build.Aprobadores.FirstOrDefault(item => item.AprobadorEmployeeId == aprobadorEmployeeId);
        if (report is null) return null;

        var testRecipient = VacationAlertTestRecipientPolicy.Normalize(destinatarioPrueba)
            ?? VacationAlertTestRecipientPolicy.Normalize(report.AprobadorEmail)
            ?? string.Empty;
        var (subject, body) = VacationAlertEmailBuilder.Build(
            report.AprobadorNombre,
            report.Periodo,
            report.FechaInforme,
            report.FechaLimitePlanificacion,
            report.FechaLimiteRegistroBuk,
            report.Colaboradores,
            report.Bloqueados,
            report.DiasRiesgoTotal,
            report.DiasPlanificados,
            report.DiasRegistrados,
            report.DiasAprobados,
            report.CoberturaRiesgo,
            esPrueba: true,
            testRecipient: testRecipient);

        var colaboradores = report.Colaboradores
            .Select(item => new VacationAlertSimulationEmployeeDto(
                item.EmployeeId,
                item.FullName,
                item.Email,
                item.BossName,
                item.Risk.Clasificacion,
                VacationAlertRiskClass.Label(item.Risk.Clasificacion),
                item.Risk.DiasRiesgo,
                item.Risk.DiasVencidos,
                item.Risk.DiasAcumulados,
                item.Risk.DiasCriticos,
                item.Risk.DiasAltos,
                item.Risk.DiasPlanificadosValidos,
                item.Risk.DiasRegistradosBuk,
                item.Risk.DiasAprobadosBuk,
                item.Risk.CoberturaUnica,
                item.Risk.DiasPendientes,
                item.Risk.PoliticaVencidos,
                item.Risk.Periodos
                    .Select(periodItem => new VacationAlertSimulationPeriodDto(
                        periodItem.Periodo,
                        periodItem.Bolsa,
                        periodItem.VenceEl,
                        periodItem.Dias,
                        periodItem.Clasificacion,
                        periodItem.ClasificacionLabel))
                    .ToList()))
            .ToList();

        var bloqueados = report.Bloqueados
            .Select(item => new VacationAlertSimulationBlockedDto(item.EmployeeId, item.FullName, item.Motivo))
            .ToList();

        return new VacationAlertSimulationPreviewDto(
            report.AprobadorEmployeeId,
            report.AprobadorNombre,
            report.AprobadorEmail,
            report.GerenteNombre,
            report.Periodo,
            report.FechaInforme,
            report.FechaLimitePlanificacion,
            report.FechaLimiteRegistroBuk,
            report.InformeCompleto,
            report.DiasRiesgoTotal,
            report.DiasPlanificados,
            report.DiasRegistrados,
            report.DiasAprobados,
            report.CoberturaRiesgo,
            colaboradores,
            bloqueados,
            report.AprobadorEmail is null ? [] : [report.AprobadorEmail],
            CcOriginal: null,
            BccOriginal: null,
            testRecipient,
            options.Value.DominiosAutorizados.ToArray(),
            options.Value.PermitirEnvioPrueba
                ? null
                : "El envío de prueba está deshabilitado (VacationAlerts:PermitirEnvioPrueba=false).",
            subject,
            body);
    }

    public async Task<VacationAlertSimulationSendResult> SendTestAsync(
        VacationAlertSimulationSendRequest request,
        CancellationToken cancellationToken = default)
    {
        // El envío es un efecto externo: bajo suplantación se deniega igual que una escritura.
        await writeGuard.EnsureCanWriteAsync(cancellationToken);

        if (!options.Value.PermitirEnvioPrueba)
        {
            return new(false, "El envío de prueba está deshabilitado (VacationAlerts:PermitirEnvioPrueba=false).", null, null);
        }

        var recipient = VacationAlertTestRecipientPolicy.Normalize(request.DestinatarioPrueba);
        if (recipient is null)
        {
            return new(false, "Indica un destinatario de prueba válido.", null, null);
        }

        if (!VacationAlertTestRecipientPolicy.IsAuthorized(recipient, options.Value.DominiosAutorizados, out var domainError))
        {
            return new(false, domainError, null, recipient);
        }

        var preview = await PrepareAsync(request.AprobadorEmployeeId, recipient, cancellationToken);
        if (preview is null)
        {
            return new(false, "No se encontró el aprobador o no tiene colaboradores en riesgo para simular.", null, recipient);
        }

        if (preview.Bloqueo is not null)
        {
            return new(false, preview.Bloqueo, null, recipient);
        }

        try
        {
            await mailService.SendAsync(
                new MailRequest(
                    [recipient],
                    preview.Asunto,
                    preview.CuerpoHtml,
                    IsHtml: true,
                    Cc: null,
                    Bcc: null,
                    Attachments: null),
                cancellationToken);

            logger.LogInformation(
                "Simulación de alerta vacacional enviada. ActorUserId={ActorUserId}; AprobadorEmployeeId={AprobadorEmployeeId}; " +
                "DestinatarioPrueba={Destinatario}; Asunto={Asunto}; AlertasOficialesCreadas=0; DespachoAutomatico=false.",
                request.ActorUserId,
                request.AprobadorEmployeeId,
                recipient,
                preview.Asunto);

            return new(true, null, preview.Asunto, recipient);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Falló el envío de prueba de la alerta vacacional. ActorUserId={ActorUserId}; AprobadorEmployeeId={AprobadorEmployeeId}; DestinatarioPrueba={Destinatario}.",
                request.ActorUserId,
                request.AprobadorEmployeeId,
                recipient);

            return new(false, "No se pudo enviar el correo de prueba: " + exception.Message, preview.Asunto, recipient);
        }
    }
}
