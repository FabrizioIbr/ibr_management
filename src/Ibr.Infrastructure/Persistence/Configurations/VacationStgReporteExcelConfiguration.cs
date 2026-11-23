using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationStgReporteExcelConfiguration : IEntityTypeConfiguration<VacationStgReporteExcel>
{
    public void Configure(EntityTypeBuilder<VacationStgReporteExcel> builder)
    {
        builder.ToTable("Vacaciones_StgReporteExcel");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("StgID").ValueGeneratedOnAdd();

        builder.Property(e => e.LoteId).HasColumnName("LoteID");
        builder.Property(e => e.FilaExcel).HasColumnName("FilaExcel");

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.DocumentCanonical).HasColumnName("DniCanonica").HasMaxLength(40).IsUnicode(false);

        builder.Property(e => e.DocumentType).HasColumnName("TipoDocumento").HasMaxLength(40);
        builder.Property(e => e.DocumentNumber).HasColumnName("Documento").HasMaxLength(40);
        builder.Property(e => e.FichaCode).HasColumnName("CodigoFicha").HasMaxLength(40);
        builder.Property(e => e.State).HasColumnName("Estado").HasMaxLength(40);
        builder.Property(e => e.FullName).HasColumnName("Nombre").HasMaxLength(200);
        builder.Property(e => e.JobTitle).HasColumnName("Cargo").HasMaxLength(200);
        builder.Property(e => e.Area).HasColumnName("Area").HasMaxLength(300);
        builder.Property(e => e.CostCenter).HasColumnName("CentroCosto").HasMaxLength(500);
        builder.Property(e => e.HireDate).HasColumnName("FechaIngreso").HasColumnType("date");
        builder.Property(e => e.TerminationDate).HasColumnName("FechaTermino").HasColumnType("date");
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.PeriodStartDate).HasColumnName("InicioPeriodo").HasColumnType("date");
        builder.Property(e => e.PeriodEndDate).HasColumnName("FinPeriodo").HasColumnType("date");
        builder.Property(e => e.MaxUseDate).HasColumnName("MaximoGoce").HasColumnType("date");
        builder.Property(e => e.BagType).HasColumnName("Tipo").HasMaxLength(40);
        builder.Property(e => e.EarnedDays).HasColumnName("Ganadas").HasColumnType("decimal(10,2)");
        builder.Property(e => e.TakenDays).HasColumnName("Tomadas").HasColumnType("decimal(10,2)");
        builder.Property(e => e.CompensatedDays).HasColumnName("Compensadas").HasColumnType("decimal(10,2)");
        builder.Property(e => e.AdvancedDays).HasColumnName("Adelantadas").HasColumnType("decimal(10,2)");
        builder.Property(e => e.ExpiredDays).HasColumnName("Vencidas").HasColumnType("decimal(10,2)");
        builder.Property(e => e.TruncatedDays).HasColumnName("Truncas").HasColumnType("decimal(10,2)");
        builder.Property(e => e.PendingBalance).HasColumnName("SaldoPendiente").HasColumnType("decimal(10,2)");

        builder.Property(e => e.ValidationStatus).HasColumnName("EstadoValidacion").HasMaxLength(30).IsUnicode(false)
            .HasDefaultValue(VacationStgValidationStatus.Ok);
        builder.Property(e => e.ValidationDetail).HasColumnName("DetalleValidacion").HasMaxLength(1000);
        builder.Property(e => e.IsAccumulatedConverted).HasColumnName("ConvertidaAcumulada").HasDefaultValue(false);
        builder.Property(e => e.AccumulatedDays).HasColumnName("Acumuladas").HasColumnType("decimal(10,2)");

        builder.HasIndex(e => new { e.LoteId, e.DocumentCanonical, e.Period, e.BagType })
            .HasDatabaseName("IX_StgReporteExcel_Lote_Dni_Periodo_Tipo");
        builder.HasIndex(e => e.EmployeeId).HasDatabaseName("IX_StgReporteExcel_EmployeeID");

        builder.HasOne(e => e.Lote)
            .WithMany()
            .HasForeignKey(e => e.LoteId)
            .HasConstraintName("FK_StgReporteExcel_Lote")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_StgReporteExcel_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
