using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class TrasladoActivosConfiguration : IEntityTypeConfiguration<TrasladoActivos>
{
    public void Configure(EntityTypeBuilder<TrasladoActivos> builder)
    {
        builder.ToTable("TrasladoActivos");

        builder.HasKey(item => item.TrasladoID).HasName("PK_TrasladoActivos");
        builder.Property(item => item.TrasladoID).HasColumnName("TrasladoID");
        builder.Property(item => item.ZohoRecordId).HasMaxLength(40);
        builder.Property(item => item.Ticket).HasMaxLength(50);
        builder.Property(item => item.NroSolicitud).HasMaxLength(50);
        builder.Property(item => item.Correlativo).HasMaxLength(50);
        builder.Property(item => item.TipoSolicitud).HasMaxLength(100);
        builder.Property(item => item.DetalleSolicitud);
        builder.Property(item => item.FechaHoraSolicitud).HasColumnType("datetime2");
        builder.Property(item => item.FechaEstimadaAtencion).HasColumnType("date");
        builder.Property(item => item.SolicitanteNombre).HasMaxLength(200);
        builder.Property(item => item.SolicitanteCorreo).HasMaxLength(200);
        builder.Property(item => item.TipoDocumento).HasMaxLength(10);
        builder.Property(item => item.NumeroDocumento).HasMaxLength(20);
        builder.Property(item => item.NombreCompleto).HasMaxLength(200);
        builder.Property(item => item.Campania).HasMaxLength(150);
        builder.Property(item => item.UnidadNegocio).HasMaxLength(150);
        builder.Property(item => item.Telefono).HasMaxLength(30);
        builder.Property(item => item.ContactoEmergencia).HasMaxLength(30);
        builder.Property(item => item.Distrito).HasMaxLength(100);
        builder.Property(item => item.Direccion).HasMaxLength(300);
        builder.Property(item => item.Referencias).HasMaxLength(500);
        builder.Property(item => item.EstadoGeneral).HasMaxLength(60);
        builder.Property(item => item.EstadoFecha).HasColumnType("datetime2");
        builder.Property(item => item.ZohoModifiedTime).HasColumnType("datetime2");
        builder.Property(item => item.CesadoID).HasColumnName("CesadoID");
        builder.Property(item => item.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.ActualizadoEl).HasColumnType("datetime2");
        builder.Property(item => item.UltimaConsultaZohoEl).HasColumnType("datetime2");

        builder.Property(item => item.SubtipoSolicitud).HasMaxLength(30);
        builder.Property(item => item.TipoSolicitudSede).HasMaxLength(80);
        builder.Property(item => item.EstadoRevision).HasMaxLength(40);
        builder.Property(item => item.EstadoTI).HasMaxLength(40);
        builder.Property(item => item.ConfirmacionTI).HasMaxLength(10);
        builder.Property(item => item.CasoResuelto).HasMaxLength(10);
        builder.Property(item => item.MotivoCambio).HasMaxLength(150);
        builder.Property(item => item.MotivoDesestimiento).HasMaxLength(300);
        builder.Property(item => item.SedeAsignacion).HasMaxLength(50);
        builder.Property(item => item.ParaSerAsignadoEn).HasMaxLength(20);
        builder.Property(item => item.CondicionActivo).HasMaxLength(20);
        builder.Property(item => item.EquipoAEntregarORecoger).HasMaxLength(500);
        builder.Property(item => item.OrigenTraslado).HasMaxLength(150);
        builder.Property(item => item.DestinoTraslado).HasMaxLength(150);
        builder.Property(item => item.BienATrasladar).HasMaxLength(150);
        builder.Property(item => item.ZohoKardexRecordId).HasMaxLength(40);
        builder.Property(item => item.ZohoKardexID).HasColumnName("ZohoKardexID");
        builder.Property(item => item.ZohoNumeroSolicitudRecordId).HasMaxLength(40);
        builder.Property(item => item.ZohoControlActivoRecordId).HasMaxLength(40);
        builder.Property(item => item.FechaHoraAtencion).HasColumnType("datetime2");
        builder.Property(item => item.FechaHoraDesestimiento).HasColumnType("datetime2");
        builder.Property(item => item.FechaRechazo).HasColumnType("datetime2");
        builder.Property(item => item.FechaCargosATI).HasColumnType("datetime2");
        builder.Property(item => item.FechaCargosAFinanzas).HasColumnType("datetime2");
        builder.Property(item => item.FechaLiberacionFinanzas).HasColumnType("date");
        builder.Property(item => item.FechaCese).HasColumnType("date");
        builder.Property(item => item.FechaIngreso).HasColumnType("date");
        builder.Property(item => item.FechaReporteRemuneraciones).HasColumnType("date");
        builder.Property(item => item.FechaEnvioMacroRemuneraciones).HasColumnType("date");
        builder.Property(item => item.FechaPagoLiquidacion).HasColumnType("date");
        builder.Property(item => item.FechaVerificacionInventario).HasColumnType("datetime2");
        builder.Property(item => item.FechaInicialVerificacionKardex).HasColumnType("datetime2");
        builder.Property(item => item.ZohoLastActivityTime).HasColumnType("datetime2");
        builder.Property(item => item.HashOrigen).HasMaxLength(64).IsUnicode(false).IsFixedLength();

        builder.HasIndex(item => item.ZohoRecordId)
            .HasDatabaseName("UX_TrasladoActivos_Zoho")
            .IsUnique();
        builder.HasIndex(item => new { item.TipoDocumento, item.NumeroDocumento })
            .HasDatabaseName("IX_TrasladoActivos_Doc");
        builder.HasIndex(item => item.CesadoID)
            .HasDatabaseName("IX_TrasladoActivos_Cesado");
        builder.HasIndex(item => item.FechaHoraSolicitud)
            .HasDatabaseName("IX_TrasladoActivos_Solicitud")
            .IsDescending(true);
        builder.HasIndex(item => new { item.EstadoGeneral, item.EstadoFecha })
            .HasDatabaseName("IX_TrasladoActivos_Estado")
            .IsDescending(false, true);
        builder.HasIndex(item => item.ZohoKardexID)
            .HasDatabaseName("IX_TrasladoActivos_Kardex");

        builder.HasOne(item => item.Cesado)
            .WithMany(cesado => cesado.Traslados)
            .HasForeignKey(item => item.CesadoID)
            .HasConstraintName("FK_TrasladoActivos_Cesado")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.ZohoKardex)
            .WithMany(kardex => kardex.Traslados)
            .HasForeignKey(item => item.ZohoKardexID)
            .HasConstraintName("FK_TrasladoActivos_ZohoKardex")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class TrasladoActivosHistorialConfiguration : IEntityTypeConfiguration<TrasladoActivosHistorial>
{
    public void Configure(EntityTypeBuilder<TrasladoActivosHistorial> builder)
    {
        builder.ToTable("TrasladoActivosHistorial");

        builder.HasKey(item => item.HistorialID).HasName("PK_TrasladoActivosHistorial");
        builder.Property(item => item.HistorialID).HasColumnName("HistorialID");
        builder.Property(item => item.TrasladoID).HasColumnName("TrasladoID");
        builder.Property(item => item.Estado).HasMaxLength(60);
        builder.Property(item => item.FechaEstado).HasColumnType("datetime2");
        builder.Property(item => item.OrigenFecha).HasMaxLength(15);
        builder.Property(item => item.MensajePublico).HasMaxLength(300);
        builder.Property(item => item.EsPublico).HasDefaultValue(true);
        builder.Property(item => item.MensajeEditado).HasDefaultValue(false);
        builder.Property(item => item.DetectadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(item => new { item.TrasladoID, item.Estado, item.FechaEstado })
            .HasDatabaseName("UX_TrasladoHist")
            .IsUnique();

        builder.HasOne(item => item.Traslado)
            .WithMany(traslado => traslado.Historial)
            .HasForeignKey(item => item.TrasladoID)
            .HasConstraintName("FK_TrasladoActivosHistorial_Traslado")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
