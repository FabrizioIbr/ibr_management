using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class VacationConsolidationEvidenceConfiguration : IEntityTypeConfiguration<VacationConsolidationEvidence>
{
    public void Configure(EntityTypeBuilder<VacationConsolidationEvidence> builder)
    {
        builder.ToTable("Vacaciones_Consolidacion_Evidencia", table =>
        {
            table.HasCheckConstraint("CK_VacConsolidacionEvidencia_Resultado",
                $"[ResultadoConsulta] IN ({string.Join(",", VacationConsolidationEvidenceResult.All.Select(value => $"'{value}'"))})");
            table.HasCheckConstraint("CK_VacConsolidacionEvidencia_Evaluacion",
                $"[Evaluacion] IN ({string.Join(",", VacationConsolidationEvidenceEvaluation.All.Select(value => $"'{value}'"))})");
        });
        builder.HasKey(row => row.Id).HasName("PK_Vacaciones_Consolidacion_Evidencia");
        builder.Property(row => row.Id).HasColumnName("EvidenciaID").ValueGeneratedOnAdd();
        builder.Property(row => row.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(row => row.VinculoLaboralId).HasColumnName("VinculoLaboralId").HasMaxLength(80).IsRequired();
        builder.Property(row => row.EarningPeriodId).HasColumnName("EarningPeriodId").HasMaxLength(40).IsRequired();
        builder.Property(row => row.IntegrationRunId).HasColumnName("IntegrationRunID");
        builder.Property(row => row.QueriedAt).HasColumnName("ConsultadoEl").HasColumnType("datetime2");
        builder.Property(row => row.QueryResult).HasColumnName("ResultadoConsulta").HasMaxLength(30).IsRequired();
        builder.Property(row => row.IsComplete).HasColumnName("RespuestaCompleta");
        // Sin tipo explícito: SQL Server lo mapea a nvarchar(max) y SQLite a TEXT.
        builder.Property(row => row.NormalizedEvidenceJson).HasColumnName("EvidenciaNormalizadaJson");
        builder.Property(row => row.EffectiveDaysObserved).HasColumnName("DiasEfectivosObservados").HasColumnType("decimal(12,4)");
        builder.Property(row => row.Fingerprint).HasColumnName("HuellaSha256").HasMaxLength(64);
        builder.Property(row => row.Evaluation).HasColumnName("Evaluacion").HasMaxLength(20).IsRequired();
        builder.Property(row => row.Detail).HasColumnName("Detalle").HasMaxLength(1000);
        builder.Property(row => row.TrackingId).HasColumnName("SeguimientoID");
        builder.HasIndex(row => new { row.EmployeeId, row.VinculoLaboralId, row.EarningPeriodId, row.QueriedAt })
            .HasDatabaseName("IX_VacConsolidacionEvidencia_Periodo_Consultado");
        builder.HasIndex(row => row.IntegrationRunId).HasDatabaseName("IX_VacConsolidacionEvidencia_IntegrationRun");
        builder.HasOne<Employee>().WithMany().HasForeignKey(row => row.EmployeeId)
            .HasConstraintName("FK_VacConsolidacionEvidencia_Empleado").OnDelete(DeleteBehavior.ClientSetNull);
        builder.HasOne<IntegrationRun>().WithMany().HasForeignKey(row => row.IntegrationRunId)
            .HasConstraintName("FK_VacConsolidacionEvidencia_IntegrationRun").OnDelete(DeleteBehavior.ClientSetNull);
        builder.HasOne<VacationConsolidationTracking>().WithMany().HasForeignKey(row => row.TrackingId)
            .HasConstraintName("FK_VacConsolidacionEvidencia_Seguimiento").OnDelete(DeleteBehavior.ClientSetNull);
    }
}
