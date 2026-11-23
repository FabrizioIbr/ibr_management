using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationMasterSnapshotConfiguration : IEntityTypeConfiguration<VacationMasterSnapshot>
{
    public void Configure(EntityTypeBuilder<VacationMasterSnapshot> builder)
    {
        builder.ToTable("Vacaciones_MasterSnapshot");
        builder.HasKey(snapshot => snapshot.BatchId).HasName("PK_Vacaciones_MasterSnapshot");

        builder.Property(snapshot => snapshot.BatchId).HasColumnName("LoteID").ValueGeneratedOnAdd();
        builder.Property(snapshot => snapshot.CutoffDate).HasColumnName("FechaCorte").HasColumnType("datetime2");
        builder.Property(snapshot => snapshot.FileName).HasColumnName("NombreArchivo").HasMaxLength(260);
        builder.Property(snapshot => snapshot.ImportedAt).HasColumnName("ImportadoEl").HasColumnType("datetime2");
    }
}
