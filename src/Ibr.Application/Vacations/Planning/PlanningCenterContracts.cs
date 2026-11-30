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

// Contrato del motor de dos ejes (Ritmo + Forma). Puro y determinista.
public sealed record EntradaRitmo(
    DateOnly FechaReferencia,
    DateOnly FechaLimite,
    decimal DiasEnRiesgo,
    decimal SaldoUsable,
    string? Nivel = null,
    int SeparacionMinimaDias = 1,
    int MesesVencimiento = 6,
    int MaxDiasEleccion = 5,
    decimal TasaDevengoMensual = 2.5m,
    IReadOnlyDictionary<string, int?>? CapacidadesPorNivel = null,
    int CapacidadComodaMaxima = 8,
    int BloqueRecomendado = 8,
    bool AvisoUltimoMesLibre = true);

public sealed record CurvaPisoItem(
    DateOnly Mes,
    decimal Piso,
    bool Viable,
    string? Motivo,
    decimal Obligatorio,
    decimal Eleccion,
    string Zona = "Obligatoria",
    int DiasDisponibles = 0,
    decimal Recomendado = 0m,
    decimal HolguraMeses = 0m,
    decimal MinimoEsteMes = 0m,
    decimal MinimoMesSiguiente = 0m);

public sealed record AdelantoRitmo(
    DateOnly? FechaCobertura,
    decimal SaldoProyectadoAlCierre,
    decimal NoCubierto);

public sealed record MensajePrincipal(
    string Codigo,
    string Texto,
    string Severidad,
    IReadOnlyDictionary<string, string> Parametros);

public sealed record AdvertenciaRitmo(
    string Nivel,
    string Codigo,
    bool RequiereJustificacion,
    IReadOnlyDictionary<string, string> Parametros);

public sealed record SupuestoRitmo(
    string Nombre,
    string Valor,
    string Fuente);

public sealed record ResultadoRitmo(
    string Modo,
    decimal S,
    int M,
    decimal PisoActual,
    decimal EleccionActual,
    IReadOnlyList<CurvaPisoItem> CurvaPiso,
    DateOnly? UltimoMesViable,
    decimal PerdidaInevitable,
    int? CapacidadMensualNivel,
    AdelantoRitmo? Adelanto,
    MensajePrincipal MensajePrincipal,
    IReadOnlyList<AdvertenciaRitmo> Advertencias,
    IReadOnlyList<SupuestoRitmo> Supuestos,
    DateOnly? UltimoMesRecuperable = null,
    int MesesRestantesAntesDeReduccion = 0,
    decimal PerdidaEstimada = 0m,
    decimal Holgura = 0m,
    DateOnly? FechaLimite = null,
    int K = 0,
    int N = 0);

public sealed record BloqueSimulacion(DateOnly Inicio, DateOnly Fin, int? Id = null);

public sealed record EntradaSimulacion(
    EntradaRitmo Base,
    IReadOnlyList<BloqueSimulacion> Bloques,
    IReadOnlyList<BloqueSimulacion>? Existentes = null);

public sealed record ImpactoMesSimulacion(
    DateOnly Mes,
    int Tomados,
    decimal Piso,
    bool Cumple,
    decimal Excedente,
    decimal Obligatorio = 0m,
    decimal Eleccion = 0m,
    string Zona = "Exigible",
    int DiasExistentes = 0,
    decimal HolguraMeses = 0m,
    decimal MinimoEsteMes = 0m,
    decimal MinimoMesSiguiente = 0m);

public sealed record DeltaPisoMes(
    DateOnly Mes,
    decimal Antes,
    decimal Despues,
    decimal Delta);

public sealed record ImpactoPlan(
    int DiasBloque,
    IReadOnlyList<DateOnly> MesesAfectados,
    IReadOnlyList<ImpactoMesSimulacion> Meses,
    decimal SPosterior,
    int MPosterior,
    IReadOnlyList<CurvaPisoItem> CurvaPosterior,
    IReadOnlyList<DeltaPisoMes> DeltaPiso,
    IReadOnlyList<AdvertenciaRitmo> Advertencias);

