using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IndicatorSnapshotConfiguration : IEntityTypeConfiguration<IndicatorSnapshot>
{
    public void Configure(EntityTypeBuilder<IndicatorSnapshot> builder)
    {
        builder.ToTable("Indicadores_Snapshot_Mensual");
        builder.HasKey(snapshot => snapshot.SnapshotId).HasName("PK_Indicadores_Snapshot");
        builder.Property(snapshot => snapshot.SnapshotId).HasColumnName("SnapshotID").ValueGeneratedOnAdd();
        builder.Property(snapshot => snapshot.Anio).HasColumnType("smallint");
        builder.Property(snapshot => snapshot.Mes).HasColumnType("tinyint");
        builder.Property(snapshot => snapshot.CicloHito).HasMaxLength(20).IsUnicode(false).HasDefaultValue("operativo");
        builder.Property(snapshot => snapshot.VersionCalculo).HasDefaultValue((short)1);
        builder.Property(snapshot => snapshot.CapturaVersion).HasDefaultValue((short)1);
        builder.Property(snapshot => snapshot.EsProvisional).HasDefaultValue(false);
        builder.Property(snapshot => snapshot.FechaReferencia).HasColumnType("date");
        builder.Property(snapshot => snapshot.FechaFotografia).HasColumnType("date");
        builder.Property(snapshot => snapshot.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(snapshot => snapshot.AreaId).HasColumnName("AreaID");
        builder.Property(snapshot => snapshot.CargoId).HasColumnName("CargoID");
        builder.Property(snapshot => snapshot.BossEmployeeId).HasColumnName("BossEmployeeID");

        builder.Property(snapshot => snapshot.DiasNecesarios).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasNecesariosVencidos).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasNecesariosPorVencer).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasNecesariosTransicion).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasNecesariosOperativoCarry).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasCubiertosVencidos).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasCubiertosPorVencer).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasNecesariosDevengo).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasSaldoRiesgo).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasSaldoDevengo).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasPlanificados).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasRegistrados).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasEjecutados).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasPlanificadosTotal).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasRegistradosTotal).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasEjecutadosTotal).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasCortadosPorVencimiento).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasRegistradosSinPlan).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasSinVencimiento).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.SaldoDisponible).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.PoliticaVencidos).HasMaxLength(1).IsUnicode(false);
        builder.Property(snapshot => snapshot.DiasExcluidosPolitica).HasColumnType("decimal(12,4)");
        builder.Property(snapshot => snapshot.DiasTruncosExcluidos).HasColumnType("decimal(12,4)");

        builder.Property(snapshot => snapshot.OrigenCalculo).HasMaxLength(20).IsUnicode(false).HasDefaultValue("cron");

        builder.HasIndex(snapshot => new { snapshot.Anio, snapshot.Mes, snapshot.EmployeeId, snapshot.CicloHito, snapshot.VersionCalculo, snapshot.FechaFotografia, snapshot.CapturaVersion })
            .IsUnique()
            .HasDatabaseName("UX_Indicadores_Ciclo_Empleado");

        builder.HasIndex(snapshot => new { snapshot.EmployeeId, snapshot.Anio, snapshot.Mes })
            .HasDatabaseName("IX_Indicadores_Empleado");

        builder.HasOne(snapshot => snapshot.Employee)
            .WithMany()
            .HasForeignKey(snapshot => snapshot.EmployeeId)
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
