using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class SyncBukLogConfiguration : IEntityTypeConfiguration<SyncBukLog>
{
    public void Configure(EntityTypeBuilder<SyncBukLog> builder)
    {
        builder.ToTable("SyncBukLog", table =>
            table.HasCheckConstraint(
                "CK_SyncBukLog_Status",
                $"Status IN ({string.Join(", ", SyncBukStatus.All.Select(status => $"'{status}'"))})"));

        builder.HasKey(log => log.SyncBukLogId).HasName("PK_SyncBukLog");
        builder.Property(log => log.SyncBukLogId).HasColumnName("SyncBukLogID");
        builder.Property(log => log.ConnectionId).HasColumnName("ConnectionID");
        builder.Property(log => log.StartedAt).HasColumnType("datetime2(0)");
        builder.Property(log => log.FinishedAt).HasColumnType("datetime2(0)");
        builder.Property(log => log.Status).HasMaxLength(20).IsUnicode(false);
        builder.Property(log => log.EmployeesRead).HasDefaultValue(0);
        builder.Property(log => log.EmployeesCreated).HasDefaultValue(0);
        builder.Property(log => log.EmployeesUpdated).HasDefaultValue(0);
        builder.Property(log => log.UsersCreated).HasDefaultValue(0);
        builder.Property(log => log.MissingPending).HasDefaultValue(0);
        builder.Property(log => log.Deactivated).HasDefaultValue(0);
        builder.Property(log => log.PersonReconciled).HasDefaultValue(0);
        builder.Property(log => log.BossUnresolved).HasDefaultValue(0);
        builder.Property(log => log.Alerts).HasDefaultValue(0);
        // Sin HasColumnType: en SQL Server es nvarchar(max) y en SQLite TEXT.
        builder.Property(log => log.Detail);

        // Consulta habitual: las últimas corridas, la más reciente primero.
        builder.HasIndex(log => log.StartedAt)
            .HasDatabaseName("IX_SyncBukLog_StartedAt")
            .IsDescending();
    }
}
