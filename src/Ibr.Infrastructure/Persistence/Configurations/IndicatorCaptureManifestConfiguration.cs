using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class IndicatorCaptureManifestConfiguration : IEntityTypeConfiguration<IndicatorCaptureManifest>
{
    public void Configure(EntityTypeBuilder<IndicatorCaptureManifest> builder)
    {
        builder.ToTable("Indicadores_Ciclo_Captura");
        builder.HasKey(x => x.CaptureId);
        builder.Property(x => x.CaptureId).HasColumnName("CaptureID").ValueGeneratedOnAdd();
        builder.Property(x => x.Anio).HasColumnName("Anio");
        builder.Property(x => x.Mes).HasColumnName("Mes");
        builder.Property(x => x.CicloHito).HasColumnName("CicloHito").HasMaxLength(20).IsUnicode(false);
        builder.Property(x => x.VersionCalculo).HasColumnName("VersionCalculo");
        builder.Property(x => x.FechaFotografia).HasColumnType("date");
        builder.Property(x => x.ObjetivoPlanificacion).HasColumnType("decimal(5,2)");
        builder.Property(x => x.ObjetivoRegistroBuk).HasColumnType("decimal(5,2)");
        builder.Property(x => x.ObjetivoGoce).HasColumnType("decimal(5,2)");
        builder.Property(x => x.InicioHorizonte).HasColumnType("date");
        builder.Property(x => x.FinHorizonte).HasColumnType("date");
        builder.Property(x => x.FechaProgramada).HasColumnType("date");
        builder.Property(x => x.FechaReferencia).HasColumnType("date");
        builder.Property(x => x.FechaCapturaUtc).HasColumnType("datetime2");
        builder.Property(x => x.Estado).HasMaxLength(20).IsUnicode(false);
        builder.Property(x => x.CapturaVersion).HasDefaultValue((short)1);
        builder.HasIndex(x => new { x.Anio, x.Mes, x.CicloHito, x.VersionCalculo, x.FechaFotografia, x.CapturaVersion })
            .IsUnique().HasDatabaseName("UX_Indicadores_Captura_Ciclo_Hito_Version");
    }
}
