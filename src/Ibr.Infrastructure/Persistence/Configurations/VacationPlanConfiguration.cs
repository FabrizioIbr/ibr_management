using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationPlanConfiguration : IEntityTypeConfiguration<VacationPlan>
{
    public void Configure(EntityTypeBuilder<VacationPlan> builder)
    {
        builder.ToTable("Planificacion_Vacaciones");
        builder.HasKey(plan => plan.Id).HasName("PK_Planificacion_Vacaciones");
        builder.Property(plan => plan.Id).ValueGeneratedOnAdd();
        builder.Property(plan => plan.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(plan => plan.FechaInicioPropuesta).HasColumnType("date");
        builder.Property(plan => plan.FechaFinPropuesta).HasColumnType("date");
        builder.Property(plan => plan.DiasPropuestos).HasColumnType("decimal(10,2)");
        builder.Property(plan => plan.Estado).HasMaxLength(50).IsUnicode(false).HasDefaultValueSql("('Planificado')");
        builder.Property(plan => plan.Origen).HasColumnName("Origen").HasMaxLength(30).IsUnicode(false)
            .HasDefaultValue(VacationPlanOrigin.Aprobador);
        // Sin tipo explícito: en SQL Server el string libre mapea a nvarchar(max) (la columna
        // real del script 2026-11-20) y en SQLite a TEXT, igual que Observaciones.
        builder.Property(plan => plan.DesgloseBolsas).HasColumnName("DesgloseBolsas");
        builder.Property(plan => plan.CreatedAt).HasDefaultValueSql("(getdate())");
        builder.Property(plan => plan.UpdatedAt).HasDefaultValueSql("(getdate())");
        builder.Property(plan => plan.CreatedByEmail).HasMaxLength(150).IsUnicode(false);
        builder.Property(plan => plan.CreatedByEmployeeId).HasColumnName("CreatedByEmployeeID");
        builder.Property(plan => plan.DeletedAt).HasColumnType("datetime2");
        builder.Property(plan => plan.DeletedByEmployeeId).HasColumnName("DeletedByEmployeeID");
        builder.Property(plan => plan.DeleteReason).HasMaxLength(300);
        builder.Property(plan => plan.ConnectId)
            .HasColumnName("Connect_Id")
            .HasMaxLength(100)
            .IsUnicode(false);
        builder.Property(plan => plan.SolicitudId).HasColumnName("SolicitudID");

        builder.HasOne(plan => plan.Solicitud)
            .WithMany()
            .HasForeignKey(plan => plan.SolicitudId)
            .HasConstraintName("FK_Planificacion_Solicitud")
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(plan => plan.SolicitudId)
            .HasDatabaseName("IX_Planificacion_SolicitudID");
        builder.HasIndex(plan => plan.ConnectId)
            .HasDatabaseName("IX_Planificacion_ConnectId");

        // Borrado lógico: todo el motor y la UI dejan de ver el plan sin perder trazabilidad.
        builder.HasQueryFilter(plan => plan.DeletedAt == null);

        builder.HasOne(plan => plan.Employee)
            .WithMany()
            .HasForeignKey(plan => plan.EmployeeId)
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(plan => plan.CreatedByEmployee)
            .WithMany()
            .HasForeignKey(plan => plan.CreatedByEmployeeId)
            .HasConstraintName("FK_Planificacion_Creador")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
