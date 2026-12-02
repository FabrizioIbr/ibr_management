using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class PlanificacionConciliacionLogConfiguration : IEntityTypeConfiguration<PlanificacionConciliacionLog>
{
    public void Configure(EntityTypeBuilder<PlanificacionConciliacionLog> builder)
    {
        builder.ToTable("Planificacion_Conciliacion_Log");
        builder.HasKey(log => log.Id).HasName("PK_Planificacion_Conciliacion_Log");

        builder.Property(log => log.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(log => log.Accion).HasMaxLength(30).IsUnicode(false);
        builder.Property(log => log.PlanIds).HasMaxLength(500).IsUnicode(false);
        builder.Property(log => log.SolicitudIds).HasMaxLength(500).IsUnicode(false);
        builder.Property(log => log.ConnectId).HasColumnName("Connect_Id").HasMaxLength(100).IsUnicode(false);
        builder.Property(log => log.Justificacion).HasMaxLength(1000).IsUnicode(false);
        builder.Property(log => log.AntesJson).HasColumnName("AntesJson");
        builder.Property(log => log.DespuesJson).HasColumnName("DespuesJson");
        builder.Property(log => log.UsuarioEmployeeId).HasColumnName("UsuarioEmployeeID");
        builder.Property(log => log.Fecha).HasColumnType("datetime2");

        builder.HasIndex(log => new { log.EmployeeId, log.Fecha })
            .HasDatabaseName("IX_Planificacion_Conciliacion_Log_Empleado_Fecha");

        builder.HasOne(log => log.Employee)
            .WithMany()
            .HasForeignKey(log => log.EmployeeId)
            .HasConstraintName("FK_Planificacion_Conciliacion_Log_Empleado")
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(log => log.UsuarioEmployee)
            .WithMany()
            .HasForeignKey(log => log.UsuarioEmployeeId)
            .HasConstraintName("FK_Planificacion_Conciliacion_Log_Usuario")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
