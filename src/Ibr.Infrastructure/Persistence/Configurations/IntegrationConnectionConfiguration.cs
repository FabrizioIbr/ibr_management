using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationConnectionConfiguration : IEntityTypeConfiguration<IntegrationConnection>
{
    public void Configure(EntityTypeBuilder<IntegrationConnection> builder)
    {
        builder.ToTable("IntegrationConnections", table =>
            table.HasCheckConstraint(
                "CK_IntegrationConnections_AuthType",
                $"AuthType IN ({string.Join(",", IntegrationAuthType.All.Select(value => $"'{value}'"))})"));
        builder.HasKey(connection => connection.ConnectionId).HasName("PK_IntegrationConnections");
        builder.Property(connection => connection.ConnectionId).HasColumnName("ConnectionID");
        builder.Property(connection => connection.ConnectionName).HasMaxLength(100);
        builder.Property(connection => connection.Provider).HasMaxLength(50);
        builder.Property(connection => connection.BaseUrl).HasMaxLength(300);
        builder.Property(connection => connection.AuthHeaderName).HasMaxLength(50);
        builder.Property(connection => connection.AuthType).HasMaxLength(30).HasDefaultValue(IntegrationAuthType.ApiKeyHeader);
        builder.Property(connection => connection.SecretKey).HasMaxLength(200);
        builder.Property(connection => connection.IsEnabled).HasDefaultValue(true);
        builder.Property(connection => connection.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(connection => connection.ConnectionName)
            .HasDatabaseName("UQ_IntegrationConnections_Name")
            .IsUnique();
    }
}
