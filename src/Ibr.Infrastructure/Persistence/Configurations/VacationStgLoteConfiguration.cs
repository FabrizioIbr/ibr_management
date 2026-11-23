using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationStgLoteConfiguration : IEntityTypeConfiguration<VacationStgLote>
{
    public void Configure(EntityTypeBuilder<VacationStgLote> builder)
    {
        builder.ToTable("Vacaciones_StgLote");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("LoteID").ValueGeneratedOnAdd();

        builder.Property(e => e.FechaCorte).HasColumnName("FechaCorte").HasColumnType("date");
        builder.Property(e => e.NombreArchivo).HasColumnName("NombreArchivo").HasMaxLength(520);
        builder.Property(e => e.HashArchivo).HasColumnName("HashArchivo").HasMaxLength(64).IsUnicode(false);
        builder.Property(e => e.ImportadoPor).HasColumnName("ImportadoPor").HasMaxLength(200);
        builder.Property(e => e.Estado).HasColumnName("Estado").HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.ImportadoEl).HasColumnName("ImportadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => new { e.FechaCorte, e.Estado })
            .HasDatabaseName("IX_StgLote_FechaCorte_Estado");
    }
}
