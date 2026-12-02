using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IntegrationRunConfiguration : IEntityTypeConfiguration<IntegrationRun>
{
    public void Configure(EntityTypeBuilder<IntegrationRun> builder)
    {
        // Los CHECK se arman desde las constantes del dominio para que la BD y el código no se desincronicen.
        builder.ToTable("IntegrationRuns", table =>
        {
            table.HasCheckConstraint("CK_IntegrationRuns_Trigger", InClause("TriggerType", IntegrationTrigger.All));
            table.HasCheckConstraint("CK_IntegrationRuns_Status", InClause("Status", IntegrationRunStatus.All));
        });

        builder.HasKey(run => run.RunId).HasName("PK_IntegrationRuns");
        builder.Property(run => run.RunId).HasColumnName("RunID");
        builder.Property(run => run.EndpointId).HasColumnName("EndpointID");
        builder.Property(run => run.TriggeredByUserId).HasColumnName("TriggeredByUserID");
        builder.Property(run => run.TriggerType).HasMaxLength(10);
        builder.Property(run => run.Status).HasMaxLength(15);
        builder.Property(run => run.StartedAt).HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(run => run.Fetched).HasDefaultValue(0);
        builder.Property(run => run.Inserted).HasDefaultValue(0);
        builder.Property(run => run.Updated).HasDefaultValue(0);
        builder.Property(run => run.Unchanged).HasDefaultValue(0);
        builder.Property(run => run.Missing).HasDefaultValue(0);
        builder.Property(run => run.Failed).HasDefaultValue(0);
        builder.Property(run => run.ErrorMessage).HasMaxLength(1000);

        // Consulta habitual: las últimas ejecuciones de un endpoint.
        builder.HasIndex(run => new { run.EndpointId, run.StartedAt })
            .HasDatabaseName("IX_IntegrationRuns_Endpoint_StartedAt")
            .IsDescending(false, true);

        // Una sola corrida Running por endpoint. En SQL Server es un índice único filtrado
        // (ver migración 80); en SQLite el filtro también se aplica.
        builder.HasIndex(run => run.EndpointId)
            .HasDatabaseName("UX_IntegrationRuns_Running")
            .HasFilter("[Status] = 'Running'")
            .IsUnique();

        builder.HasOne(run => run.Endpoint)
            .WithMany(endpoint => endpoint.Runs)
            .HasForeignKey(run => run.EndpointId)
            .HasConstraintName("FK_IntegrationRuns_Endpoints")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(run => run.TriggeredByUser)
            .WithMany()
            .HasForeignKey(run => run.TriggeredByUserId)
            .HasConstraintName("FK_IntegrationRuns_Users")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }

    private static string InClause(string column, IReadOnlyList<string> values) =>
        $"{column} IN ({string.Join(",", values.Select(value => $"'{value}'"))})";
}
