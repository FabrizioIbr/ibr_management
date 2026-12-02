using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationEndpointConfiguration : IEntityTypeConfiguration<IntegrationEndpoint>
{
    public void Configure(EntityTypeBuilder<IntegrationEndpoint> builder)
    {
        builder.ToTable("IntegrationEndpoints");
        builder.HasKey(endpoint => endpoint.EndpointId).HasName("PK_IntegrationEndpoints");
        builder.Property(endpoint => endpoint.EndpointId).HasColumnName("EndpointID");
        builder.Property(endpoint => endpoint.ConnectionId).HasColumnName("ConnectionID");
        builder.Property(endpoint => endpoint.Code).HasMaxLength(50);
        builder.Property(endpoint => endpoint.Path).HasMaxLength(200);
        builder.Property(endpoint => endpoint.CronExpression).HasMaxLength(50);
        builder.Property(endpoint => endpoint.TimeZoneId).HasMaxLength(50).HasDefaultValue("America/Lima");
        builder.Property(endpoint => endpoint.IsEnabled).HasDefaultValue(true);
        builder.Property(endpoint => endpoint.AutoRunEnabled).HasDefaultValue(true);
        builder.Property(endpoint => endpoint.AllowManualRun).HasDefaultValue(true);
        builder.Property(endpoint => endpoint.RecoveryPolicy).HasMaxLength(20).HasDefaultValue(IntegrationRecoveryPolicy.Latest);
        builder.Property(endpoint => endpoint.PageSize).HasDefaultValue(100);
        builder.Property(endpoint => endpoint.Category).HasMaxLength(40).HasDefaultValue(IntegrationEndpointCategory.ExternalIntegration);
        builder.Property(endpoint => endpoint.DisplayOrder).HasDefaultValue(100);
        builder.Property(endpoint => endpoint.DisplayName).HasMaxLength(150);
        builder.Property(endpoint => endpoint.Description).HasMaxLength(500);
        builder.Property(endpoint => endpoint.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(endpoint => new { endpoint.ConnectionId, endpoint.Code })
            .HasDatabaseName("UQ_IntegrationEndpoints_ConnCode")
            .IsUnique();

        builder.HasOne(endpoint => endpoint.Connection)
            .WithMany(connection => connection.Endpoints)
            .HasForeignKey(endpoint => endpoint.ConnectionId)
            .HasConstraintName("FK_IntegrationEndpoints_Connections")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
