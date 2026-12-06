using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationFlowRunStepConfiguration : IEntityTypeConfiguration<IntegrationFlowRunStep>
{
    public void Configure(EntityTypeBuilder<IntegrationFlowRunStep> builder)
    {
        builder.ToTable("IntegrationFlowRunSteps", table =>
        {
            table.HasCheckConstraint(
                "CK_IntegrationFlowRunSteps_Status",
                InClause("Status", IntegrationFlowStepRunStatus.All));
            table.HasCheckConstraint("CK_IntegrationFlowRunSteps_StepOrder", "[StepOrder] > 0");
            table.HasCheckConstraint("CK_IntegrationFlowRunSteps_Attempt", "[Attempt] >= 1");
        });

        builder.HasKey(step => step.FlowRunStepId).HasName("PK_IntegrationFlowRunSteps");
        builder.Property(step => step.FlowRunStepId).HasColumnName("FlowRunStepID");
        builder.Property(step => step.FlowRunId).HasColumnName("FlowRunID");
        builder.Property(step => step.FlowStepId).HasColumnName("FlowStepID");
        builder.Property(step => step.EndpointId).HasColumnName("EndpointID");
        builder.Property(step => step.StepOrder);
        builder.Property(step => step.EndpointCode).HasMaxLength(50);
        builder.Property(step => step.EndpointDisplayName).HasMaxLength(150);
        builder.Property(step => step.Attempt).HasDefaultValue(1);
        builder.Property(step => step.Status).HasMaxLength(20).HasDefaultValue(IntegrationFlowStepRunStatus.Pending);
        builder.Property(step => step.IntegrationRunId).HasColumnName("IntegrationRunID");
        builder.Property(step => step.ErrorMessage).HasMaxLength(1000);

        builder.HasIndex(step => new { step.FlowRunId, step.StepOrder, step.Attempt })
            .HasDatabaseName("UQ_IntegrationFlowRunSteps_Run_Order_Attempt")
            .IsUnique();

        builder.HasOne(step => step.FlowStep)
            .WithMany(flowStep => flowStep.RunSteps)
            .HasForeignKey(step => step.FlowStepId)
            .HasConstraintName("FK_IntegrationFlowRunSteps_FlowSteps")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(step => step.Endpoint)
            .WithMany()
            .HasForeignKey(step => step.EndpointId)
            .HasConstraintName("FK_IntegrationFlowRunSteps_Endpoints")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(step => step.IntegrationRun)
            .WithMany()
            .HasForeignKey(step => step.IntegrationRunId)
            .HasConstraintName("FK_IntegrationFlowRunSteps_IntegrationRuns")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }

    private static string InClause(string column, IReadOnlyList<string> values) =>
        $"{column} IN ({string.Join(",", values.Select(value => $"'{value}'"))})";
}
