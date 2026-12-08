using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationConsolidationLifecycleTests
{
    [Theory]
    [InlineData("2026-12-07", "2026-12-07", "2026-12-09")]
    [InlineData("2026-12-07", "2026-12-08", "2026-12-09")]
    [InlineData("2026-12-07", "2026-12-09", "2026-12-10")]
    [InlineData("2026-12-07", "2026-12-12", "2026-12-13")]
    public void Fecha_objetivo_es_el_mayor_entre_aniversario_mas_dos_y_cierre_mas_un_dia(
        string anniversary, string consolidated, string expected)
    {
        var actual = VacationConsolidationLifecycle.ConvalidationDueDate(
            DateOnly.Parse(anniversary), DateOnly.Parse(consolidated));
        Assert.Equal(DateOnly.Parse(expected), actual);
    }

    [Fact]
    public void La_maquina_de_estados_rechaza_saltar_a_convalidado_sin_cierre()
    {
        var row = new VacationConsolidationTracking
        {
            EmployeeId = 17245,
            VinculoLaboralId = "L-1",
            EarningPeriodId = "2026-2027",
            AnniversaryDate = new DateOnly(2026, 12, 7),
            Status = VacationConsolidationTrackingStatus.PendingEvidence,
        };

        Assert.False(VacationConsolidationLifecycle.CanTransition(
            row.Status, VacationConsolidationTrackingStatus.Validated));
        Assert.Throws<InvalidOperationException>(() => VacationConsolidationLifecycle.Transition(
            row, VacationConsolidationTrackingStatus.Validated));
        VacationConsolidationLifecycle.Transition(row, VacationConsolidationTrackingStatus.PendingConvalidation);
        VacationConsolidationLifecycle.Transition(row, VacationConsolidationTrackingStatus.Validated);
        Assert.Equal(VacationConsolidationTrackingStatus.Validated, row.Status);
    }

    [Fact]
    public void Modelo_usa_identidad_unica_y_precision_de_cuatro_decimales()
    {
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer("Server=localhost;Database=IbrModelOnly;User Id=unused;Password=unused;TrustServerCertificate=True")
            .Options;
        using var db = new IbrDbContext(options);
        var tracking = db.Model.FindEntityType(typeof(VacationConsolidationTracking))!;
        var evidence = db.Model.FindEntityType(typeof(VacationConsolidationEvidence))!;

        Assert.Equal("decimal(12,4)", evidence.FindProperty(nameof(VacationConsolidationEvidence.EffectiveDaysObserved))!.GetColumnType());
        Assert.Contains(tracking.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(VacationConsolidationTracking.EmployeeId), nameof(VacationConsolidationTracking.VinculoLaboralId), nameof(VacationConsolidationTracking.EarningPeriodId)]));
        Assert.Equal("rowversion", evidence.Model.FindEntityType(typeof(VacationConsolidationTracking))!
            .FindProperty(nameof(VacationConsolidationTracking.RowVersion))!.GetColumnType());
    }
}
