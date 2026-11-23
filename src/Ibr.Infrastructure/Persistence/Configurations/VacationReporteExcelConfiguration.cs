using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationReporteExcelConfiguration : IEntityTypeConfiguration<VacationReporteExcel>
{
    public void Configure(EntityTypeBuilder<VacationReporteExcel> builder)
    {
        builder.ToTable("Vacaciones_ReporteExcel");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("ReporteID").ValueGeneratedOnAdd();

        builder.Property(e => e.LoteId).HasColumnName("LoteID");
        builder.Property(e => e.CutoffDate).HasColumnName("FechaCorte").HasColumnType("date");
        builder.Property(e => e.FileName).HasColumnName("NombreArchivo").HasMaxLength(520);
        builder.Property(e => e.ImportedAt).HasColumnName("ImportadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(e => e.ExcelRow).HasColumnName("FilaExcel");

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

        // Índices de consulta. NO únicos: C1 es espejo crudo del Excel y debe aceptar
        // cualquier fila que el archivo traiga, incluidas repeticiones del mismo DNI×Periodo×Tipo.
        builder.HasIndex(e => new { e.LoteId, e.DocumentCanonical, e.Period, e.BagType })
            .HasDatabaseName("IX_ReporteExcel_Lote_Dni_Periodo_Tipo");
        builder.HasIndex(e => e.EmployeeId).HasDatabaseName("IX_ReporteExcel_EmployeeID");
        builder.HasIndex(e => new { e.DocumentCanonical, e.Period }).HasDatabaseName("IX_ReporteExcel_Dni");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_ReporteExcel_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
