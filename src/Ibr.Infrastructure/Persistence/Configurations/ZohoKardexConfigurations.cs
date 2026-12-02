using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class ZohoKardexConfiguration : IEntityTypeConfiguration<ZohoKardex>
{
    public void Configure(EntityTypeBuilder<ZohoKardex> builder)
    {
        builder.ToTable("ZohoKardex", table =>
        {
            table.HasCheckConstraint("CK_ZohoKardex_EstatusGeneralTrabajador",
                "EstatusGeneralTrabajador IS NULL OR EstatusGeneralTrabajador IN ('ACTIVO','INACTIVO')");
            table.HasCheckConstraint("CK_ZohoKardex_ValidacionFinanzas",
                "ValidacionFinanzas IS NULL OR ValidacionFinanzas IN ('PENDIENTE LIBERACION','LIBERADO')");
        });

        builder.HasKey(item => item.ZohoKardexID).HasName("PK_ZohoKardex");
        builder.Property(item => item.ZohoKardexID).HasColumnName("ZohoKardexID");
        builder.Property(item => item.ZohoRecordId).HasMaxLength(40);
        builder.Property(item => item.DocumentType).HasMaxLength(10);
        builder.Property(item => item.DocumentNumber).HasMaxLength(20);
        builder.Property(item => item.EmployeeID).HasColumnName("EmployeeID");
        builder.Property(item => item.NombreCompleto).HasMaxLength(200);
        builder.Property(item => item.EstatusTrabajador).HasMaxLength(40);
        builder.Property(item => item.EstatusAtencion).HasMaxLength(40);
        builder.Property(item => item.EstatusGeneralTrabajador).HasMaxLength(20);
        builder.Property(item => item.ValidacionFinanzas).HasMaxLength(30);
        builder.Property(item => item.AsignadoEn).HasMaxLength(30);
        builder.Property(item => item.Sede).HasMaxLength(50);
        builder.Property(item => item.Linea).HasMaxLength(50);
        builder.Property(item => item.Departamento).HasMaxLength(100);
        builder.Property(item => item.DetalleSolicitud).HasMaxLength(80);
        builder.Property(item => item.EstadoTI).HasMaxLength(40);
        builder.Property(item => item.FechaIngreso).HasColumnType("date");
        builder.Property(item => item.FechaCese).HasColumnType("date");
        builder.Property(item => item.FechaLiberacionLiquidacion).HasColumnType("date");
        builder.Property(item => item.FechaRecepcionDocumento).HasColumnType("datetime2");
        builder.Property(item => item.FechaRegistro).HasColumnType("datetime2");
        builder.Property(item => item.FechaNuevaSolicitud).HasColumnType("datetime2");
        builder.Property(item => item.Correlativo).HasMaxLength(50);
        builder.Property(item => item.SolicitudReferencia).HasMaxLength(50);
        builder.Property(item => item.ValorActivoSoles).HasColumnType("decimal(18,2)");
        builder.Property(item => item.ZohoLastActivityTime).HasColumnType("datetime2");
        builder.Property(item => item.UltimaConsultaZohoEl).HasColumnType("datetime2");
        builder.Property(item => item.HashOrigen).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(item => item.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.ActualizadoEl).HasColumnType("datetime2");

        builder.HasIndex(item => item.ZohoRecordId)
            .HasDatabaseName("UX_ZohoKardex_Record")
            .IsUnique();
        builder.HasIndex(item => new { item.DocumentType, item.DocumentNumber })
            .HasDatabaseName("IX_ZohoKardex_Documento");
        builder.HasIndex(item => item.EmployeeID)
            .HasDatabaseName("IX_ZohoKardex_Empleado");
        builder.HasIndex(item => new { item.FechaCese, item.FechaIngreso })
            .HasDatabaseName("IX_ZohoKardex_Fechas");

        builder.HasOne(item => item.Employee)
            .WithMany()
            .HasForeignKey(item => item.EmployeeID)
            .HasConstraintName("FK_ZohoKardex_Empleado")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class ZohoKardexDetalleConfiguration : IEntityTypeConfiguration<ZohoKardexDetalle>
{
    public void Configure(EntityTypeBuilder<ZohoKardexDetalle> builder)
    {
        builder.ToTable("ZohoKardexDetalle", table =>
            table.HasCheckConstraint("CK_ZohoKardexDetalle_EstatusActivo",
                "EstatusActivo IN ('ASIGNADO','DESASIGNADO','ASIGNADO TEMPORAL','DESASIGNADO TEMPORAL','BAJA','CAMBIO','DESCONOCIDO')"));

        builder.HasKey(item => item.ZohoKardexDetalleID).HasName("PK_ZohoKardexDetalle");
        builder.Property(item => item.ZohoKardexDetalleID).HasColumnName("ZohoKardexDetalleID");
        builder.Property(item => item.ZohoKardexID).HasColumnName("ZohoKardexID");
        builder.Property(item => item.ZohoDetalleRecordId).HasMaxLength(40);
        builder.Property(item => item.TipoActivo).HasMaxLength(40);
        builder.Property(item => item.IdentificadorActivo).HasMaxLength(100);
        builder.Property(item => item.NumeroSerie).HasMaxLength(50);
        builder.Property(item => item.EstatusActivo).HasMaxLength(30);
        builder.Property(item => item.FechaAsignacion).HasColumnType("date");
        builder.Property(item => item.FechaDesasignacion).HasColumnType("date");
        builder.Property(item => item.AsignacionEn).HasMaxLength(30);
        builder.Property(item => item.Observaciones).HasMaxLength(500);
        builder.Property(item => item.CreatedTime).HasColumnType("datetime2");
        builder.Property(item => item.ModifiedTime).HasColumnType("datetime2");
        builder.Property(item => item.HashOrigen).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(item => item.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.ActualizadoEl).HasColumnType("datetime2");

        builder.HasIndex(item => new { item.ZohoKardexID, item.ZohoDetalleRecordId })
            .HasDatabaseName("UX_ZohoKardexDetalle_Record")
            .IsUnique();
        builder.HasIndex(item => item.IdentificadorActivo)
            .HasDatabaseName("IX_ZohoKardexDetalle_Identificador");
        builder.HasIndex(item => new { item.EstatusActivo, item.FechaDesasignacion })
            .HasDatabaseName("IX_ZohoKardexDetalle_Estado");
        builder.HasIndex(item => new { item.FechaAsignacion, item.FechaDesasignacion })
            .HasDatabaseName("IX_ZohoKardexDetalle_Fechas");

        builder.HasOne(item => item.Kardex)
            .WithMany(kardex => kardex.Detalles)
            .HasForeignKey(item => item.ZohoKardexID)
            .HasConstraintName("FK_ZohoKardexDetalle_Kardex")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class ZohoKardexHistorialConfiguration : IEntityTypeConfiguration<ZohoKardexHistorial>
{
    public void Configure(EntityTypeBuilder<ZohoKardexHistorial> builder)
    {
        builder.ToTable("ZohoKardexHistorial");

        builder.HasKey(item => item.ZohoKardexHistorialID).HasName("PK_ZohoKardexHistorial");
        builder.Property(item => item.ZohoKardexHistorialID).HasColumnName("ZohoKardexHistorialID");
        builder.Property(item => item.ZohoKardexID).HasColumnName("ZohoKardexID");
        builder.Property(item => item.ZohoKardexDetalleID).HasColumnName("ZohoKardexDetalleID");
        builder.Property(item => item.EventoClave).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(item => item.TipoEvento).HasMaxLength(30);
        builder.Property(item => item.Campo).HasMaxLength(80);
        builder.Property(item => item.ValorAnterior).HasMaxLength(400);
        builder.Property(item => item.ValorNuevo).HasMaxLength(400);
        builder.Property(item => item.FechaEvento).HasColumnType("datetime2");
        builder.Property(item => item.OrigenFecha).HasMaxLength(15);
        builder.Property(item => item.MensajePublico).HasMaxLength(400);
        builder.Property(item => item.EsPublico).HasDefaultValue(false);
        builder.Property(item => item.MensajeEditado).HasDefaultValue(false);
        builder.Property(item => item.DetectadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(item => item.EventoClave)
            .HasDatabaseName("UX_ZohoKardexHistorial_Evento")
            .IsUnique();
        builder.HasIndex(item => new { item.ZohoKardexID, item.FechaEvento })
            .HasDatabaseName("IX_ZohoKardexHistorial_Kardex_Fecha")
            .IsDescending(false, true);
        builder.HasIndex(item => item.ZohoKardexDetalleID)
            .HasDatabaseName("IX_ZohoKardexHistorial_Detalle");
        builder.HasIndex(item => new { item.EsPublico, item.FechaEvento })
            .HasDatabaseName("IX_ZohoKardexHistorial_Publico")
            .IsDescending(false, true);

        builder.HasOne(item => item.Kardex)
            .WithMany(kardex => kardex.Historial)
            .HasForeignKey(item => item.ZohoKardexID)
            .HasConstraintName("FK_ZohoKardexHistorial_Kardex")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.Detalle)
            .WithMany(detalle => detalle.Historial)
            .HasForeignKey(item => item.ZohoKardexDetalleID)
            .HasConstraintName("FK_ZohoKardexHistorial_Detalle")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
