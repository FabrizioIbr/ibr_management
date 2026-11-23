using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class ImpersonationLogConfiguration : IEntityTypeConfiguration<ImpersonationLog>
{
    public void Configure(EntityTypeBuilder<ImpersonationLog> builder)
    {
        builder.ToTable("Log_Impersonation");
        builder.HasKey(log => log.ImpersonationId).HasName("PK_Log_Impersonation");
        builder.Property(log => log.ImpersonationId).HasColumnName("ImpersonationID");
        builder.Property(log => log.AdminUserId).HasColumnName("AdminUserID");
        builder.Property(log => log.ImpersonatedEmployeeId).HasColumnName("ImpersonatedEmployeeID");
        builder.Property(log => log.ResolvedAppUserId).HasColumnName("ResolvedAppUserID");
        builder.Property(log => log.ResolvedEmployeeId).HasColumnName("ResolvedEmployeeID");
        builder.Property(log => log.ResolutionMode).HasColumnName("ResolutionMode").HasMaxLength(20).IsUnicode(false);
        builder.Property(log => log.Ip).HasColumnName("Ip").HasMaxLength(45).IsUnicode(false);
        builder.Property(log => log.StartedAt).HasColumnName("StartedAt");
        builder.Property(log => log.EndedAt).HasColumnName("EndedAt");
        builder.Property(log => log.Renewals).HasColumnName("Renewals").HasDefaultValue(0);
        builder.Property(log => log.CloseReason).HasColumnName("CloseReason").HasMaxLength(20).IsUnicode(false);

        builder.HasIndex(log => new { log.AdminUserId, log.StartedAt })
            .HasDatabaseName("IX_Log_Impersonation_Admin");
    }
}
