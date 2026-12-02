using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class MpavPeriodConfiguration : IEntityTypeConfiguration<MpavPeriod>
{
    public void Configure(EntityTypeBuilder<MpavPeriod> builder)
    {
        builder.ToTable("MPAV_Periodos");
        builder.HasKey(period => period.Id).HasName("PK_MPAV_Periodos");
        builder.Property(period => period.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(period => period.PeriodLabel).HasMaxLength(50).IsUnicode(false);
        builder.Property(period => period.Mode).HasMaxLength(30).IsUnicode(false).HasDefaultValue("FRACCIONAMIENTO");
        builder.Property(period => period.PeriodStartDate).HasColumnType("date");
        builder.Property(period => period.MaxGoceDate).HasColumnType("date");
        builder.Property(period => period.Version);
        builder.Property(period => period.RowVersion).IsRowVersion();
        builder.Property(period => period.SnapshotC4Hash).HasMaxLength(64).IsUnicode(false);
        builder.Property(period => period.SnapshotC4CalculatedAt).HasColumnType("datetime2");
        builder.Property(period => period.CreatedAt).HasDefaultValueSql("(getdate())");
        builder.Property(period => period.UpdatedAt).HasDefaultValueSql("(getdate())");

        builder.HasIndex(period => new { period.EmployeeId, period.PeriodLabel })
            .IsUnique()
            .HasDatabaseName("UX_MPAV_Periodos_Empleado_Periodo");

        builder.HasOne<Employee>()
            .WithMany()
            .HasForeignKey(period => period.EmployeeId)
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}

public class MpavBlockConfiguration : IEntityTypeConfiguration<MpavBlock>
{
    public void Configure(EntityTypeBuilder<MpavBlock> builder)
    {
        builder.ToTable("MPAV_Bloques");
        builder.HasKey(block => block.Id).HasName("PK_MPAV_Bloques");
        builder.Property(block => block.State).HasMaxLength(30).IsUnicode(false).HasDefaultValue("PLANNED");
        builder.Property(block => block.StartDate).HasColumnType("date");
        builder.Property(block => block.EndDate).HasColumnType("date");
        builder.Property(block => block.CancelReason).HasMaxLength(300);
        builder.Property(block => block.CreatedAt).HasDefaultValueSql("(getdate())");
        builder.Property(block => block.UpdatedAt).HasDefaultValueSql("(getdate())");

        // Solo la secuencia viva es única; cancelados/rechazados conservan su orden histórico.
        builder.HasIndex(block => new { block.PeriodId, block.Order })
            .IsUnique()
            .HasFilter("State <> 'CANCELLED' AND State <> 'REJECTED'")
            .HasDatabaseName("UX_MPAV_Bloques_Vivos_Orden");

        builder.HasOne(block => block.Period)
            .WithMany(period => period.Blocks)
            .HasForeignKey(block => block.PeriodId)
            .HasConstraintName("FK_MPAV_Bloques_Periodos")
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class MpavConfigConfiguration : IEntityTypeConfiguration<MpavConfig>
{
    public void Configure(EntityTypeBuilder<MpavConfig> builder)
    {
        builder.ToTable("MPAV_Config");
        builder.HasKey(config => config.Id).HasName("PK_MPAV_Config");
        builder.Property(config => config.Id).ValueGeneratedNever();
        builder.Property(config => config.BloqueA).HasDefaultValue(7);
        builder.Property(config => config.BloqueB).HasDefaultValue(8);
        builder.Property(config => config.UmbralLibre).HasDefaultValue(15);
        builder.Property(config => config.UmbralFlex).HasDefaultValue(10);
        builder.Property(config => config.MesesUrgAlta).HasDefaultValue(3);
        builder.Property(config => config.MesesUrgMedia).HasDefaultValue(6);
        builder.Property(config => config.MaxAdelanto).HasDefaultValue(0);
        builder.Property(config => config.PermiteAdelanto).HasDefaultValue(true);
        builder.Property(config => config.PermiteCancelarObligatorio).HasDefaultValue(false);
        builder.Property(config => config.PermiteCancelarAprobado).HasDefaultValue(true);
        builder.Property(config => config.UpdatedAt).HasDefaultValueSql("(getdate())");
    }
}

public class MpavAuditConfiguration : IEntityTypeConfiguration<MpavAudit>
{
    public void Configure(EntityTypeBuilder<MpavAudit> builder)
    {
        builder.ToTable("MPAV_Auditoria");
        builder.HasKey(audit => audit.Id).HasName("PK_MPAV_Auditoria");
        builder.Property(audit => audit.Id).ValueGeneratedOnAdd();
        builder.Property(audit => audit.Action).HasMaxLength(40).IsUnicode(false);
        builder.Property(audit => audit.Reason).HasMaxLength(500);
        builder.Property(audit => audit.Actor).HasMaxLength(150).IsUnicode(false);
        builder.Property(audit => audit.BeforeJson).HasColumnName("BeforeJSON");
        builder.Property(audit => audit.AfterJson).HasColumnName("AfterJSON");
        builder.Property(audit => audit.CreatedAt).HasDefaultValueSql("(getutcdate())");

        builder.HasIndex(audit => new { audit.PeriodId, audit.CreatedAt })
            .HasDatabaseName("IX_MPAV_Auditoria_Periodo_Fecha");
    }
}
