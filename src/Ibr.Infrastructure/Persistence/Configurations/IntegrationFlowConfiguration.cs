using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationFlowConfiguration : IEntityTypeConfiguration<IntegrationFlow>
{
    public void Configure(EntityTypeBuilder<IntegrationFlow> builder)
    {
        builder.ToTable("IntegrationFlows", table =>
        {
            table.HasCheckConstraint(
                "CK_IntegrationFlows_FailurePolicy",
                InClause("FailurePolicy", IntegrationFlowFailurePolicy.All));
            table.HasCheckConstraint(
                "CK_IntegrationFlows_ContinuationCondition",
                InClause("DefaultContinuationCondition", IntegrationFlowContinuationCondition.All));
            table.HasCheckConstraint(
                "CK_IntegrationFlows_RecoveryPolicy",
                InClause("RecoveryPolicy", IntegrationRecoveryPolicy.All));
            table.HasCheckConstraint("CK_IntegrationFlows_MaxRetries", "[MaxRetries] >= 0");
            table.HasCheckConstraint("CK_IntegrationFlows_RetryDelay", "[RetryDelaySeconds] >= 0");
            table.HasCheckConstraint(
                "CK_IntegrationFlows_Timeout",
                "[TimeoutSeconds] IS NULL OR [TimeoutSeconds] > 0");
        });

        builder.HasKey(flow => flow.FlowId).HasName("PK_IntegrationFlows");
        builder.Property(flow => flow.FlowId).HasColumnName("FlowID");
        builder.Property(flow => flow.Name).HasMaxLength(150);
        builder.Property(flow => flow.Description).HasMaxLength(500);
        builder.Property(flow => flow.IsEnabled).HasDefaultValue(true);
        builder.Property(flow => flow.AutoRunEnabled).HasDefaultValue(false);
        builder.Property(flow => flow.AllowManualRun).HasDefaultValue(true);
        builder.Property(flow => flow.CronExpression).HasMaxLength(50);
        builder.Property(flow => flow.TimeZoneId).HasMaxLength(50).HasDefaultValue("America/Lima");
        builder.Property(flow => flow.RecoveryPolicy).HasMaxLength(20).HasDefaultValue(IntegrationRecoveryPolicy.Latest);
        builder.Property(flow => flow.FailurePolicy).HasMaxLength(20).HasDefaultValue(IntegrationFlowFailurePolicy.Stop);
        builder.Property(flow => flow.DefaultContinuationCondition).HasMaxLength(30)
            .HasDefaultValue(IntegrationFlowContinuationCondition.SuccessOnly);
        builder.Property(flow => flow.MaxRetries).HasDefaultValue(0);
        builder.Property(flow => flow.RetryDelaySeconds).HasDefaultValue(0);
        builder.Property(flow => flow.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(flow => flow.Name)
            .HasDatabaseName("UQ_IntegrationFlows_Name")
            .IsUnique();

        builder.HasMany(flow => flow.Steps)
            .WithOne(step => step.Flow)
            .HasForeignKey(step => step.FlowId)
            .HasConstraintName("FK_IntegrationFlowSteps_Flows")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(flow => flow.Runs)
            .WithOne(run => run.Flow)
            .HasForeignKey(run => run.FlowId)
            .HasConstraintName("FK_IntegrationFlowRuns_Flows")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }

    private static string InClause(string column, IReadOnlyList<string> values) =>
        $"{column} IN ({string.Join(",", values.Select(value => $"'{value}'"))})";
}
