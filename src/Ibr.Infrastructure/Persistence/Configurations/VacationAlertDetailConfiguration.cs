using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationAlertDetailConfiguration : IEntityTypeConfiguration<VacationAlertDetail>
{
    public void Configure(EntityTypeBuilder<VacationAlertDetail> builder)
    {
        builder.ToTable("Vacaciones_Alertas_Detalle");
        builder.HasKey(detail => detail.DetalleId).HasName("PK_Vacaciones_Alertas_Detalle");
        builder.Property(detail => detail.DetalleId).HasColumnName("DetalleID").ValueGeneratedOnAdd();
        builder.Property(detail => detail.AlertId).HasColumnName("AlertID");
        builder.Property(detail => detail.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(detail => detail.BossEmployeeIdActual).HasColumnName("BossEmployeeIDActual");
        builder.Property(detail => detail.Clasificacion).HasColumnName("Clasificacion").HasMaxLength(20).IsUnicode(false);
        builder.Property(detail => detail.DiasRiesgo).HasColumnName("DiasRiesgo").HasColumnType("decimal(10,2)");
        builder.Property(detail => detail.DiasDevengo).HasColumnName("DiasDevengo").HasColumnType("decimal(10,2)");
        builder.Property(detail => detail.DiasPlanificados).HasColumnName("DiasPlanificados").HasColumnType("decimal(10,2)");
        builder.Property(detail => detail.DiasEjecutados).HasColumnName("DiasEjecutados").HasColumnType("decimal(10,2)");
        builder.Property(detail => detail.Estado).HasColumnName("Estado").HasMaxLength(20).IsUnicode(false);
        builder.Property(detail => detail.CreatedAt).HasColumnName("CreatedAt");
        builder.Property(detail => detail.UpdatedAt).HasColumnName("UpdatedAt");

        builder.HasIndex(detail => new { detail.AlertId, detail.EmployeeId })
            .IsUnique()
            .HasDatabaseName("UX_Vacaciones_Alertas_Detalle_Alerta_Empleado");
        builder.HasIndex(detail => detail.EmployeeId)
            .HasDatabaseName("IX_Vacaciones_Alertas_Detalle_Empleado");

        builder.HasOne(detail => detail.Alert)
            .WithMany(alert => alert.Detalles)
            .HasForeignKey(detail => detail.AlertId)
            .HasConstraintName("FK_Vacaciones_Alertas_Detalle_Alerta")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(detail => detail.Employee)
            .WithMany()
            .HasForeignKey(detail => detail.EmployeeId)
            .HasConstraintName("FK_Vacaciones_Alertas_Detalle_Empleado")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(detail => detail.BossActual)
            .WithMany()
            .HasForeignKey(detail => detail.BossEmployeeIdActual)
            .HasConstraintName("FK_Vacaciones_Alertas_Detalle_Boss")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
