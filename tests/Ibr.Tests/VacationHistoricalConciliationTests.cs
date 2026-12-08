using Ibr.Application.Remuneraciones;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Remuneraciones;

namespace Ibr.Tests;

/// <summary>
/// Conciliación histórica de compras y acumulaciones: deduplicación entre fuentes, clasificación,
/// impacto cero para lo ya contabilizado y simulación determinista sin escritura.
/// </summary>
public sealed class VacationHistoricalConciliationTests
{
    private const string Macro = VacationHistoricalSourceReader.MacroFile;
    private const string Acumuladas = VacationHistoricalSourceReader.AcumuladasFile;

    [Fact]
    public void Compra_contabilizada_no_genera_impacto_ni_segundo_descuento()
    {
        var source = Source([Row(Macro, "Sheet1", 10, "Compra", "12345678", "2025-2026", 15m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            movements: [Movement(100, 11, VacationMovementType.Compensacion, "2025-2026", -15m, "Compra", 7)],
            ledger: [Ledger(11, "2025-2026", compensated: 15m, pending: 30m)]);

        var inventory = VacationHistoricalReconciler.Build(source, reference, simulation: true);

        var record = Assert.Single(inventory.Registros);
        Assert.Equal(ConciliacionHistoricaClasificacion.ContabilizadaIdentificada, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.Equal(30m, record.SaldoActual);
        Assert.Equal(30m, record.SaldoProyectado);
        Assert.Equal(100, record.MovimientoContableId);
        Assert.Equal(1, inventory.Resumen.ComprasYaContabilizadas);
    }

    [Fact]
    public void Compra_presente_en_dos_archivos_no_se_incorpora_dos_veces()
    {
        var sheet1 = Row(Macro, "Sheet1", 20, "Compra", "12345678", "2024-2025", 15m);
        var duplicate = Row(Acumuladas, "ACUMULADAS - COMPRAS", 30, "Compra", "12345678", "2024-2025", 15m,
            categoria: "COMPENSADA");
        var source = Source([sheet1, duplicate], canonicalCompras: [sheet1]);

        var inventory = VacationHistoricalReconciler.Build(source, Reference(), simulation: true);

        Assert.Single(inventory.Registros);
        Assert.Equal(2, inventory.Resumen.ComprasRegistrosOriginales);
        Assert.Equal(1, inventory.Resumen.ComprasCoincidentes);
        Assert.Equal(1, inventory.Resumen.ComprasUnicas);
    }

    [Fact]
    public void Compra_reconocida_solo_en_el_ledger_no_genera_impacto()
    {
        var source = Source([Row(Macro, "Sheet1", 35, "Compra", "12345678", "2025-2026", 15m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            ledger: [Ledger(11, "2025-2026", compensated: 15m, pending: 18m)]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.Equal(18m, record.SaldoProyectado);
        Assert.Contains("Ledger", record.CoincideCon);
    }

    [Fact]
    public void Compra_parcialmente_reconocida_en_el_ledger_no_se_descuenta()
    {
        var source = Source([Row(Macro, "Sheet1", 36, "Compra", "12345678", "2025-2026", 15m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            ledger: [Ledger(11, "2025-2026", compensated: 5m, pending: 18m)]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(ConciliacionHistoricaClasificacion.DiferenciaFuentes, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.Equal(18m, record.SaldoProyectado);
    }

    [Fact]
    public void Compensacion_suspense_sin_periodo_se_reporta_sin_imputar()
    {
        var source = Source([]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            movements:
            [
                Movement(500, 11, VacationMovementType.Compensacion, null, -15m, "Apertura", null,
                    sourceSystem: VacationMovementSource.Opening)
            ]);

        var movement = reference.Movimientos[0] with { SourceRecordKey = VacationOpeningComponent.Suspense };
        var inventory = VacationHistoricalReconciler.Build(
            source,
            reference with { Movimientos = [movement] },
            simulation: true);

        Assert.Empty(inventory.Registros);
        Assert.Contains(inventory.Advertencias, warning => warning.Contains("Opening:Suspense"));
        Assert.Contains(inventory.Advertencias, warning => warning.Contains("11"));
    }

    [Fact]
    public void Compra_sin_periodo_no_se_imputa_automaticamente()
    {
        var source = Source([Row(Macro, "Sheet1", 40, "Compra", "12345678", "", 15m)]);
        var reference = Reference(employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(ConciliacionHistoricaClasificacion.EvidenciaInsuficiente, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.Null(record.Periodo);
    }

    [Fact]
    public void Convenio_historico_acreditado_no_modifica_el_saldo()
    {
        var source = Source([], [Accumulation(Macro, "Sheet1", 50, "12345678", "2024-2025", 10m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            ledger: [Ledger(11, "2024-2025", accumulated: 10m, pending: 20m)],
            convenios: [Agreement(5, "Convenio", 11, "2024-2025", 10m, signed: true)]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(ConciliacionHistoricaClasificacion.ConvenioAcreditado, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.Equal(20m, record.SaldoProyectado);
    }

    [Fact]
    public void Acumulacion_sin_documento_no_se_declara_protegida()
    {
        var source = Source([], [Accumulation(Macro, "Sheet1", 60, "12345678", "2024-2025", 10m)]);
        var reference = Reference(employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.NotEqual(ConciliacionHistoricaClasificacion.ConvenioAcreditado, record.Clasificacion);
        Assert.Equal(ConciliacionHistoricaClasificacion.AcumulacionHistoricaReconocida, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.NotNull(record.EvidenciaPendiente);
    }

    [Fact]
    public void Completar_documentacion_de_compra_contabilizada_no_genera_otro_descuento()
    {
        var source = Source([Row(Macro, "Sheet1", 70, "Compra", "12345678", "2023-2024", 15m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            ledger: [Ledger(11, "2023-2024", compensated: 15m, pending: 12m)],
            acuerdos: [Agreement(9, "Compra", 11, "2023-2024", 15m, signed: false)]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento, record.Clasificacion);
        Assert.Equal(0m, record.ImpactoContable);
        Assert.Equal(12m, record.SaldoProyectado);
        Assert.Equal(ConciliacionHistoricaAccion.VincularDocumento, record.AccionPropuesta);
    }

    [Fact]
    public void Simulacion_repetida_produce_los_mismos_resultados()
    {
        var source = Source(
            [Row(Macro, "Sheet1", 80, "Compra", "12345678", "2025-2026", 15m)],
            [Accumulation(Macro, "Sheet1", 81, "12345678", "2024-2025", 4m)]);
        var reference = Reference(employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")]);

        var first = VacationHistoricalReconciler.Build(source, reference, true);
        var second = VacationHistoricalReconciler.Build(source, reference, true);

        Assert.Equal(first.Registros, second.Registros);
        Assert.Equal(first.Resumen.ComprasUnicas, second.Resumen.ComprasUnicas);
        Assert.Equal(first.Resumen.ComprasDiasOriginales, second.Resumen.ComprasDiasOriginales);
        Assert.Equal(first.Resumen.AcumulacionesRegistrosOriginales, second.Resumen.AcumulacionesRegistrosOriginales);
        Assert.Equal(first.Resumen.AcumulacionesDiasOriginales, second.Resumen.AcumulacionesDiasOriginales);
    }

    [Fact]
    public void Vinculos_distintos_no_mezclan_acuerdos_ni_movimientos()
    {
        var source = Source(
            [Row(Macro, "Sheet1", 90, "Compra", "11111111", "2025-2026", 15m),
             Row(Macro, "Sheet1", 91, "Compra", "22222222", "2025-2026", 15m)]);
        var reference = Reference(
            employees:
            [
                Employee(11, "11111111", "Ana", "BUK:11:2020-01-01"),
                Employee(12, "22222222", "Luis", "BUK:12:2022-06-01")
            ],
            movements:
            [
                Movement(100, 11, VacationMovementType.Compensacion, "2025-2026", -15m, "Compra", 7),
                Movement(200, 12, VacationMovementType.Compensacion, "2025-2026", -15m, "Compra", 8)
            ]);

        var records = VacationHistoricalReconciler.Build(source, reference, true).Registros
            .OrderBy(record => record.EmployeeId)
            .ToList();

        Assert.Equal(2, records.Count);
        Assert.Equal(11, records[0].EmployeeId);
        Assert.Equal(100, records[0].MovimientoContableId);
        Assert.Equal("BUK:11:2020-01-01", records[0].VinculoLaboralId);
        Assert.Equal(12, records[1].EmployeeId);
        Assert.Equal(200, records[1].MovimientoContableId);
        Assert.Equal("BUK:12:2022-06-01", records[1].VinculoLaboralId);
    }

    [Fact]
    public void Compensaciones_y_convenios_historicos_no_duplican_el_consumo()
    {
        var source = Source(
            [Row(Macro, "Sheet1", 100, "Compra", "12345678", "2025-2026", 15m)],
            [Accumulation(Macro, "Sheet1", 101, "12345678", "2025-2026", 4m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            movements: [Movement(100, 11, VacationMovementType.Compensacion, "2025-2026", -15m, "Compra", 7)],
            ledger: [Ledger(11, "2025-2026", compensated: 15m, accumulated: 4m, pending: 20m)],
            convenios: [Agreement(4, "Convenio", 11, "2025-2026", 4m, signed: true)]);

        var inventory = VacationHistoricalReconciler.Build(source, reference, true);

        Assert.All(inventory.Registros, record => Assert.Equal(0m, record.ImpactoContable));
        Assert.Equal(2, inventory.Resumen.ComprasYaContabilizadas + inventory.Resumen.ConveniosAcreditados);
    }

    [Fact]
    public void Simulacion_no_modifica_la_evidencia_de_entrada()
    {
        var compras = new List<RegistroFuenteHistoricaDto>
        {
            Row(Macro, "Sheet1", 110, "Compra", "12345678", "2025-2026", 15m)
        };
        var source = Source(compras);
        var reference = Reference(employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")]);
        var snapshot = compras.Select(row => row with { }).ToList();

        _ = VacationHistoricalReconciler.Build(source, reference, true);

        Assert.Equal(snapshot, compras);
        Assert.Single(reference.EmpleadosPorDocumento);
        Assert.Empty(reference.Movimientos);
    }

    [Fact]
    public void Los_derechos_historicos_existentes_se_conservan()
    {
        var source = Source([Row(Macro, "Sheet1", 120, "Compra", "12345678", "2025-2026", 15m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            movements: [Movement(100, 11, VacationMovementType.Compensacion, "2025-2026", -15m, "Compra", 7)],
            ledger:
            [
                Ledger(11, "2024-2025", pending: 30m),
                Ledger(11, "2025-2026", compensated: 15m, pending: 45m)
            ]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(75m, record.SaldoActual);
        Assert.Equal(75m, record.SaldoProyectado);
        Assert.Equal(0m, record.ImpactoContable);
    }

    [Fact]
    public void Movimiento_revertido_no_se_considera_compensacion_efectiva()
    {
        var source = Source([Row(Macro, "Sheet1", 130, "Compra", "12345678", "2025-2026", 15m)]);
        var reference = Reference(
            employees: [Employee(11, "12345678", "Ana", "BUK:11:2020-01-01")],
            movements:
            [
                Movement(100, 11, VacationMovementType.Compensacion, "2025-2026", -15m, "Compra", 7),
                Movement(101, 11, VacationMovementType.Compensacion, "2025-2026", 15m, null, null,
                    reversalOf: 100)
            ],
            ledger: [Ledger(11, "2025-2026", pending: 20m)]);

        var record = Assert.Single(VacationHistoricalReconciler.Build(source, reference, true).Registros);

        Assert.Equal(ConciliacionHistoricaClasificacion.PendienteImputacion, record.Clasificacion);
        Assert.Equal(-15m, record.ImpactoContable);
        Assert.Null(record.MovimientoContableId);
    }

    private static HistoricalSourceData Source(
        IReadOnlyList<RegistroFuenteHistoricaDto> compras,
        IReadOnlyList<RegistroFuenteHistoricaDto>? acumulaciones = null,
        IReadOnlyList<RegistroFuenteHistoricaDto>? canonicalCompras = null,
        IReadOnlyList<RegistroFuenteHistoricaDto>? canonicalAcumulaciones = null) =>
        new(
            canonicalCompras ?? Distinct(compras),
            compras,
            canonicalAcumulaciones ?? Distinct(acumulaciones ?? []),
            acumulaciones ?? [],
            [],
            [],
            0,
            0m,
            []);

    private static List<RegistroFuenteHistoricaDto> Distinct(IEnumerable<RegistroFuenteHistoricaDto> rows) =>
        rows.GroupBy(row => row.Clave, StringComparer.Ordinal).Select(group => group.First()).ToList();

    private static HistoricalReferenceData Reference(
        IReadOnlyList<EmpleadoHistoricoDto>? employees = null,
        IReadOnlyList<MovimientoHistoricoDto>? movements = null,
        IReadOnlyList<LedgerHistoricoDto>? ledger = null,
        IReadOnlyList<AcuerdoHistoricoDto>? acuerdos = null,
        IReadOnlyList<AcuerdoHistoricoDto>? convenios = null) =>
        new(
            (employees ?? []).ToDictionary(employee => employee.Documento, StringComparer.Ordinal),
            movements ?? [],
            ledger ?? [],
            acuerdos ?? [],
            convenios ?? []);

    private static EmpleadoHistoricoDto Employee(int id, string document, string name, string vinculo) =>
        new(id, document, name, "activo", vinculo);

    private static MovimientoHistoricoDto Movement(
        int id,
        int employeeId,
        string type,
        string? period,
        decimal days,
        string? referenceType,
        int? referenceId,
        int? reversalOf = null,
        string? sourceSystem = "IBR") =>
        new(id, employeeId, type, VacationMovementBag.Legales, period, period, days,
            VacationMovementState.Vigente, referenceType, referenceId, reversalOf, null, sourceSystem);

    private static LedgerHistoricoDto Ledger(
        int employeeId,
        string period,
        decimal compensated = 0m,
        decimal accumulated = 0m,
        decimal pending = 0m) =>
        new(employeeId, period, period, "BUK:11:2020-01-01", VacationLedgerCategory.Legales,
            compensated, accumulated, pending);

    private static AcuerdoHistoricoDto Agreement(
        int id, string tipo, int employeeId, string period, decimal days, bool signed) =>
        new(id, tipo, employeeId, period, days, signed, DocumentoSubidoBuk: signed, "Activo",
            false, null, null, null);

    private static RegistroFuenteHistoricaDto Row(
        string file,
        string sheet,
        int row,
        string tipo,
        string document,
        string period,
        decimal days,
        string categoria = "COMPRA")
    {
        var start = new DateOnly(2026, 1, 5);
        var end = start.AddDays((int)days - 1);
        return new RegistroFuenteHistoricaDto(
            file, sheet, row, tipo, document, "Colaborador", period, categoria, days, start, end,
            $"{document}|{period}|{start:yyyy-MM-dd}|{end:yyyy-MM-dd}|{days:0.##}");
    }

    private static RegistroFuenteHistoricaDto Accumulation(
        string file, string sheet, int row, string document, string period, decimal days) =>
        Row(file, sheet, row, "Acumulacion", document, period, days, "ACUMULACIÓN");
}
