namespace Ibr.Application.Vacations.Planning.Contratos;

public sealed record SolicitudSimulacion(
    int EmpleadoId,
    int JefeId,
    string Politica,
    DateOnly FechaCorte,
    int HorizonteMeses,
    EscenarioPlan Escenario,
    IReadOnlyList<BloquePropuesto> BloquesPropuestos,
    IReadOnlyList<MesHolguraSolicitado> MesesHolgura,
    string? EscenarioBaseId,
    string? VersionDatos);

public sealed record BloquePropuesto(
    int? Id,
    DateOnly Inicio,
    DateOnly Fin,
    bool EsAdelantoSolicitado = false);

public sealed record MesHolguraSolicitado(
    int Anio,
    int Mes,
    bool Bloqueado);

public sealed record ResultadoSimulacion(
    string SimulacionId,
    DateTimeOffset GeneradoEn,
    EscenarioPlan Escenario,
    Disponibilidad Disponibilidad,
    Riesgo Riesgo,
    IReadOnlyList<BloqueSimulado> Bloques,
    IReadOnlyList<MesAnalizado> Meses,
    Impacto Impacto,
    Recomendacion Recomendacion,
    IReadOnlyList<Advertencia> Advertencias,
    CalidadDatos CalidadDatos);

public sealed record Disponibilidad(
    decimal TotalDias,
    decimal ConsumidoDias,
    decimal DisponibleDias,
    decimal EnRiesgoDias,
    IReadOnlyList<BolsaDisponible> Bolsas);

public sealed record BolsaDisponible(
    string Codigo,
    string Nombre,
    int Orden,
    decimal TotalDias,
    decimal ConsumidoDias,
    decimal DisponibleDias,
    decimal SePierdeDias,
    DateOnly? VenceEl);

public sealed record Riesgo(
    decimal EnRiesgoDias,
    decimal CubiertoDias,
    decimal SinCubrirDias,
    decimal PorPlanificarDias,
    string Modo,
    DateOnly? FechaLimite,
    string Nivel);

public sealed record BloqueSimulado(
    int Id,
    int Orden,
    DateOnly Inicio,
    DateOnly Fin,
    decimal Dias,
    string Estado,
    IReadOnlyList<ConsumoBolsa> Consumo,
    Adelanto? Adelanto,
    IReadOnlyList<DiasPorMes> DiasPorMes,
    IReadOnlyList<Advertencia> Advertencias);

public sealed record ConsumoBolsa(
    string Bolsa,
    decimal Dias,
    DateOnly? VenceEl,
    int Orden);

public sealed record Adelanto(
    bool EsAdelanto,
    decimal Dias,
    string? Motivo,
    DateOnly? FechaGeneracion);

public sealed record DiasPorMes(
    int Anio,
    int Mes,
    decimal Dias);

public sealed record MesAnalizado(
    int Anio,
    int Mes,
    decimal RiesgoDias,
    decimal SaldoProyectadoDias,
    bool Holgura,
    bool Viable,
    string Motivo,
    decimal BloqueObligatorioDias,
    decimal EleccionDias);

public sealed record Impacto(
    string EscenarioBaseId,
    string EscenarioComparadoId,
    IReadOnlyList<DeltaImpacto> Deltas);

public sealed record DeltaImpacto(
    string Campo,
    string Etiqueta,
    decimal? Antes,
    decimal? Despues,
    decimal? Diferencia,
    string Unidad,
    string Tono);

public sealed record Recomendacion(
    string Codigo,
    IReadOnlyDictionary<string, string> Parametros,
    string Severidad,
    string AccionSugerida);

public sealed record Advertencia(
    string Nivel,
    string Codigo,
    bool RequiereJustificacion,
    IReadOnlyDictionary<string, string> Parametros);

public sealed record EscenarioPlan(
    string Id,
    string Nombre,
    bool EsBase,
    DateOnly FechaInicio,
    DateOnly FechaFin,
    string Estado,
    IReadOnlyList<BloqueSimulado>? Bloques = null);

public sealed record CalidadDatos(
    bool Completa,
    bool EsStale,
    string Fuente,
    DateTimeOffset? ActualizadoEn,
    IReadOnlyList<string> Inconsistencias);
