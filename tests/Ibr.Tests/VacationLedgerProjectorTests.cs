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
