using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationFlowStepConfiguration : IEntityTypeConfiguration<IntegrationFlowStep>
{
    public void Configure(EntityTypeBuilder<IntegrationFlowStep> builder)
    {
        builder.ToTable("IntegrationFlowSteps", table =>
        {
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_ContinuationCondition",
                "[ContinuationCondition] IS NULL OR " + InClause("ContinuationCondition", IntegrationFlowContinuationCondition.All));
            table.HasCheckConstraint("CK_IntegrationFlowSteps_StepOrder", "[StepOrder] > 0");
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_MaxRetries",
                "[MaxRetries] IS NULL OR [MaxRetries] >= 0");
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_RetryDelay",
                "[RetryDelaySeconds] IS NULL OR [RetryDelaySeconds] >= 0");
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_Timeout",
                "[TimeoutSeconds] IS NULL OR [TimeoutSeconds] > 0");
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_NoSelfDependency",
                "[DependsOnStepID] IS NULL OR [DependsOnStepID] <> [FlowStepID]");
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_DependsOnFlow",
                "[DependsOnFlowID] IS NULL OR [DependsOnFlowID] = [FlowID]");
            table.HasCheckConstraint(
                "CK_IntegrationFlowSteps_DependsOnPair",
                "([DependsOnStepID] IS NULL AND [DependsOnFlowID] IS NULL) "
                + "OR ([DependsOnStepID] IS NOT NULL AND [DependsOnFlowID] IS NOT NULL)");
        });

        builder.HasKey(step => step.FlowStepId).HasName("PK_IntegrationFlowSteps");
        builder.Property(step => step.FlowStepId).HasColumnName("FlowStepID");
        builder.Property(step => step.FlowId).HasColumnName("FlowID");
        builder.Property(step => step.EndpointId).HasColumnName("EndpointID");
        builder.Property(step => step.DependsOnStepId).HasColumnName("DependsOnStepID");
        builder.Property(step => step.DependsOnFlowId).HasColumnName("DependsOnFlowID");
        builder.Property(step => step.IsEnabled).HasDefaultValue(true);
        builder.Property(step => step.ContinuationCondition).HasMaxLength(30);
        builder.Property(step => step.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(step => new { step.FlowId, step.StepOrder })
            .HasDatabaseName("UQ_IntegrationFlowSteps_Flow_Order")
            .IsUnique();

        builder.HasIndex(step => new { step.FlowId, step.EndpointId })
            .HasDatabaseName("UQ_IntegrationFlowSteps_Flow_Endpoint")
            .IsUnique();

        builder.HasIndex(step => new { step.DependsOnFlowId, step.DependsOnStepId })
            .HasDatabaseName("IX_IntegrationFlowSteps_DependsOn");

        builder.HasOne(step => step.Endpoint)
            .WithMany()
            .HasForeignKey(step => step.EndpointId)
            .HasConstraintName("FK_IntegrationFlowSteps_Endpoints")
            .OnDelete(DeleteBehavior.ClientSetNull);

        // FK compuesta: la dependencia debe pertenecer al mismo flujo. DependsOnFlowID es el ancla
        // nullable que hace opcional la relación y garantiza el mismo FlowID.
        builder.HasOne(step => step.DependsOnStep)
            .WithMany(step => step.DependentSteps)
            .HasForeignKey(step => new { step.DependsOnFlowId, step.DependsOnStepId })
            .HasPrincipalKey(step => new { step.FlowId, step.FlowStepId })
            .HasConstraintName("FK_IntegrationFlowSteps_DependsOn")
            .OnDelete(DeleteBehavior.NoAction);
    }

    private static string InClause(string column, IReadOnlyList<string> values) =>
        $"{column} IN ({string.Join(",", values.Select(value => $"'{value}'"))})";
}
