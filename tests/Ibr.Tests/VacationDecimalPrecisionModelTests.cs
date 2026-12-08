using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationDecimalPrecisionModelTests
{
    [Fact]
    public void El_modelo_ef_usa_cuatro_decimales_en_las_columnas_vacacionales_autorizadas()
    {
        var options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlServer("Server=localhost;Database=IbrModelOnly;User Id=unused;Password=unused;TrustServerCertificate=True")
            .Options;
        using var db = new IbrDbContext(options);

        AssertColumn<VacationApiBuk>(nameof(VacationApiBuk.EarnedDays), "decimal(12,4)");
        AssertColumn<VacationMovement>(nameof(VacationMovement.Days), "decimal(12,4)");
        AssertColumn<VacationLedgerFinal>(nameof(VacationLedgerFinal.EarnedDays), "decimal(12,4)");
        AssertColumn<VacationLedgerFinal>(nameof(VacationLedgerFinal.PendingBalance), "decimal(12,4)");
        AssertColumn<VacationClosure>(nameof(VacationClosure.ClosingBalance), "decimal(12,4)");
        AssertColumn<VacationRequestAssignment>(nameof(VacationRequestAssignment.Days), "decimal(12,4)");
        AssertColumn<VacationPlan>(nameof(VacationPlan.DiasPropuestos), "decimal(12,4)");
        AssertColumn<PlanificacionEnvioDetalle>(nameof(PlanificacionEnvioDetalle.Dias), "decimal(12,4)");
        AssertColumn<AcuerdoCompra>(nameof(AcuerdoCompra.DiasComprados), "decimal(12,4)");
        AssertColumn<ConvenioAcumulacion>(nameof(ConvenioAcumulacion.DiasAcumulados), "decimal(12,4)");
        AssertColumn<Employee>(nameof(Employee.DiasVacacionesAnuales), "decimal(12,4)");
        AssertColumn<VacationAlert>(nameof(VacationAlert.DiasRiesgoTotal), "decimal(12,4)");
        AssertColumn<VacationAlertDetail>(nameof(VacationAlertDetail.DiasDevengo), "decimal(12,4)");

        // Las exclusiones conservan su precisión/unidades existentes.
        AssertColumn<AcuerdoCompra>(nameof(AcuerdoCompra.MontoPagado), "decimal(10,2)");
        AssertColumn<VacationRequest>(nameof(VacationRequest.CalendarDays), "decimal(10,2)");
        AssertColumn<VacationFractionationAttributionRecord>(nameof(VacationFractionationAttributionRecord.Days), "decimal(10,4)");

        void AssertColumn<TEntity>(string property, string expected) where TEntity : class
        {
            var entity = Assert.IsAssignableFrom<Microsoft.EntityFrameworkCore.Metadata.IEntityType>(
                db.Model.FindEntityType(typeof(TEntity)));
            Assert.Equal(expected, entity.FindProperty(property)!.GetColumnType());
        }
    }
}
