using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationFlowRunConfiguration : IEntityTypeConfiguration<IntegrationFlowRun>
{
    public void Configure(EntityTypeBuilder<IntegrationFlowRun> builder)
    {
        builder.ToTable("IntegrationFlowRuns", table =>
        {
            table.HasCheckConstraint("CK_IntegrationFlowRuns_Trigger", InClause("TriggerType", IntegrationTrigger.All));
            table.HasCheckConstraint("CK_IntegrationFlowRuns_Status", InClause("Status", IntegrationFlowRunStatus.All));
        });

        builder.HasKey(run => run.FlowRunId).HasName("PK_IntegrationFlowRuns");
        builder.Property(run => run.FlowRunId).HasColumnName("FlowRunID");
        builder.Property(run => run.FlowId).HasColumnName("FlowID");
        builder.Property(run => run.FlowName).HasMaxLength(150);
        builder.Property(run => run.TriggerType).HasMaxLength(10);
        builder.Property(run => run.TriggeredByUserId).HasColumnName("TriggeredByUserID");
        builder.Property(run => run.Status).HasMaxLength(15);
        builder.Property(run => run.StartedAt).HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(run => run.TotalSteps).HasDefaultValue(0);
        builder.Property(run => run.SucceededSteps).HasDefaultValue(0);
        builder.Property(run => run.PartialSuccessSteps).HasDefaultValue(0);
        builder.Property(run => run.FailedSteps).HasDefaultValue(0);
        builder.Property(run => run.SkippedSteps).HasDefaultValue(0);
        builder.Property(run => run.ErrorMessage).HasMaxLength(1000);

        builder.HasIndex(run => new { run.FlowId, run.StartedAt })
            .HasDatabaseName("IX_IntegrationFlowRuns_Flow_StartedAt")
            .IsDescending(false, true);

        // Una sola ejecución Running por flujo: evita solapamientos entre instancias y ejecuciones manuales.
        builder.HasIndex(run => run.FlowId)
            .HasDatabaseName("UX_IntegrationFlowRuns_Running")
            .HasFilter("[Status] = 'Running'")
            .IsUnique();

        builder.HasOne(run => run.TriggeredByUser)
            .WithMany()
            .HasForeignKey(run => run.TriggeredByUserId)
            .HasConstraintName("FK_IntegrationFlowRuns_Users")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasMany(run => run.Steps)
            .WithOne(step => step.FlowRun)
            .HasForeignKey(step => step.FlowRunId)
            .HasConstraintName("FK_IntegrationFlowRunSteps_Runs")
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static string InClause(string column, IReadOnlyList<string> values) =>
        $"{column} IN ({string.Join(",", values.Select(value => $"'{value}'"))})";
}
