using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class PlanificacionEnvioConfiguration : IEntityTypeConfiguration<PlanificacionEnvio>
{
    public void Configure(EntityTypeBuilder<PlanificacionEnvio> builder)
    {
        builder.ToTable("Planificacion_Envios");
        builder.HasKey(envio => envio.Id).HasName("PK_Planificacion_Envios");
        builder.Property(envio => envio.Id).ValueGeneratedOnAdd();
        builder.Property(envio => envio.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(envio => envio.EnviadoPorEmployeeId).HasColumnName("EnviadoPorEmployeeID");
        builder.Property(envio => envio.Tipo).HasMaxLength(20).IsUnicode(false).HasDefaultValue(PlanificacionEnvioTipo.Inicial);
        builder.Property(envio => envio.Destinatario).HasMaxLength(150).IsUnicode(false);
        builder.Property(envio => envio.CC).HasMaxLength(1000).IsUnicode(false);
        builder.Property(envio => envio.FechaEnvio).HasColumnType("datetime2");
        builder.Property(envio => envio.Asunto).HasMaxLength(250);
        builder.Property(envio => envio.CuerpoHtml).HasColumnName("CuerpoHtml");
        builder.Property(envio => envio.SnapshotJson).HasColumnName("SnapshotJson");
        builder.Property(envio => envio.Resultado).HasMaxLength(20).IsUnicode(false);
        builder.Property(envio => envio.Error).HasMaxLength(1000);
        builder.Property(envio => envio.ClaveIdempotencia).HasMaxLength(200).IsUnicode(false);
        builder.Property(envio => envio.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(envio => envio.ClaveIdempotencia)
            .IsUnique()
            .HasDatabaseName("UX_Planificacion_Envios_Idempotencia");
        builder.HasIndex(envio => new { envio.EmployeeId, envio.FechaEnvio })
            .HasDatabaseName("IX_Planificacion_Envios_Empleado_Fecha");
        builder.HasIndex(envio => new { envio.EmployeeId, envio.Resultado, envio.FechaEnvio })
            .HasDatabaseName("IX_Planificacion_Envios_Estado");

        builder.HasOne(envio => envio.Employee)
            .WithMany()
            .HasForeignKey(envio => envio.EmployeeId)
            .HasConstraintName("FK_Planificacion_Envios_Empleado")
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(envio => envio.EnviadoPorEmployee)
            .WithMany()
            .HasForeignKey(envio => envio.EnviadoPorEmployeeId)
            .HasConstraintName("FK_Planificacion_Envios_Usuario")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public class PlanificacionEnvioDetalleConfiguration : IEntityTypeConfiguration<PlanificacionEnvioDetalle>
{
    public void Configure(EntityTypeBuilder<PlanificacionEnvioDetalle> builder)
    {
        builder.ToTable("Planificacion_Envios_Detalle");
        builder.HasKey(detalle => detalle.Id).HasName("PK_Planificacion_Envios_Detalle");
        builder.Property(detalle => detalle.Id).ValueGeneratedOnAdd();
        builder.Property(detalle => detalle.EnvioId).HasColumnName("EnvioID");
        builder.Property(detalle => detalle.PlanId).HasColumnName("PlanID");
        builder.Property(detalle => detalle.ConnectId).HasColumnName("Connect_Id").HasMaxLength(100).IsUnicode(false);
        builder.Property(detalle => detalle.FechaInicio).HasColumnType("date");
        builder.Property(detalle => detalle.FechaFin).HasColumnType("date");
        builder.Property(detalle => detalle.Dias).HasColumnType("decimal(12,4)");
        builder.Property(detalle => detalle.Periodo).HasMaxLength(50).IsUnicode(false);
        builder.Property(detalle => detalle.TipoVacaciones).HasMaxLength(30).IsUnicode(false);
        builder.Property(detalle => detalle.SnapshotJson).HasColumnName("SnapshotJson");

        builder.HasIndex(detalle => detalle.EnvioId)
            .HasDatabaseName("IX_Planificacion_Envios_Detalle_Envio");
        builder.HasIndex(detalle => detalle.PlanId)
            .HasDatabaseName("IX_Planificacion_Envios_Detalle_Plan");

        builder.HasOne(detalle => detalle.Envio)
            .WithMany(envio => envio.Detalles)
            .HasForeignKey(detalle => detalle.EnvioId)
            .HasConstraintName("FK_Planificacion_Envios_Detalle_Envio")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(detalle => detalle.Plan)
            .WithMany()
            .HasForeignKey(detalle => detalle.PlanId)
            .HasConstraintName("FK_Planificacion_Envios_Detalle_Plan")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
