using System.Globalization;
using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Remuneraciones;

/// <summary>Datos de contraste cargados de la base. Todo es de solo lectura.</summary>
public sealed record HistoricalReferenceData(
    IReadOnlyDictionary<string, EmpleadoHistoricoDto> EmpleadosPorDocumento,
    IReadOnlyList<MovimientoHistoricoDto> Movimientos,
    IReadOnlyList<LedgerHistoricoDto> Ledger,
    IReadOnlyList<AcuerdoHistoricoDto> Acuerdos,
    IReadOnlyList<AcuerdoHistoricoDto> Convenios);

/// <summary>
/// Construye el inventario y la propuesta de incorporación histórica. Es una función pura: no
/// escribe, no reordena datos de entrada y produce el mismo resultado ante la misma evidencia.
/// </summary>
public static class VacationHistoricalReconciler
{
    private const decimal Tolerance = 0.01m;

    public static ConciliacionHistoricaInventarioDto Build(
        HistoricalSourceData source,
        HistoricalReferenceData reference,
        bool simulation)
    {
        var warnings = source.Advertencias.ToList();
        var saldoByEmployee = reference.Ledger
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.PendingBalance));
        var saldoRunning = new Dictionary<int, decimal>();
        var evidenceByEmployeePeriod = reference.Ledger
            .GroupBy(row => (row.EmployeeId, Period: NormalizePeriod(row.Period)))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.AccumulatedDays));

        var reversedIds = reference.Movimientos
            .Where(movement => movement.State == VacationMovementState.Vigente
                               && movement.ReversalOfMovementId is not null)
            .Select(movement => movement.ReversalOfMovementId!.Value)
            .ToHashSet();
        var activeMovements = reference.Movimientos
            .Where(movement => movement.State == VacationMovementState.Vigente
                               && movement.ReversalOfMovementId is null
                               && !reversedIds.Contains(movement.Id))
            .ToList();

        var conflicts = source.Conflictos
            .Select(conflict => (conflict.Tipo, Documento: conflict.Documento, Periodo: NormalizePeriod(conflict.Periodo)))
            .ToHashSet();

        var evidence = BuildEvidence(source.Evidencia, reference.EmpleadosPorDocumento);
        var ledgerCompensated = reference.Ledger
            .GroupBy(row => (row.EmployeeId, Period: NormalizePeriod(row.Period)))
            .ToDictionary(group => group.Key, group => group.Sum(row => Math.Abs(row.CompensatedDays)));
        var remainingLedgerCompensated = ledgerCompensated
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var records = new List<ConciliacionHistoricaRegistroDto>();

        var orderedPurchases = source.Compras
            .Select(row => (Row: row, EmployeeId: ResolveEmployee(row, reference).EmployeeId))
            .OrderBy(item => item.EmployeeId ?? int.MaxValue)
            .ThenBy(item => item.Row.Periodo, StringComparer.Ordinal)
            .ThenBy(item => item.Row.FechaInicio ?? DateOnly.MaxValue)
            .ThenBy(item => item.Row.Fila)
            .Select(item => item.Row)
            .ToList();

        foreach (var row in orderedPurchases)
        {
            var record = BuildPurchase(row, reference, activeMovements, evidence, evidenceByEmployeePeriod,
                ledgerCompensated, remainingLedgerCompensated, conflicts, saldoByEmployee, saldoRunning);
            records.Add(record);
        }

        foreach (var row in source.Acumulaciones)
        {
            var record = BuildAccumulation(row, reference, activeMovements, evidence, evidenceByEmployeePeriod,
                conflicts, saldoByEmployee, saldoRunning);
            records.Add(record);
        }

        records = records
            .OrderBy(record => record.Tipo, StringComparer.Ordinal)
            .ThenBy(record => record.EmployeeId ?? int.MaxValue)
            .ThenBy(record => record.Periodo, StringComparer.Ordinal)
            .ThenBy(record => record.Id, StringComparer.Ordinal)
            .ToList();

        var suspense = activeMovements
            .Where(movement => string.Equals(movement.SourceRecordKey, VacationOpeningComponent.Suspense,
                                  StringComparison.OrdinalIgnoreCase)
                              && string.IsNullOrWhiteSpace(movement.Period))
            .ToList();
        if (suspense.Count > 0)
        {
            var ids = string.Join(", ", suspense.Select(movement => movement.EmployeeId).Distinct().OrderBy(id => id));
            warnings.Add($"Existen {suspense.Count} compensaciones Opening:Suspense sin período (EmployeeID {ids}); no se imputan automáticamente.");
        }

        var summary = BuildSummary(source, records);
        warnings.Add("Solo lectura: la simulación no inserta en Acuerdos_Compra ni en Convenios_Acumulacion.");
        warnings.Add("Las coincidencias exactas entre archivos se deduplican; coincidir en empleado, período y días no se usa por sí solo como prueba de identidad.");

        return new ConciliacionHistoricaInventarioDto(records, summary, warnings, simulation);
    }

    private static ConciliacionHistoricaRegistroDto BuildPurchase(
        RegistroFuenteHistoricaDto row,
        HistoricalReferenceData reference,
        IReadOnlyList<MovimientoHistoricoDto> activeMovements,
        IReadOnlyDictionary<(int EmployeeId, string Period), EvidenciaHistoricaDto> evidence,
        IReadOnlyDictionary<(int EmployeeId, string Period), decimal> ledgerAccumulated,
        IReadOnlyDictionary<(int EmployeeId, string Period), decimal> ledgerCompensatedByPeriod,
        Dictionary<(int EmployeeId, string Period), decimal> remainingLedgerCompensated,
        IReadOnlySet<(string Tipo, string Documento, string Periodo)> conflicts,
        IReadOnlyDictionary<int, decimal> saldoByEmployee,
        Dictionary<int, decimal> saldoRunning)
    {
        var (employee, employeeId, status, vinculo) = ResolveEmployee(row, reference);
        var period = row.Periodo;
        var sourceRecordKey = VacationHistoricalSourceReader.BuildSourceRecordKey(row);
        var ledgerCompensated = FindLedgerCompensated(reference, employeeId, period);
        var ledgerKey = employeeId is { } ledgerEmployeeId ? (ledgerEmployeeId, period) : default;
        var ledgerAvailable = employeeId is null
            ? 0m
            : remainingLedgerCompensated.GetValueOrDefault(ledgerKey);
        var ledgerAccumulatedDays = employeeId is { } id && ledgerAccumulated.TryGetValue((id, period), out var accumulated)
            ? accumulated
            : 0m;
        var evidencia = employeeId is { } evId && evidence.TryGetValue((evId, period), out var ev) ? ev : null;
        var saldoActual = employeeId is { } eid ? saldoByEmployee.GetValueOrDefault(eid) : (decimal?)null;
        if (employeeId is { } runningId && saldoActual is { } baseSaldo && !saldoRunning.ContainsKey(runningId))
            saldoRunning[runningId] = baseSaldo;

        string classification;
        string action;
        decimal impact = 0m;
        string motive;
        string? pending = null;
        string? coincides = null;
        string confidence;
        var destination = ConciliacionHistoricaDestino.AcuerdosCompra;
        int? movementId = null;
        var evidenceBuk = (string?)null;

        if (employee is null)
        {
            classification = ConciliacionHistoricaClasificacion.EvidenciaInsuficiente;
            action = ConciliacionHistoricaAccion.NoIncorporarAmbiguo;
            motive = "El DNI del archivo no coincide con un colaborador de la base.";
            pending = "Resolver documento/DNI del colaborador.";
            confidence = "Baja";
        }
        else if (string.IsNullOrWhiteSpace(period))
        {
            classification = ConciliacionHistoricaClasificacion.EvidenciaInsuficiente;
            action = ConciliacionHistoricaAccion.NoIncorporarAmbiguo;
            motive = "El registro no tiene período identificable; no se imputa automáticamente.";
            pending = "Identificar el período vacacional con evidencia documental.";
            confidence = "Baja";
        }
        else if (conflicts.Contains((ConciliacionHistoricaTipo.Compra, row.Documento, period)))
        {
            classification = ConciliacionHistoricaClasificacion.DiferenciaFuentes;
            action = ConciliacionHistoricaAccion.NoIncorporarAmbiguo;
            motive = "Las fuentes difieren en días para el mismo colaborador y período.";
            pending = "Conciliar los archivos antes de incorporar.";
            confidence = "Baja";
        }
        else
        {
            var movements = activeMovements
                .Where(movement => movement.EmployeeId == employeeId
                                   && (movement.Type == VacationMovementType.Compensacion
                                       || movement.Type == VacationMovementType.Compensadas)
                                   && movement.Days < 0
                                   && Math.Abs(Math.Abs(movement.Days) - row.Dias) <= Tolerance
                                   && (string.IsNullOrWhiteSpace(movement.Period)
                                       || NormalizePeriod(movement.Period) == period
                                       || NormalizePeriod(movement.EarningPeriodId) == period))
                .OrderBy(movement => movement.ReferenceId is null ? 1 : 0)
                .ThenBy(movement => movement.Id)
                .ToList();

            var existingAgreement = reference.Acuerdos
                .Where(agreement => agreement.EmployeeId == employeeId
                                    && !string.Equals(agreement.Estado, "Anulado", StringComparison.OrdinalIgnoreCase)
                                    && NormalizePeriod(agreement.Period) == period
                                    && (string.Equals(agreement.SourceRecordKey, sourceRecordKey, StringComparison.Ordinal)
                                        || Math.Abs(agreement.Dias - row.Dias) <= Tolerance))
                .OrderByDescending(agreement => agreement.SourceRecordKey == sourceRecordKey)
                .ThenByDescending(agreement => agreement.DocumentoFirmado)
                .ThenBy(agreement => agreement.Id)
                .FirstOrDefault();

            if (movements.Count > 0)
            {
                var movement = movements[0];
                movementId = movement.Id;
                coincides = $"Vacaciones_Movimientos #{movement.Id}";
                evidenceBuk = IsBukEvidence(movement.SourceSystem, movement.SourceRecordKey)
                    ? "Movimiento con evidencia Buk/C4/Opening."
                    : null;
                var linkedAgreement = movement.ReferenceType is "Compra"
                                      && movement.ReferenceId is not null;
                classification = linkedAgreement
                    ? ConciliacionHistoricaClasificacion.ContabilizadaIdentificada
                    : ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento;
                action = linkedAgreement
                    ? ConciliacionHistoricaAccion.Ninguna
                    : ConciliacionHistoricaAccion.VincularDocumento;
                motive = linkedAgreement
                    ? "La compensación ya está contabilizada y vinculada a un acuerdo de compra."
                    : "La compensación ya está contabilizada; solo falta vincular el documento sin repetir el descuento.";
                pending = linkedAgreement ? null : "Número y fecha del documento de compra.";
                confidence = linkedAgreement ? "Alta" : "Media";
                ConsumeLedger(remainingLedgerCompensated, ledgerKey, row.Dias);
            }
            else if (existingAgreement is not null)
            {
                coincides = $"Acuerdos_Compra #{existingAgreement.Id}";
                classification = existingAgreement.DocumentoFirmado
                    ? ConciliacionHistoricaClasificacion.ContabilizadaIdentificada
                    : ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento;
                action = existingAgreement.DocumentoFirmado
                    ? ConciliacionHistoricaAccion.Ninguna
                    : ConciliacionHistoricaAccion.VincularDocumento;
                motive = existingAgreement.DocumentoFirmado
                    ? "El acuerdo histórico ya existe, está firmado y no requiere otro descuento."
                    : "El acuerdo histórico ya existe; completar su documentación no debe generar otro descuento.";
                pending = existingAgreement.DocumentoFirmado ? null : "Documento firmado y subida a Buk.";
                confidence = "Media";
                ConsumeLedger(remainingLedgerCompensated, ledgerKey, row.Dias);
            }
            else if (ledgerAvailable + Tolerance >= row.Dias)
            {
                coincides = "Vacaciones_LedgerFinal (Compensadas)";
                classification = ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento;
                action = ConciliacionHistoricaAccion.VincularDocumento;
                motive = "El Ledger del período ya reconoce la compensación; vincular el documento no debe repetir el descuento.";
                pending = "Número y fecha del documento de compra.";
                confidence = "Media";
                ConsumeLedger(remainingLedgerCompensated, ledgerKey, row.Dias);
            }
            else if (ledgerAvailable > Tolerance)
            {
                classification = ConciliacionHistoricaClasificacion.DiferenciaFuentes;
                action = ConciliacionHistoricaAccion.RevisarPeriodo;
                motive = $"El Ledger reconoce {ledgerAvailable:0.##} días compensados del período, menos que los {row.Dias:0.##} del archivo. No se aplica descuento.";
                pending = "Conciliar días reconocidos en Ledger contra el archivo.";
                confidence = "Baja";
            }
            else
            {
                classification = ConciliacionHistoricaClasificacion.PendienteImputacion;
                action = ConciliacionHistoricaAccion.RevisarPeriodo;
                motive = "No hay una compensación vigente que coincida con empleado, período y días. La imputación requiere revisión.";
                pending = "Período y vínculo confirmados por Remuneraciones.";
                confidence = evidencia is not null ? "Media" : "Baja";
                impact = -Math.Abs(row.Dias);
            }
        }

        var saldoProjected = employeeId is { } projectionId
            ? saldoRunning.GetValueOrDefault(projectionId) + impact
            : saldoActual;
        if (employeeId is { } updateId) saldoRunning[updateId] = saldoProjected ?? 0m;

        return new ConciliacionHistoricaRegistroDto(
            Id: $"Compra:{row.Archivo}:{row.Hoja}:{row.Fila}",
            Tipo: ConciliacionHistoricaTipo.Compra,
            EmployeeId: employeeId,
            Documento: row.Documento,
            Colaborador: employee?.NombreCompleto ?? row.Colaborador,
            EstadoLaboral: status,
            VinculoLaboralId: vinculo,
            Periodo: string.IsNullOrWhiteSpace(period) ? null : period,
            CategoriaOriginal: row.CategoriaOriginal,
            CategoriaNormalizada: "Compra/venta de días",
            Dias: row.Dias,
            Archivo: row.Archivo,
            Hoja: row.Hoja,
            Fila: row.Fila,
            FechaInicio: row.FechaInicio,
            FechaFin: row.FechaFin,
            FechaDocumento: null,
            DocumentoLegal: null,
            MovimientoContableId: movementId,
            DiasReconocidosLedger: ledgerCompensated > 0m ? ledgerCompensated : ledgerAccumulatedDays,
            EvidenciaBuk: evidenceBuk,
            NivelConfianza: confidence,
            Clasificacion: classification,
            TablaDestino: destination,
            AccionPropuesta: action,
            ImpactoContable: impact,
            SaldoActual: saldoActual,
            SaldoProyectado: saldoProjected,
            Motivo: motive,
            EvidenciaPendiente: pending,
            CoincideCon: coincides,
            DuplicadoDe: null,
            SourceRecordKey: sourceRecordKey);
    }

    private static ConciliacionHistoricaRegistroDto BuildAccumulation(
        RegistroFuenteHistoricaDto row,
        HistoricalReferenceData reference,
        IReadOnlyList<MovimientoHistoricoDto> activeMovements,
        IReadOnlyDictionary<(int EmployeeId, string Period), EvidenciaHistoricaDto> evidence,
        IReadOnlyDictionary<(int EmployeeId, string Period), decimal> ledgerAccumulated,
        IReadOnlySet<(string Tipo, string Documento, string Periodo)> conflicts,
        IReadOnlyDictionary<int, decimal> saldoByEmployee,
        Dictionary<int, decimal> saldoRunning)
    {
        var (employee, employeeId, status, vinculo) = ResolveEmployee(row, reference);
        var period = row.Periodo;
        var sourceRecordKey = VacationHistoricalSourceReader.BuildSourceRecordKey(row);
        var ledgerDays = employeeId is { } id && ledgerAccumulated.TryGetValue((id, period), out var accumulated)
            ? accumulated
            : 0m;
        var evidencia = employeeId is { } evId && evidence.TryGetValue((evId, period), out var ev) ? ev : null;
        var saldoActual = employeeId is { } eid ? saldoByEmployee.GetValueOrDefault(eid) : (decimal?)null;
        if (employeeId is { } runningId && saldoActual is { } baseSaldo && !saldoRunning.ContainsKey(runningId))
            saldoRunning[runningId] = baseSaldo;

        string classification;
        string action;
        string motive;
        string? pending;
        string? coincides = null;
        string confidence;
        int? movementId = null;

        if (employee is null)
        {
            classification = ConciliacionHistoricaClasificacion.EvidenciaInsuficiente;
            action = ConciliacionHistoricaAccion.NoIncorporarAmbiguo;
            motive = "El DNI del archivo no coincide con un colaborador de la base.";
            pending = "Resolver documento/DNI del colaborador.";
            confidence = "Baja";
        }
        else if (string.IsNullOrWhiteSpace(period))
        {
            classification = ConciliacionHistoricaClasificacion.EvidenciaInsuficiente;
            action = ConciliacionHistoricaAccion.NoIncorporarAmbiguo;
            motive = "La acumulación no tiene período identificable; no se declara protegida.";
            pending = "Identificar el período con evidencia documental.";
            confidence = "Baja";
        }
        else if (conflicts.Contains((ConciliacionHistoricaTipo.Acumulacion, row.Documento, period)))
        {
            classification = ConciliacionHistoricaClasificacion.DiferenciaFuentes;
            action = ConciliacionHistoricaAccion.NoIncorporarAmbiguo;
            motive = "Las fuentes difieren en días para la misma acumulación.";
            pending = "Conciliar los archivos antes de acreditar la protección.";
            confidence = "Baja";
        }
        else
        {
            var convenio = reference.Convenios
                .Where(item => item.EmployeeId == employeeId
                               && !string.Equals(item.Estado, "Anulado", StringComparison.OrdinalIgnoreCase)
                               && NormalizePeriod(item.Period) == period
                               && (string.Equals(item.SourceRecordKey, sourceRecordKey, StringComparison.Ordinal)
                                   || Math.Abs(item.Dias - row.Dias) <= Tolerance))
                .OrderByDescending(item => item.SourceRecordKey == sourceRecordKey)
                .ThenByDescending(item => item.DocumentoFirmado)
                .ThenBy(item => item.Id)
                .FirstOrDefault();

            var movement = activeMovements
                .Where(item => item.EmployeeId == employeeId
                               && item.Type == VacationMovementType.Vencimiento
                               && item.ReferenceType == "Convenio"
                               && Math.Abs(Math.Abs(item.Days) - row.Dias) <= Tolerance
                               && (string.IsNullOrWhiteSpace(item.Period) || NormalizePeriod(item.Period) == period))
                .OrderBy(item => item.Id)
                .FirstOrDefault();

            if (convenio is not null)
            {
                coincides = $"Convenios_Acumulacion #{convenio.Id}";
                classification = convenio.DocumentoFirmado
                    ? ConciliacionHistoricaClasificacion.ConvenioAcreditado
                    : ConciliacionHistoricaClasificacion.AcumulacionHistoricaReconocida;
                action = convenio.DocumentoFirmado
                    ? ConciliacionHistoricaAccion.Ninguna
                    : convenio.EsHistorico
                        ? ConciliacionHistoricaAccion.AcreditarProteccion
                        : ConciliacionHistoricaAccion.VincularDocumento;
                motive = convenio.DocumentoFirmado
                    ? "El convenio ya está registrado y firmado; no crea derechos ni descuenta días."
                    : convenio.EsHistorico
                        ? "El registro histórico ya está incorporado sin documento; no otorga protección hasta acreditarlo."
                        : "El convenio existe pero no está firmado; no se declara protección acreditada.";
                pending = convenio.DocumentoFirmado ? null : "Documento firmado y subido a Buk.";
                confidence = convenio.DocumentoFirmado ? "Alta" : "Media";
            }
            else if (movement is not null)
            {
                movementId = movement.Id;
                coincides = $"Vacaciones_Movimientos #{movement.Id}";
                classification = ConciliacionHistoricaClasificacion.ConvenioAcreditado;
                action = ConciliacionHistoricaAccion.RegistrarConvenioSinImpacto;
                motive = "La protección AC-VN ya está reflejada en el Ledger; registrar el convenio no debe volver a mover días.";
                pending = "Documento del convenio para vincular al asiento existente.";
                confidence = "Alta";
            }
            else if (evidencia is not null
                     && (evidencia.DiasAcVn > 0
                         || evidencia.DiasAcumulacion + Tolerance >= row.Dias))
            {
                classification = ConciliacionHistoricaClasificacion.ProteccionPendienteAcreditar;
                action = ConciliacionHistoricaAccion.AcreditarProteccion;
                motive = "Existe evidencia complementaria (AC-VN o IND_PENDIENTES), pero no un convenio firmado; no se declara protegida.";
                pending = "Convenio firmado, documento y subida a Buk.";
                confidence = "Media";
            }
            else
            {
                classification = ConciliacionHistoricaClasificacion.AcumulacionHistoricaReconocida;
                action = ConciliacionHistoricaAccion.AcreditarProteccion;
                motive = "Es una acumulación histórica del archivo, sin documento que acredite protección formal.";
                pending = "Documento que acredite el convenio de acumulación.";
                confidence = "Baja";
            }
        }

        var saldoProjected = employeeId is { } projectionId
            ? saldoRunning.GetValueOrDefault(projectionId)
            : saldoActual;
        if (employeeId is { } updateId) saldoRunning[updateId] = saldoProjected ?? 0m;

        return new ConciliacionHistoricaRegistroDto(
            Id: $"Acumulacion:{row.Archivo}:{row.Hoja}:{row.Fila}",
            Tipo: ConciliacionHistoricaTipo.Acumulacion,
            EmployeeId: employeeId,
            Documento: row.Documento,
            Colaborador: employee?.NombreCompleto ?? row.Colaborador,
            EstadoLaboral: status,
            VinculoLaboralId: vinculo,
            Periodo: string.IsNullOrWhiteSpace(period) ? null : period,
            CategoriaOriginal: row.CategoriaOriginal,
            CategoriaNormalizada: "Acumulación/convenio",
            Dias: row.Dias,
            Archivo: row.Archivo,
            Hoja: row.Hoja,
            Fila: row.Fila,
            FechaInicio: row.FechaInicio,
            FechaFin: row.FechaFin,
            FechaDocumento: null,
            DocumentoLegal: null,
            MovimientoContableId: movementId,
            DiasReconocidosLedger: ledgerDays,
            EvidenciaBuk: evidencia is null ? null : "IND_PENDIENTES/AC-VN",
            NivelConfianza: confidence,
            Clasificacion: classification,
            TablaDestino: ConciliacionHistoricaDestino.ConveniosAcumulacion,
            AccionPropuesta: action,
            ImpactoContable: 0m,
            SaldoActual: saldoActual,
            SaldoProyectado: saldoProjected,
            Motivo: motive,
            EvidenciaPendiente: pending,
            CoincideCon: coincides,
            DuplicadoDe: null,
            SourceRecordKey: sourceRecordKey);
    }

    private static ConciliacionHistoricaResumenDto BuildSummary(
        HistoricalSourceData source,
        IReadOnlyList<ConciliacionHistoricaRegistroDto> records)
    {
        var purchases = records.Where(record => record.Tipo == ConciliacionHistoricaTipo.Compra).ToList();
        var accumulations = records.Where(record => record.Tipo == ConciliacionHistoricaTipo.Acumulacion).ToList();

        static IReadOnlyList<ConciliacionHistoricaFuenteResumenDto> BySource(
            IEnumerable<RegistroFuenteHistoricaDto> rows) =>
            rows.GroupBy(row => $"{row.Archivo} / {row.Hoja} / {row.CategoriaOriginal}")
                .Select(group => new ConciliacionHistoricaFuenteResumenDto(
                    group.Key, group.Count(), group.Sum(row => row.Dias)))
                .OrderBy(item => item.Fuente, StringComparer.Ordinal)
                .ToList();

        static bool IsAccounted(string classification) =>
            classification is ConciliacionHistoricaClasificacion.ContabilizadaIdentificada
                or ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento
                or ConciliacionHistoricaClasificacion.ConvenioAcreditado;

        var purchasesAccounted = purchases.Count(record => IsAccounted(record.Clasificacion));
        var accumulationsProtected = accumulations.Count(record =>
            record.Clasificacion is ConciliacionHistoricaClasificacion.ConvenioAcreditado
                or ConciliacionHistoricaClasificacion.AcumulacionHistoricaReconocida
                or ConciliacionHistoricaClasificacion.ProteccionPendienteAcreditar);

        return new ConciliacionHistoricaResumenDto(
            ComprasPorFuente: BySource(source.ComprasOriginales),
            AcumulacionesPorFuente: BySource(source.AcumulacionesOriginales),
            ComprasRegistrosOriginales: source.ComprasOriginales.Count,
            ComprasDiasOriginales: source.ComprasOriginales.Sum(row => row.Dias),
            ComprasCoincidentes: source.ComprasOriginales.Count - source.Compras.Count,
            ComprasUnicas: purchases.Count,
            ComprasYaContabilizadas: purchasesAccounted,
            ComprasIncorporablesSinImpacto: purchases.Count(record => IsAccounted(record.Clasificacion)),
            ComprasPendientesConciliacion: purchases.Count - purchasesAccounted,
            AcumulacionesRegistrosOriginales: source.AcumulacionesOriginales.Count,
            AcumulacionesDiasOriginales: source.AcumulacionesOriginales.Sum(row => row.Dias),
            AcumulacionesCoincidentes: source.AcumulacionesOriginales.Count - source.Acumulaciones.Count,
            ConveniosAcreditados: accumulations.Count(record =>
                record.Clasificacion == ConciliacionHistoricaClasificacion.ConvenioAcreditado),
            AcumulacionesSinDocumentacionSuficiente: accumulations.Count(record =>
                record.Clasificacion is ConciliacionHistoricaClasificacion.AcumulacionHistoricaReconocida
                    or ConciliacionHistoricaClasificacion.ProteccionPendienteAcreditar
                    or ConciliacionHistoricaClasificacion.EvidenciaInsuficiente
                    or ConciliacionHistoricaClasificacion.DiferenciaFuentes),
            AcumulacionesIncorporablesSinImpacto: accumulationsProtected,
            EvidenciaDiariaSheet2Registros: source.EvidenciaDiariaSheet2Registros,
            EvidenciaDiariaSheet2Dias: source.EvidenciaDiariaSheet2Dias);
    }

    private static (EmpleadoHistoricoDto? Employee, int? EmployeeId, string? Status, string? Vinculo) ResolveEmployee(
        RegistroFuenteHistoricaDto row,
        HistoricalReferenceData reference)
    {
        if (!reference.EmpleadosPorDocumento.TryGetValue(row.Documento, out var employee))
            return (null, null, null, null);

        return (employee, employee.EmployeeId, employee.EstadoLaboral, employee.VinculoLaboralId);
    }

    private static void ConsumeLedger(
        Dictionary<(int EmployeeId, string Period), decimal> remaining,
        (int EmployeeId, string Period) key,
        decimal days)
    {
        if (key.EmployeeId == 0) return;
        remaining[key] = Math.Max(0m, remaining.GetValueOrDefault(key) - days);
    }

    private static decimal FindLedgerCompensated(HistoricalReferenceData reference, int? employeeId, string period)
    {
        if (employeeId is not { } id) return 0m;
        return reference.Ledger
            .Where(row => row.EmployeeId == id && NormalizePeriod(row.Period) == period)
            .Sum(row => Math.Abs(row.CompensatedDays));
    }

    private static IReadOnlyDictionary<(int EmployeeId, string Period), EvidenciaHistoricaDto> BuildEvidence(
        IReadOnlyList<EvidenciaFuenteHistoricaDto> rows,
        IReadOnlyDictionary<string, EmpleadoHistoricoDto> employees)
    {
        var result = new Dictionary<(int, string), EvidenciaHistoricaDto>();
        foreach (var group in rows.GroupBy(row => row.Documento))
        {
            if (!employees.TryGetValue(group.Key, out var employee)) continue;
            foreach (var periodGroup in group.GroupBy(row => row.Periodo))
            {
                var acVn = periodGroup.Where(row => row.Tipo == "AC-VN").Sum(row => row.Dias);
                var acumulacion = periodGroup
                    .Where(row => row.Tipo == "IND-PENDIENTES:ACUMULACION")
                    .Sum(row => row.Dias);
                var venta = periodGroup
                    .Where(row => row.Tipo == "IND-PENDIENTES:VENTA")
                    .Sum(row => row.Dias);
                result[(employee.EmployeeId, periodGroup.Key)] = new EvidenciaHistoricaDto(
                    employee.EmployeeId, periodGroup.Key, acumulacion, venta, acVn);
            }
        }

        return result;
    }

    private static bool IsBukEvidence(string? sourceSystem, string? sourceRecordKey) =>
        string.Equals(sourceSystem, VacationMovementSource.Buk, StringComparison.OrdinalIgnoreCase)
        || (sourceRecordKey ?? string.Empty).StartsWith("C4Evidence:", StringComparison.OrdinalIgnoreCase)
        || (sourceRecordKey ?? string.Empty).Contains("Opening:", StringComparison.OrdinalIgnoreCase);

    private static string NormalizePeriod(string? period) =>
        (period ?? string.Empty).Replace('–', '-').Replace('—', '-').Replace(" ", string.Empty).Trim();
}




