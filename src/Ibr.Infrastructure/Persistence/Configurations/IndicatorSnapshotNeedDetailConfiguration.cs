using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class IndicatorSnapshotNeedDetailConfiguration : IEntityTypeConfiguration<IndicatorSnapshotNeedDetail>
{
    public void Configure(EntityTypeBuilder<IndicatorSnapshotNeedDetail> builder)
    {
        builder.ToTable("Indicadores_Ciclo_Necesidad_Detalle");
        builder.HasKey(x => x.DetailId);
        builder.Property(x => x.DetailId).HasColumnName("DetailID").ValueGeneratedOnAdd();
        builder.Property(x => x.SnapshotId).HasColumnName("SnapshotID");
        builder.Property(x => x.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(x => x.LedgerId).HasColumnName("LedgerID");
        builder.Property(x => x.Periodo).HasMaxLength(20).IsUnicode(false);
        builder.Property(x => x.VinculoLaboralId).HasMaxLength(80);
        builder.Property(x => x.EarningPeriodId).HasMaxLength(40);
        builder.Property(x => x.Bolsa).HasMaxLength(30).IsUnicode(false);
        builder.Property(x => x.FechaVencimiento).HasColumnType("date");
        builder.Property(x => x.Clasificacion).HasMaxLength(15).IsUnicode(false);
        builder.Property(x => x.DiasNecesarios).HasColumnType("decimal(12,4)");
        builder.Property(x => x.InicioHorizonte).HasColumnType("date");
        builder.Property(x => x.FinHorizonte).HasColumnType("date");
        builder.Property(x => x.NeedKey).HasMaxLength(64).IsUnicode(false);
        builder.HasIndex(x => new { x.SnapshotId, x.LedgerId, x.Clasificacion })
            .IsUnique().HasDatabaseName("UX_Indicadores_Necesidad_Snapshot_Ledger_Clase");
        builder.HasIndex(x => new { x.SnapshotId, x.NeedKey, x.Clasificacion })
            .IsUnique()
            .HasFilter("[NeedKey] IS NOT NULL")
            .HasDatabaseName("UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase");
        builder.HasIndex(x => x.NeedKey)
            .HasDatabaseName("IX_Indicadores_Necesidad_NeedKey");
        builder.HasOne<IndicatorSnapshot>().WithMany().HasForeignKey(x => x.SnapshotId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Indicadores_Necesidad_Snapshot");
        builder.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Indicadores_Necesidad_Empleado");
        builder.HasOne<VacationLedgerFinal>().WithMany().HasForeignKey(x => x.LedgerId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_Indicadores_Necesidad_Ledger");
    }
}
