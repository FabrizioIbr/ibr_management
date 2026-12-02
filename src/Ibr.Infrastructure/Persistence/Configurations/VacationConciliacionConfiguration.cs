using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationConciliacionConfiguration : IEntityTypeConfiguration<VacationConciliacion>
{
    public void Configure(EntityTypeBuilder<VacationConciliacion> builder)
    {
        builder.ToTable("Vacaciones_Conciliacion");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("ConciliacionID").ValueGeneratedOnAdd();

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.LoteId).HasColumnName("LoteID");
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.BagType).HasColumnName("TipoBolsa").HasMaxLength(40);
        builder.Property(e => e.Concept).HasColumnName("Concepto").HasMaxLength(40).IsUnicode(false);
        builder.Property(e => e.DaysC1).HasColumnName("DiasC1").HasColumnType("decimal(10,2)");
        builder.Property(e => e.DaysC3).HasColumnName("DiasC3").HasColumnType("decimal(10,2)");
        builder.Property(e => e.DaysC2).HasColumnName("DiasC2").HasColumnType("decimal(10,2)");
        builder.Property(e => e.Delta).HasColumnName("Delta").HasColumnType("decimal(10,2)");
        builder.Property(e => e.Status).HasColumnName("Estado").HasMaxLength(20).IsUnicode(false)
            .HasDefaultValueSql("('pendiente')");
        builder.Property(e => e.Detail).HasColumnName("Detalle").HasMaxLength(1000);
        builder.Property(e => e.Date).HasColumnName("Fecha").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(e => e.EvidenceJson).HasColumnName("EvidenciaJSON");

        builder.HasIndex(e => new { e.EmployeeId, e.Period }).HasDatabaseName("IX_Conciliacion_Empleado");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_Conciliacion_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
