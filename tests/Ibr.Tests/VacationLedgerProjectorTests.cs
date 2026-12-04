using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationLedgerProjectorTests
{
    [Fact]
    public void Proyecta_el_ejemplo_de_historico_sucio_a_movimientos_reales()
    {
        var movements = new[]
        {
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2024-2025", 30m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2024-2025", -10m),
            Movement(VacationMovementType.Vencimiento, VacationMovementBag.Legales, "2024-2025", -20m),
            Movement(VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2024-2025", 20m,
                esAcumulada: true),
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2025-2026", 30m),
            Movement(VacationMovementType.Compensacion, VacationMovementBag.Legales, "2025-2026", -15m),
        };

        var projection = VacationLedgerProjector.Build(movements);

        var legales2024 = Assert.Single(projection, row =>
            row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, legales2024.Ganadas);
        Assert.Equal(10m, legales2024.Tomadas);
        Assert.Equal(20m, legales2024.Vencidas);
        Assert.Equal(0m, legales2024.Saldo);

        var vencidas2024 = Assert.Single(projection, row =>
            row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(20m, vencidas2024.Acumuladas);
        Assert.Equal(20m, vencidas2024.Saldo);

        var legales2025 = Assert.Single(projection, row =>
            row.Period == "2025-2026" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, legales2025.Ganadas);
        Assert.Equal(15m, legales2025.Compensadas);
        Assert.Equal(15m, legales2025.Saldo);

        Assert.Equal(35m, VacationLedgerProjector.SumSaldo(projection));
    }

    [Fact]
    public void Una_fila_estructural_vacia_no_rompe_la_coincidencia()
    {
        var projection = VacationLedgerProjector.Build(
            [Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m)]);

        var ledger = new[]
        {
            new VacationLedgerFinal
            {
                Period = "2026-2027",
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 30m,
                PendingBalance = 30m,
                IsCurrent = true,
            },
            new VacationLedgerFinal
            {
                Period = "2027-2028",
                BagType = VacationLedgerCategory.Legales,
                IsCurrent = true,
            },
        };

        Assert.True(VacationLedgerProjector.Matches(projection, ledger));
    }

    [Fact]
    public void Reparte_un_goce_multibolsa_desde_sus_asignaciones()
    {
        var movement = Movement(VacationMovementType.Goce, bag: null, period: null, -9m);
        movement.Id = 100;

        var projections = VacationLedgerProjector.Build(
            [movement],
            [
                new VacationMovementAllocation(100, VacationMovementBag.LegalesVencidas, "2024-2025", 4m),
                new VacationMovementAllocation(100, VacationMovementBag.Legales, "2025-2026", 5m),
            ]);

        Assert.Equal(2, projections.Count);
        Assert.Equal(4m, projections.Single(row => row.BagType == VacationLedgerCategory.LegalesVencidas).Tomadas);
        Assert.Equal(5m, projections.Single(row => row.BagType == VacationLedgerCategory.Legales).Tomadas);
    }

    [Fact]
    public void Proyecta_las_truncas_como_derecho_del_periodo()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2026-2027", -10m),
            Movement(VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 5m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(VacationLedgerCategory.Legales, row.BagType);
        Assert.Equal(30m, row.Ganadas);
        Assert.Equal(5m, row.Truncas);
        Assert.Equal(10m, row.Tomadas);
        Assert.Equal(25m, row.Saldo);
    }

    [Fact]
    public void Un_ajuste_negativo_resta_saldo_y_no_suma()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m),
            Movement(VacationMovementType.Ajuste, VacationMovementBag.Legales, "2026-2027", -5m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(25m, row.Ganadas);
        Assert.Equal(25m, row.Saldo);
    }

    [Fact]
    public void Un_reverso_de_devengo_no_devuelve_dos_veces()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m),
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", -30m),
        ]);

        Assert.Empty(projection);
    }

    [Fact]
    public void Un_reverso_de_goce_no_devuelve_dos_veces()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2026-2027", -10m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2026-2027", 10m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(0m, row.Tomadas);
        Assert.Equal(30m, row.Saldo);
    }

    [Fact]
    public void Un_traspaso_mueve_saldo_sin_crear_derecho_y_deja_neto_cero()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m),
            Movement(VacationMovementType.Traspaso, VacationMovementBag.Legales, "2026-2027", -10m),
            Movement(VacationMovementType.Traspaso, VacationMovementBag.LegalesVencidas, "2026-2027", 10m),
        ]);

        var legales = Assert.Single(projection, row => row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(30m, legales.Ganadas);
        Assert.Equal(20m, legales.Saldo);

        var vencidas = Assert.Single(projection, row => row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(0m, vencidas.Ganadas);
        Assert.Equal(10m, vencidas.Saldo);

        Assert.Equal(30m, VacationLedgerProjector.SumSaldo(projection));
    }

    [Fact]
    public void Las_adelantadas_se_muestran_pero_no_se_restan_dos_veces()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 30m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Adelantadas, "2026-2027", -5m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(5m, row.Tomadas);
        Assert.Equal(5m, row.Adelantadas);
        Assert.Equal(25m, row.Saldo);
    }

    [Fact]
    public void Matches_no_duplica_truncas_cuando_el_libro_ya_las_proyecta()
    {
        var projection = VacationLedgerProjector.Build(
            [Movement(VacationMovementType.Truncas, VacationMovementBag.Truncas, "2026-2027", 26.5m)]);

        var ledger = new[]
        {
            new VacationLedgerFinal
            {
                Period = "2026-2027",
                BagType = VacationLedgerCategory.Legales,
                TruncatedDays = 26.5m,
                PendingBalance = 26.5m,
                IsCurrent = true,
            },
        };

        Assert.True(VacationLedgerProjector.Matches(projection, ledger));
    }

    [Fact]
    public void Reutiliza_el_fifo_de_bolsas_sobre_la_proyeccion()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Devengo, VacationMovementBag.Legales, "2026-2027", 20m),
            Movement(VacationMovementType.Vencimiento, VacationMovementBag.Legales, "2025-2026", -5m),
            Movement(VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2025-2026", 5m),
        ]);

        var bags = VacationBagFifo.FromProjection(projection);

        Assert.Equal(5m, bags.Vencida);
        Assert.Equal(0m, bags.Acumulada);
        Assert.Equal(20m, bags.Disponible);
        Assert.Equal(0m, bags.Adelantada);
    }

    [Fact]
    public void Normaliza_las_tomadas_historicas_positivas_como_consumo()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Ganadas, VacationMovementBag.Legales, "2024-2025", 30m),
            Movement(VacationMovementType.Tomadas, VacationMovementBag.Legales, "2024-2025", 10m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(30m, row.Ganadas);
        Assert.Equal(10m, row.Tomadas);
        Assert.Equal(20m, row.Saldo);
    }

    [Fact]
    public void Normaliza_las_compensadas_historicas_positivas_como_consumo()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Ganadas, VacationMovementBag.Legales, "2024-2025", 30m),
            Movement(VacationMovementType.Compensadas, VacationMovementBag.Legales, "2024-2025", 12m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(12m, row.Compensadas);
        Assert.Equal(18m, row.Saldo);
    }

    [Fact]
    public void Normaliza_las_vencidas_historicas_de_legales_sin_invertir_las_recibidas()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Ganadas, VacationMovementBag.Legales, "2024-2025", 30m),
            Movement(VacationMovementType.Vencidas, VacationMovementBag.Legales, "2024-2025", 10m),
            Movement(VacationMovementType.Vencimiento, VacationMovementBag.LegalesVencidas, "2024-2025", 10m,
                esAcumulada: true),
        ]);

        var legales = Assert.Single(projection, row => row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(10m, legales.Vencidas);
        Assert.Equal(20m, legales.Saldo);

        var vencidas = Assert.Single(projection, row => row.BagType == VacationLedgerCategory.LegalesVencidas);
        Assert.Equal(10m, vencidas.Acumuladas);
        Assert.Equal(10m, vencidas.Saldo);
    }

    [Fact]
    public void El_goce_moderno_conserva_su_signo_y_su_reverso()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Movement(VacationMovementType.Ganadas, VacationMovementBag.Legales, "2024-2025", 30m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2024-2025", -10m),
            Movement(VacationMovementType.Goce, VacationMovementBag.Legales, "2024-2025", 4m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(6m, row.Tomadas);
        Assert.Equal(24m, row.Saldo);
    }

    [Theory]
    [InlineData(VacationMovementType.Ganadas, 30, -30)]
    [InlineData(VacationMovementType.Tomadas, 10, -10)]
    [InlineData(VacationMovementType.Compensadas, 12, -12)]
    [InlineData(VacationMovementType.Vencidas, 10, -10)]
    public void Un_reverso_historico_es_el_inverso_del_original_normalizado(
        string type,
        decimal originalDays,
        decimal reversalDays)
    {
        var projection = VacationLedgerProjector.Build(
        [
            Entry(100, VacationMovementType.Ganadas, VacationMovementBag.Legales, 30m),
            Entry(1, type, VacationMovementBag.Legales, originalDays),
            Entry(2, type, VacationMovementBag.Legales, reversalDays, reversalOf: 1),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(30m, row.Ganadas);
        Assert.Equal(0m, row.Tomadas);
        Assert.Equal(0m, row.Compensadas);
        Assert.Equal(0m, row.Vencidas);
        Assert.Equal(30m, row.Saldo);
    }

    [Fact]
    public void Un_negativo_historico_sin_enlace_no_cancela_el_original_y_queda_en_revision()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Entry(100, VacationMovementType.Ganadas, VacationMovementBag.Legales, 30m),
            Entry(1, VacationMovementType.Tomadas, VacationMovementBag.Legales, 10m),
            Entry(2, VacationMovementType.Tomadas, VacationMovementBag.Legales, -10m),
        ]);

        var row = Assert.Single(projection);
        Assert.Equal(10m, row.Tomadas);
        Assert.Equal(20m, row.Saldo);
    }

    [Fact]
    public void Un_reverso_moderno_deriva_el_inverso_exacto_sin_normalizacion_doble()
    {
        var projection = VacationLedgerProjector.Build(
        [
            Entry(1, VacationMovementType.Goce, VacationMovementBag.Legales, -10m),
            Entry(2, VacationMovementType.Goce, VacationMovementBag.Legales, 10m, reversalOf: 1),
        ]);

        Assert.Empty(projection);
    }

    [Fact]
    public void La_evidencia_de_apertura_clasifica_ac_vn_sin_cambiar_el_saldo()
    {
        var entries = new[]
        {
            new VacationLedgerEntry(1, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", new DateOnly(2026, 11, 30), 4m,
                SourceRecordKey: VacationOpeningComponent.Derechos,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas,
                AccumulatedEvidence: 1m),
            new VacationLedgerEntry(2, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", new DateOnly(2026, 11, 30), -3m,
                SourceRecordKey: VacationOpeningComponent.Goce,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas),
        };

        var row = Assert.Single(VacationLedgerProjector.Build(entries));

        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(4m, row.Ganadas);
        Assert.Equal(3m, row.Tomadas);
        Assert.Equal(1m, row.Acumuladas);
        Assert.Equal(1m, row.Saldo);
    }

    [Fact]
    public void Los_consumos_macro_y_de_solicitud_de_apertura_quedan_en_la_misma_bolsa()
    {
        var entries = new[]
        {
            new VacationLedgerEntry(1, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", new DateOnly(2026, 11, 30), 30m,
                SourceRecordKey: VacationOpeningComponent.Derechos,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas),
            new VacationLedgerEntry(2, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", new DateOnly(2026, 11, 30), -26m,
                SourceRecordKey: VacationOpeningComponent.GoceMacro,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas),
            new VacationLedgerEntry(3, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2024-2025", new DateOnly(2026, 11, 30), -3m,
                SourceRecordKey: VacationOpeningComponent.GoceSolicitud,
                ReferenceType: VacationMovementReference.Apertura,
                ClassificationBag: VacationLedgerCategory.LegalesVencidas),
        };

        var row = Assert.Single(VacationLedgerProjector.Build(entries));

        Assert.Equal(VacationLedgerCategory.LegalesVencidas, row.BagType);
        Assert.Equal(30m, row.Ganadas);
        Assert.Equal(29m, row.Tomadas);
        Assert.Equal(1m, row.Saldo);
    }

    private static VacationLedgerEntry Entry(
        int id,
        string type,
        string? bag,
        decimal days,
        int? reversalOf = null,
        string period = "2024-2025") =>
        new(
            id,
            1,
            type,
            bag,
            period,
            new DateOnly(2024, 1, 1),
            days,
            VacationMovementState.Vigente,
            ReversalOfMovementId: reversalOf);

    [Fact]
    public void Proyecta_los_componentes_de_apertura_por_categoria_y_su_reverso()
    {
        var entries = new[]
        {
            new VacationLedgerEntry(1, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2026-2027", new DateOnly(2026, 1, 1), 20m,
                SourceRecordKey: VacationOpeningComponent.Derechos,
                ReferenceType: VacationMovementReference.Apertura),
            new VacationLedgerEntry(2, 1, VacationMovementType.Ajuste, VacationMovementBag.Truncas,
                "2026-2027", new DateOnly(2026, 1, 1), 10m,
                SourceRecordKey: VacationOpeningComponent.Truncas,
                ReferenceType: VacationMovementReference.Apertura),
            new VacationLedgerEntry(3, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2026-2027", new DateOnly(2026, 1, 1), -4m,
                SourceRecordKey: VacationOpeningComponent.Goce,
                ReferenceType: VacationMovementReference.Apertura),
            new VacationLedgerEntry(4, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2026-2027", new DateOnly(2026, 1, 1), -2m,
                SourceRecordKey: VacationOpeningComponent.Compensaciones,
                ReferenceType: VacationMovementReference.Apertura),
        };

        var row = Assert.Single(VacationLedgerProjector.Build(entries));

        Assert.Equal(20m, row.Ganadas);
        Assert.Equal(10m, row.Truncas);
        Assert.Equal(4m, row.Tomadas);
        Assert.Equal(2m, row.Compensadas);
        Assert.Equal(24m, row.Saldo);
    }

    [Fact]
    public void El_reverso_de_un_componente_de_apertura_no_duplica_la_categoria()
    {
        var entries = new[]
        {
            new VacationLedgerEntry(1, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2026-2027", new DateOnly(2026, 1, 1), 20m,
                SourceRecordKey: VacationOpeningComponent.Derechos,
                ReferenceType: VacationMovementReference.Apertura),
            new VacationLedgerEntry(2, 1, VacationMovementType.Ajuste, VacationMovementBag.Legales,
                "2026-2027", new DateOnly(2026, 1, 2), -20m,
                SourceRecordKey: VacationOpeningComponent.Derechos,
                ReferenceType: VacationMovementReference.Apertura,
                ReversalOfMovementId: 1),
        };

        Assert.Empty(VacationLedgerProjector.Build(entries));
    }

    private static VacationMovement Movement(
        string type,
        string? bag,
        string? period,
        decimal days,
        bool esAcumulada = false) =>
        new()
        {
            Type = type,
            Bag = bag,
            Period = period,
            Days = days,
            Date = new DateOnly(2026, 1, 1),
            State = VacationMovementState.Vigente,
            EsAcumulada = esAcumulada,
        };
}
