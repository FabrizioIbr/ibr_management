using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;

namespace Ibr.Tests;

/// <summary>
/// Regla contable única de truncas: las dos representaciones legítimas (Type=Truncas y
/// Ajuste+Apertura+Opening:Truncas) deben reconocerse igual en todos los motores, neteando
/// reversos y excluyendo anulados.
/// </summary>
public sealed class VacationTruncasRecognitionTests
{
    private const int EmployeeId = 16902;
    private const string Vinculo = "BUK:16902:2025-09-01";
    private const string Period = "2026-2027";

    [Fact]
    public void Apertura_Ajuste_Opening_Truncas_es_reconocida()
    {
        var movement = OpeningAdjustment(7.25m);

        Assert.True(VacationTruncasRecognition.IsRecognizedTrunca(movement));
        Assert.Equal(7.25m, VacationTruncasRecognition.SumRecognized([movement]));
    }

    [Fact]
    public void Trunca_sincronizada_Type_Truncas_es_reconocida()
    {
        var movement = SyncedTrunca(7.25m);

        Assert.True(VacationTruncasRecognition.IsRecognizedTrunca(movement));
    }

    [Fact]
    public void Ajuste_fuera_de_apertura_no_es_trunca()
    {
        var movement = OpeningAdjustment(
            7.25m,
            referenceType: VacationMovementReference.Manual,
            sourceRecordKey: "Ajuste:Manual");

        Assert.False(VacationTruncasRecognition.IsRecognizedTrunca(movement));
    }

    [Fact]
    public void Reverso_netea_y_anulado_no_participa()
    {
        var original = OpeningAdjustment(7.25m);
        var reversal = OpeningAdjustment(-2.25m, reversalOfMovementId: 1);
        var annulled = SyncedTrunca(5m, state: VacationMovementState.Anulado);

        Assert.Equal(5.0m, VacationTruncasRecognition.SumRecognized([original, reversal, annulled]));
    }

    [Fact]
    public void Sync_Buk_y_proyector_oficial_concuerdan_con_la_regla_canonica()
    {
        var movements = new List<VacationMovement>
        {
            OpeningAdjustment(7.25m),
            SyncedTrunca(1.00m),
        };

        var canonical = VacationTruncasRecognition.SumRecognized(movements);
        var buk = VacationBukTruncasPosting.Compute(
            movements, Vinculo, Period, expected: 7.92m, includeNullVinculo: false);

        var projection = VacationLedgerProjector.Build(movements)
            .Single(row => row.Period == Period && row.BagType == VacationLedgerCategory.Legales);

        Assert.Equal(8.25m, canonical);
        Assert.Equal(8.25m, buk.Recognized);
        Assert.Equal(-0.33m, buk.Delta);
        Assert.Equal(8.25m, projection.Truncas);
    }

    [Fact]
    public void Buk_usa_la_diferencia_contra_lo_ya_reconocido()
    {
        var movements = new List<VacationMovement> { OpeningAdjustment(7.25m) };

        var result = VacationBukTruncasPosting.Compute(
            movements, Vinculo, Period, expected: 7.92m, includeNullVinculo: false);

        Assert.Equal(7.92m, result.Expected);
        Assert.Equal(7.25m, result.Recognized);
        Assert.Equal(0.67m, result.Delta);
    }

    [Fact]
    public void Identidad_de_vinculo_no_mezcla_derechos()
    {
        var movements = new List<VacationMovement>
        {
            OpeningAdjustment(7.25m),
            OpeningAdjustment(3.00m, vinculo: "BUK:16902:2019-01-01"),
        };

        var current = VacationBukTruncasPosting.Compute(
            movements, Vinculo, Period, expected: 7.92m, includeNullVinculo: false);

        Assert.Equal(7.25m, current.Recognized);
        Assert.Equal(0.67m, current.Delta);
    }

    private static VacationMovement OpeningAdjustment(
        decimal days,
        string? referenceType = null,
        string? sourceRecordKey = null,
        string? vinculo = null,
        int? reversalOfMovementId = null) => new()
    {
        EmployeeId = EmployeeId,
        Type = VacationMovementType.Ajuste,
        Bag = VacationMovementBag.Truncas,
        Period = Period,
        EarningPeriodId = Period,
        Date = new DateOnly(2026, 9, 1),
        Days = days,
        State = VacationMovementState.Vigente,
        ReferenceType = referenceType ?? VacationMovementReference.Apertura,
        SourceRecordKey = sourceRecordKey ?? VacationOpeningComponent.Truncas,
        ReversalOfMovementId = reversalOfMovementId,
        VinculoLaboralId = vinculo ?? Vinculo,
    };

    private static VacationMovement SyncedTrunca(decimal days, string? state = null) => new()
    {
        EmployeeId = EmployeeId,
        Type = VacationMovementType.Truncas,
        Bag = VacationMovementBag.Truncas,
        Period = Period,
        EarningPeriodId = Period,
        Date = new DateOnly(2026, 11, 30),
        Days = days,
        State = state ?? VacationMovementState.Vigente,
        ReferenceType = VacationMovementReference.Manual,
        SourceRecordKey = $"BukTruncas:{Period}:{days:0.####}",
        VinculoLaboralId = Vinculo,
    };
}
