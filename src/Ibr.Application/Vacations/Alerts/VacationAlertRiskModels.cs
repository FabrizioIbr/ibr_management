namespace Ibr.Application.Vacations.Alerts;

/// <summary>
/// Tramo de riesgo que se comunica al aprobador. Un colaborador puede tener varios tramos
/// (uno por periodo/bolsa) y cada uno conserva su vencimiento y clasificación.
/// </summary>
public sealed record VacationAlertRiskPeriod(
    string Periodo,
    string Bolsa,
    DateOnly? VenceEl,
    decimal Dias,
    string Clasificacion,
    int? LedgerId,
    string? VinculoLaboralId = null,
    string? EarningPeriodId = null)
{
    public string ClasificacionLabel => Clasificacion switch
    {
        VacationAlertRiskClass.Regularizacion => "Regularización",
        VacationAlertRiskClass.Acumulado => "Acumulado protegido",
        VacationAlertRiskClass.Critico => "Crítico",
        VacationAlertRiskClass.Alto => "Alto",
        _ => Clasificacion
    };
}

/// <summary>Clasificaciones del informe inicial de riesgo. No es el estado oficial de Buk.</summary>
public static class VacationAlertRiskClass
{
    public const string Regularizacion = "regularizacion";
    public const string Acumulado = "acumulado";
    public const string Critico = "critico";
    public const string Alto = "alto";
    public const string Bloqueado = "bloqueado";

    public static int Rank(string? value) => value switch
    {
        Regularizacion => 0,
        Acumulado => 1,
        Critico => 2,
        Alto => 3,
        _ => 4
    };

    public static string Label(string? value) => value switch
    {
        Regularizacion => "Regularización",
        Acumulado => "Acumulado protegido",
        Critico => "Crítico",
        Alto => "Alto",
        Bloqueado => "Ledger bloqueado",
        _ => "Normal"
    };
}

/// <summary>
/// Resultado de riesgo y cobertura de un colaborador. Los días de cobertura se asignan contra
/// los tramos de riesgo respetando FIFO y vencimiento, por lo que nunca superan la necesidad.
/// </summary>
public sealed record VacationAlertEmployeeRisk(
    decimal DiasRiesgo,
    decimal DiasVencidos,
    decimal DiasAcumulados,
    decimal DiasCriticos,
    decimal DiasAltos,
    decimal DiasPlanificadosValidos,
    decimal DiasRegistradosBuk,
    decimal DiasAprobadosBuk,
    decimal CoberturaUnica,
    decimal DiasPendientes,
    string Clasificacion,
    string PoliticaVencidos,
    IReadOnlyList<VacationAlertRiskPeriod> Periodos,
    bool LedgerBloqueado)
{
    public bool TieneRiesgo => !LedgerBloqueado && DiasRiesgo > 0m;

    public static VacationAlertEmployeeRisk Bloqueado(string politica) =>
        new(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, VacationAlertRiskClass.Bloqueado, politica, [], true);
}
