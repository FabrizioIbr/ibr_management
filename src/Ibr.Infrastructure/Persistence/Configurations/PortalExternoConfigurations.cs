using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class PortalExternoAccesoConfiguration : IEntityTypeConfiguration<PortalExternoAcceso>
{
    public void Configure(EntityTypeBuilder<PortalExternoAcceso> builder)
    {
        builder.ToTable("PortalExternoAcceso", table =>
            table.HasCheckConstraint("CK_PortalExternoAcceso_Estado",
                "Estado IN ('Pendiente','Verificado','Expirado','Revocado','Consumido')"));

        builder.HasKey(item => item.AccesoID).HasName("PK_PortalExternoAcceso");
        builder.Property(item => item.AccesoID).HasColumnName("AccesoID");
        builder.Property(item => item.Portal).HasMaxLength(40);
        builder.Property(item => item.EmployeeID).HasColumnName("EmployeeID");
        builder.Property(item => item.CesadoProcesoID).HasColumnName("CesadoProcesoID");
        builder.Property(item => item.TokenHash);
        builder.Property(item => item.CodigoHash);
        builder.Property(item => item.CodigoSalt);
        builder.Property(item => item.CorreoEnmascarado).HasMaxLength(100);
        builder.Property(item => item.CorreoDestino).HasMaxLength(254);
        builder.Property(item => item.Estado).HasMaxLength(20).HasDefaultValue(PortalExternoAccesoEstado.Pendiente);
        builder.Property(item => item.ExpiraEl).HasColumnType("datetime2");
        builder.Property(item => item.CodigoExpiraEl).HasColumnType("datetime2");
        builder.Property(item => item.CodigoEnviadoEl).HasColumnType("datetime2");
        builder.Property(item => item.Intentos);
        builder.Property(item => item.VerificadoEl).HasColumnType("datetime2");
        builder.Property(item => item.UltimoAccesoEl).HasColumnType("datetime2");
        builder.Property(item => item.ConsumidoEl).HasColumnType("datetime2");
        builder.Property(item => item.RevocadoEl).HasColumnType("datetime2");
        builder.Property(item => item.RevocadoPor).HasMaxLength(150);
        builder.Property(item => item.MotivoRevocacion).HasMaxLength(300);
        builder.Property(item => item.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.IpSolicitud).HasMaxLength(45);

        builder.HasIndex(item => item.TokenHash)
            .HasDatabaseName("UX_PortalAcceso_Token")
            .IsUnique();
        builder.HasIndex(item => new { item.EmployeeID, item.Portal, item.Estado })
            .HasDatabaseName("IX_PortalExternoAcceso_Empleado");
        builder.HasIndex(item => item.CesadoProcesoID)
            .HasDatabaseName("IX_PortalExternoAcceso_Cesado");
        builder.HasIndex(item => new { item.Estado, item.ExpiraEl })
            .HasDatabaseName("IX_PortalExternoAcceso_Expira");

        builder.HasOne(item => item.Employee)
            .WithMany()
            .HasForeignKey(item => item.EmployeeID)
            .HasConstraintName("FK_PortalExternoAcceso_Empleado")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.CesadoProceso)
            .WithMany(cesado => cesado.AccesosExternos)
            .HasForeignKey(item => item.CesadoProcesoID)
            .HasConstraintName("FK_PortalExternoAcceso_CesadoProceso")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class PortalExternoConsultaLogConfiguration : IEntityTypeConfiguration<PortalExternoConsultaLog>
{
    public void Configure(EntityTypeBuilder<PortalExternoConsultaLog> builder)
    {
        builder.ToTable("PortalExternoConsultaLog");

        builder.HasKey(item => item.ConsultaID).HasName("PK_PortalExternoConsultaLog");
        builder.Property(item => item.ConsultaID).HasColumnName("ConsultaID");
        builder.Property(item => item.FechaHora).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.Portal).HasMaxLength(40);
        builder.Property(item => item.Ip).HasMaxLength(45);
        builder.Property(item => item.DocumentoHash);
        builder.Property(item => item.Resultado).HasMaxLength(20);
        builder.Property(item => item.UserAgent).HasMaxLength(300);
        builder.Property(item => item.AccesoID).HasColumnName("AccesoID");
        builder.Property(item => item.CesadoProcesoID).HasColumnName("CesadoProcesoID");
        builder.Property(item => item.Ruta).HasMaxLength(200);

        builder.HasIndex(item => new { item.AccesoID, item.FechaHora })
            .HasDatabaseName("IX_PortalExternoConsultaLog_Acceso")
            .IsDescending(false, true);
        builder.HasIndex(item => new { item.CesadoProcesoID, item.FechaHora })
            .HasDatabaseName("IX_PortalExternoConsultaLog_Cesado")
            .IsDescending(false, true);

        builder.HasOne(item => item.Acceso)
            .WithMany(acceso => acceso.Consultas)
            .HasForeignKey(item => item.AccesoID)
            .HasConstraintName("FK_PortalExternoConsultaLog_Acceso")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.CesadoProceso)
            .WithMany()
            .HasForeignKey(item => item.CesadoProcesoID)
            .HasConstraintName("FK_PortalExternoConsultaLog_Cesado")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
