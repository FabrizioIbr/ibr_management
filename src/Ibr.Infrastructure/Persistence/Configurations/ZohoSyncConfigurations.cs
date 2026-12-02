using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class ZohoSyncEstadoConfiguration : IEntityTypeConfiguration<ZohoSyncEstado>
{
    public void Configure(EntityTypeBuilder<ZohoSyncEstado> builder)
    {
        builder.ToTable("ZohoSyncEstado");
        builder.HasKey(item => item.Modulo).HasName("PK_ZohoSyncEstado");
        builder.Property(item => item.Modulo).HasMaxLength(80);
        builder.Property(item => item.UltimoModifiedTime).HasColumnType("datetime2");
        builder.Property(item => item.UltimaCorridaOkEl).HasColumnType("datetime2");
        builder.Property(item => item.SyncCompletoEl).HasColumnType("datetime2");
        builder.Property(item => item.CursorCampo).HasMaxLength(40);
        builder.Property(item => item.CursorValor).HasColumnType("datetime2");
        builder.Property(item => item.UltimoError).HasMaxLength(1000);
    }
}

public sealed class ZohoSyncLogConfiguration : IEntityTypeConfiguration<ZohoSyncLog>
{
    public void Configure(EntityTypeBuilder<ZohoSyncLog> builder)
    {
        builder.ToTable("ZohoSyncLog");
        builder.HasKey(item => item.SyncID).HasName("PK_ZohoSyncLog");
        builder.Property(item => item.SyncID).HasColumnName("SyncID");
        builder.Property(item => item.IntegrationRunID).HasColumnName("IntegrationRunID");
        builder.Property(item => item.Modulo).HasMaxLength(80);
        builder.Property(item => item.Modo).HasMaxLength(15);
        builder.Property(item => item.IniciadoEl).HasColumnType("datetime2");
        builder.Property(item => item.FinalizadoEl).HasColumnType("datetime2");
        builder.Property(item => item.DesdeModifiedTime).HasColumnType("datetime2");
        builder.Property(item => item.HastaModifiedTime).HasColumnType("datetime2");
        builder.Property(item => item.Leidos).HasDefaultValue(0);
        builder.Property(item => item.Insertados).HasDefaultValue(0);
        builder.Property(item => item.Actualizados).HasDefaultValue(0);
        builder.Property(item => item.Omitidos).HasDefaultValue(0);
        builder.Property(item => item.Exito).HasDefaultValue(false);
        builder.Property(item => item.Error).HasMaxLength(1000);
        builder.Property(item => item.Detalle);
        builder.Property(item => item.Documento).HasMaxLength(20);
        builder.Property(item => item.CursorCampo).HasMaxLength(40);

        builder.HasIndex(item => new { item.Modulo, item.IniciadoEl })
            .HasDatabaseName("IX_ZohoSyncLog_Modulo")
            .IsDescending(false, true);
        builder.HasIndex(item => new { item.Modulo, item.Documento, item.IniciadoEl })
            .HasDatabaseName("IX_ZohoSyncLog_Modulo_Documento")
            .IsDescending(false, false, true);
    }
}
