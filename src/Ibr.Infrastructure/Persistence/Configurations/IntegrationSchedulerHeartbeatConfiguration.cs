using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationSchedulerHeartbeatConfiguration : IEntityTypeConfiguration<IntegrationSchedulerHeartbeat>
{
    public void Configure(EntityTypeBuilder<IntegrationSchedulerHeartbeat> builder)
    {
        builder.ToTable("IntegrationSchedulerHeartbeat");
        builder.HasKey(heartbeat => heartbeat.Id).HasName("PK_IntegrationSchedulerHeartbeat");
        builder.Property(heartbeat => heartbeat.Id).ValueGeneratedNever();
        builder.Property(heartbeat => heartbeat.InstanceId).HasMaxLength(150);
    }
}
