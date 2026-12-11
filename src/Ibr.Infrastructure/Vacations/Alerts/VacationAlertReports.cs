using Ibr.Application.Vacations.Alerts;

namespace Ibr.Infrastructure.Vacations.Alerts;

internal sealed record VacationAlertReportBuildResult(
    DateOnly Periodo,
    DateOnly FechaInforme,
    DateOnly FechaLimitePlanificacion,
    DateOnly FechaLimiteRegistroBuk,
    IReadOnlyList<VacationAlertApproverReport> Aprobadores,
    IReadOnlyList<VacationAlertUnresolved> SinAprobador,
    IReadOnlyList<VacationAlertBlockedReport> Bloqueados)
{
    public bool InformeCompleto => SinAprobador.Count == 0 && Bloqueados.Count == 0;
}

internal sealed record VacationAlertApproverReport(
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    int? GerenteEmployeeId,
    string? GerenteNombre,
    DateOnly Periodo,
    DateOnly FechaInforme,
    DateOnly FechaLimitePlanificacion,
    DateOnly FechaLimiteRegistroBuk,
    decimal DiasRiesgoTotal,
    decimal DiasPlanificados,
    decimal DiasRegistrados,
    decimal DiasAprobados,
    decimal CoberturaRiesgo,
    IReadOnlyList<VacationAlertEmployeeReport> Colaboradores,
    IReadOnlyList<VacationAlertBlockedReport> Bloqueados,
    string Asunto,
    string CuerpoHtml)
{
    public bool InformeCompleto => Bloqueados.Count == 0;
}

internal sealed record VacationAlertEmployeeReport(
    int EmployeeId,
    string FullName,
    string Email,
    int? BossEmployeeId,
    string? BossName,
    VacationAlertEmployeeRisk Risk);

internal sealed record VacationAlertBlockedReport(
    int EmployeeId,
    string FullName,
    string Motivo);
