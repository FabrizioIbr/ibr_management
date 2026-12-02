using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class CesadoProcesoConfiguration : IEntityTypeConfiguration<CesadoProceso>
{
    public void Configure(EntityTypeBuilder<CesadoProceso> builder)
    {
        builder.ToTable("CesadoProceso", table =>
        {
            table.HasCheckConstraint("CK_CesadoProceso_EstadoGeneral",
                "EstadoGeneral IN ('Abierto','EnVerificacion','Verificado','Observado','Cerrado','Anulado')");
            table.HasCheckConstraint("CK_CesadoProceso_EstadoVerificacionBUK",
                "EstadoVerificacionBUK IN ('Sin verificar','Confirmado','Discrepancia','No encontrado')");
            table.HasCheckConstraint("CK_CesadoProceso_EstadoVerificacionActivos",
                "EstadoVerificacionActivos IN ('Sin verificar','Con activos','Sin activos confirmados','Sin evidencia','En devolucion','Discrepancia','Liberado')");
        });

        builder.HasKey(item => item.CesadoProcesoID).HasName("PK_CesadoProceso");
        builder.Property(item => item.CesadoProcesoID).HasColumnName("CesadoProcesoID");
        builder.Property(item => item.EmployeeID).HasColumnName("EmployeeID");
        builder.Property(item => item.Periodo).HasMaxLength(20);
        builder.Property(item => item.Liquidacion).HasColumnType("bit");
        builder.Property(item => item.NetoLbs).HasColumnType("decimal(18,2)");
        builder.Property(item => item.ComentariosRemuneraciones).HasMaxLength(1000);
        builder.Property(item => item.FechaEnvioListaFinanzas).HasColumnType("date");
        builder.Property(item => item.AdministracionPunto).HasMaxLength(100);
        builder.Property(item => item.FechaLiberacionAdmin).HasColumnType("date");
        builder.Property(item => item.MacrosEnviadasFinanzas).HasDefaultValue(false);
        builder.Property(item => item.FechaPago).HasColumnType("date");
        builder.Property(item => item.FechaEnvioMacrosFinanzas).HasColumnType("date");
        builder.Property(item => item.EnviadoPorPlataforma).HasDefaultValue(false);
        builder.Property(item => item.TieneActivoEmpresa).HasDefaultValue(false);
        builder.Property(item => item.TieneDescuentoEquipo).HasDefaultValue(false);
        builder.Property(item => item.ActualizadoEl).HasColumnType("datetime2");
        builder.Property(item => item.ActualizadoPor).HasMaxLength(150);
        builder.Property(item => item.Origen).HasMaxLength(10).HasDefaultValue("Auto");
        builder.Property(item => item.SeguimientoActivo).HasDefaultValue(true);
        builder.Property(item => item.DesactivadoPor).HasMaxLength(150);
        builder.Property(item => item.DesactivadoEl).HasColumnType("datetime2");
        builder.Property(item => item.MotivoDesactivacion).HasMaxLength(300);

        builder.Property(item => item.FechaIngreso).HasColumnType("date");
        builder.Property(item => item.FechaCese).HasColumnType("date");
        builder.Property(item => item.CompanyID).HasColumnName("CompanyID");
        builder.Property(item => item.VinculoLaboralId).HasMaxLength(80);
        builder.Property(item => item.MotivoCese).HasMaxLength(100);
        builder.Property(item => item.ExpedienteClave).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(item => item.DatosOrigenJson);
        builder.Property(item => item.HashOrigen).HasMaxLength(64).IsUnicode(false).IsFixedLength();

        builder.Property(item => item.EstadoGeneral).HasMaxLength(30).HasDefaultValue(CesadoProcesoEstado.Abierto);
        builder.Property(item => item.EstadoVerificacionBUK).HasMaxLength(30).HasDefaultValue(CesadoProcesoEstado.SinVerificar);
        builder.Property(item => item.EstadoVerificacionActivos).HasMaxLength(30).HasDefaultValue(CesadoProcesoEstado.SinVerificar);
        builder.Property(item => item.FechaVerificacionBUK).HasColumnType("datetime2");
        builder.Property(item => item.FechaVerificacionActivos).HasColumnType("datetime2");
        builder.Property(item => item.VerificadoBUKPor).HasMaxLength(150);
        builder.Property(item => item.VerificadoActivosPor).HasMaxLength(150);
        builder.Property(item => item.ObservacionVerificacion).HasMaxLength(1000);
        builder.Property(item => item.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.CreadoPor).HasMaxLength(150);
        builder.Property(item => item.RowVersion).IsRowVersion();

        builder.HasIndex(item => item.ExpedienteClave)
            .HasDatabaseName("UX_CesadoProceso_Expediente")
            .IsUnique()
            .HasFilter("[ExpedienteClave] IS NOT NULL");
        builder.HasIndex(item => new { item.EmployeeID, item.FechaIngreso, item.FechaCese })
            .HasDatabaseName("IX_CesadoProceso_Empleado_Fechas");
        builder.HasIndex(item => new { item.EstadoGeneral, item.EstadoVerificacionActivos, item.SeguimientoActivo })
            .HasDatabaseName("IX_CesadoProceso_Estado");
        builder.HasIndex(item => item.VinculoLaboralId)
            .HasDatabaseName("IX_CesadoProceso_Vinculo");
        builder.HasIndex(item => item.CompanyID)
            .HasDatabaseName("IX_CesadoProceso_Company");

        builder.HasOne(item => item.Employee)
            .WithMany()
            .HasForeignKey(item => item.EmployeeID)
            .HasConstraintName("FK_CesadoProceso_Empleado")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.Company)
            .WithMany()
            .HasForeignKey(item => item.CompanyID)
            .HasConstraintName("FK_CesadoProceso_Company")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class CesadoProcesoActivoConfiguration : IEntityTypeConfiguration<CesadoProcesoActivo>
{
    public void Configure(EntityTypeBuilder<CesadoProcesoActivo> builder)
    {
        builder.ToTable("CesadoProcesoActivos", table =>
        {
            table.HasCheckConstraint("CK_CesadoProcesoActivos_EstadoActivo",
                "EstadoActivo IN ('ASIGNADO','DESASIGNADO','ASIGNADO TEMPORAL','DESASIGNADO TEMPORAL','BAJA','CAMBIO','DESCONOCIDO')");
            table.HasCheckConstraint("CK_CesadoProcesoActivos_EstadoVerificacion",
                "EstadoVerificacion IN ('Sin verificar','Con activos','Sin activos confirmados','Sin evidencia','En devolucion','Discrepancia','Liberado')");
            table.HasCheckConstraint("CK_CesadoProcesoActivos_OrigenEvidencia",
                "OrigenEvidencia IN ('Kardex','Solicitud','Manual','Excel')");
        });

        builder.HasKey(item => item.CesadoProcesoActivoID).HasName("PK_CesadoProcesoActivos");
        builder.Property(item => item.CesadoProcesoActivoID).HasColumnName("CesadoProcesoActivoID");
        builder.Property(item => item.CesadoProcesoID).HasColumnName("CesadoProcesoID");
        builder.Property(item => item.ZohoKardexID).HasColumnName("ZohoKardexID");
        builder.Property(item => item.ZohoKardexDetalleID).HasColumnName("ZohoKardexDetalleID");
        builder.Property(item => item.TrasladoID).HasColumnName("TrasladoID");
        builder.Property(item => item.EvidenciaClave).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(item => item.TipoActivo).HasMaxLength(40);
        builder.Property(item => item.IdentificadorActivo).HasMaxLength(100);
        builder.Property(item => item.NumeroSerie).HasMaxLength(50);
        builder.Property(item => item.EstadoActivo).HasMaxLength(30);
        builder.Property(item => item.FechaAsignacion).HasColumnType("date");
        builder.Property(item => item.FechaDesasignacion).HasColumnType("date");
        builder.Property(item => item.OrigenEvidencia).HasMaxLength(20);
        builder.Property(item => item.EstadoVerificacion).HasMaxLength(30);
        builder.Property(item => item.ObservacionInterna).HasMaxLength(500);
        builder.Property(item => item.MensajePublico).HasMaxLength(400);
        builder.Property(item => item.EsPublico).HasDefaultValue(false);
        builder.Property(item => item.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.CreadoPor).HasMaxLength(150);
        builder.Property(item => item.ActualizadoEl).HasColumnType("datetime2");
        builder.Property(item => item.ActualizadoPor).HasMaxLength(150);

        builder.HasIndex(item => item.EvidenciaClave)
            .HasDatabaseName("UX_CesadoProcesoActivos_Evidencia")
            .IsUnique();
        builder.HasIndex(item => new { item.CesadoProcesoID, item.ZohoKardexDetalleID })
            .HasDatabaseName("UX_CesadoProcesoActivos_Detalle")
            .IsUnique()
            .HasFilter("[ZohoKardexDetalleID] IS NOT NULL");
        builder.HasIndex(item => new { item.CesadoProcesoID, item.EstadoVerificacion })
            .HasDatabaseName("IX_CesadoProcesoActivos_Cesado_Estado");
        builder.HasIndex(item => item.IdentificadorActivo)
            .HasDatabaseName("IX_CesadoProcesoActivos_Identificador");
        builder.HasIndex(item => item.TrasladoID)
            .HasDatabaseName("IX_CesadoProcesoActivos_Traslado");

        builder.HasOne(item => item.CesadoProceso)
            .WithMany(cesado => cesado.Activos)
            .HasForeignKey(item => item.CesadoProcesoID)
            .HasConstraintName("FK_CesadoProcesoActivos_Cesado")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.ZohoKardex)
            .WithMany(kardex => kardex.Evidencias)
            .HasForeignKey(item => item.ZohoKardexID)
            .HasConstraintName("FK_CesadoProcesoActivos_Kardex")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.ZohoKardexDetalle)
            .WithMany(detalle => detalle.Evidencias)
            .HasForeignKey(item => item.ZohoKardexDetalleID)
            .HasConstraintName("FK_CesadoProcesoActivos_KardexDetalle")
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(item => item.Traslado)
            .WithMany(traslado => traslado.Evidencias)
            .HasForeignKey(item => item.TrasladoID)
            .HasConstraintName("FK_CesadoProcesoActivos_Traslado")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class CesadoProcesoHistorialConfiguration : IEntityTypeConfiguration<CesadoProcesoHistorial>
{
    public void Configure(EntityTypeBuilder<CesadoProcesoHistorial> builder)
    {
        builder.ToTable("CesadoProcesoHistorial", table =>
            table.HasCheckConstraint("CK_CesadoProcesoHistorial_Origen",
                "Origen IN ('Manual','BUK','Zoho','Sistema','Excel')"));

        builder.HasKey(item => item.CesadoProcesoHistorialID).HasName("PK_CesadoProcesoHistorial");
        builder.Property(item => item.CesadoProcesoHistorialID).HasColumnName("CesadoProcesoHistorialID");
        builder.Property(item => item.CesadoProcesoID).HasColumnName("CesadoProcesoID");
        builder.Property(item => item.EventoClave).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(item => item.TipoEvento).HasMaxLength(30);
        builder.Property(item => item.Campo).HasMaxLength(80);
        builder.Property(item => item.ValorAnterior).HasMaxLength(1000);
        builder.Property(item => item.ValorNuevo).HasMaxLength(1000);
        builder.Property(item => item.EstadoAnterior).HasMaxLength(30);
        builder.Property(item => item.EstadoNuevo).HasMaxLength(30);
        builder.Property(item => item.Motivo).HasMaxLength(300);
        builder.Property(item => item.Origen).HasMaxLength(20);
        builder.Property(item => item.Usuario).HasMaxLength(150);
        builder.Property(item => item.FechaEvento).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(item => item.MensajePublico).HasMaxLength(400);
        builder.Property(item => item.EsPublico).HasDefaultValue(false);

        builder.HasIndex(item => item.EventoClave)
            .HasDatabaseName("UX_CesadoProcesoHistorial_Evento")
            .IsUnique();
        builder.HasIndex(item => new { item.CesadoProcesoID, item.FechaEvento })
            .HasDatabaseName("IX_CesadoProcesoHistorial_Cesado_Fecha")
            .IsDescending(false, true);
        builder.HasIndex(item => new { item.EsPublico, item.FechaEvento })
            .HasDatabaseName("IX_CesadoProcesoHistorial_Publico")
            .IsDescending(false, true);

        builder.HasOne(item => item.CesadoProceso)
            .WithMany(cesado => cesado.Historial)
            .HasForeignKey(item => item.CesadoProcesoID)
            .HasConstraintName("FK_CesadoProcesoHistorial_Cesado")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
