using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class VacationConsolidationTrackingConfiguration : IEntityTypeConfiguration<VacationConsolidationTracking>
{
    public void Configure(EntityTypeBuilder<VacationConsolidationTracking> builder)
    {
        builder.ToTable("Vacaciones_Consolidacion_Seguimiento", table =>
        {
            table.HasCheckConstraint("CK_VacConsolidacionSeguimiento_Estado",
                $"[Estado] IN ({string.Join(",", VacationConsolidationTrackingStatus.All.Select(value => $"'{value}'"))})");
            table.HasCheckConstraint("CK_VacConsolidacionSeguimiento_Intentos", "[NumeroIntentos] >= 0");
        });
        builder.HasKey(row => row.Id).HasName("PK_Vacaciones_Consolidacion_Seguimiento");
        builder.Property(row => row.Id).HasColumnName("SeguimientoID").ValueGeneratedOnAdd();
        builder.Property(row => row.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(row => row.VinculoLaboralId).HasColumnName("VinculoLaboralId").HasMaxLength(80).IsRequired();
        builder.Property(row => row.EarningPeriodId).HasColumnName("EarningPeriodId").HasMaxLength(40).IsRequired();
        builder.Property(row => row.AnniversaryDate).HasColumnName("FechaAniversario").HasColumnType("date");
        builder.Property(row => row.Status).HasColumnName("Estado").HasMaxLength(30).IsRequired();
        builder.Property(row => row.LastAttemptAt).HasColumnName("UltimoIntentoEl").HasColumnType("datetime2");
        builder.Property(row => row.NextCheckAt).HasColumnName("ProximaConsultaEl").HasColumnType("datetime2");
        builder.Property(row => row.AttemptCount).HasColumnName("NumeroIntentos").HasDefaultValue(0);
        builder.Property(row => row.ClosureId).HasColumnName("CierreID");
        builder.Property(row => row.ConsolidatedAt).HasColumnName("ConsolidadoEl").HasColumnType("date");
        builder.Property(row => row.ConvalidationDueDate).HasColumnName("ConvalidacionPrevistaEl").HasColumnType("date");
        builder.Property(row => row.ValidatedAt).HasColumnName("ConvalidadoEl").HasColumnType("date");
        builder.Property(row => row.AcceptedEvidenceId).HasColumnName("EvidenciaAceptadaID");
        builder.Property(row => row.LastEvaluatedEvidenceId).HasColumnName("UltimaEvidenciaEvaluadaID");
        builder.Property(row => row.CreatedAt).HasColumnName("CreadoEl").HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(row => row.UpdatedAt).HasColumnName("ActualizadoEl").HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(row => row.RowVersion).HasColumnName("VersionFila").IsRequired(false);
        builder.HasIndex(row => new { row.EmployeeId, row.VinculoLaboralId, row.EarningPeriodId })
            .IsUnique().HasDatabaseName("UX_VacConsolidacionSeguimiento_Identidad");
        builder.HasIndex(row => new { row.Status, row.NextCheckAt })
            .HasDatabaseName("IX_VacConsolidacionSeguimiento_ProximaConsulta");
        builder.HasOne<Employee>().WithMany().HasForeignKey(row => row.EmployeeId)
            .HasConstraintName("FK_VacConsolidacionSeguimiento_Empleado").OnDelete(DeleteBehavior.ClientSetNull);
        builder.HasOne<VacationClosure>().WithMany().HasForeignKey(row => row.ClosureId)
            .HasConstraintName("FK_VacConsolidacionSeguimiento_Cierre").OnDelete(DeleteBehavior.ClientSetNull);
        builder.HasOne<VacationConsolidationEvidence>().WithMany().HasForeignKey(row => row.AcceptedEvidenceId)
            .HasConstraintName("FK_VacConsolidacionSeguimiento_EvidenciaAceptada").OnDelete(DeleteBehavior.ClientSetNull);
        builder.HasOne<VacationConsolidationEvidence>().WithMany().HasForeignKey(row => row.LastEvaluatedEvidenceId)
            .HasConstraintName("FK_VacConsolidacionSeguimiento_UltimaEvidencia").OnDelete(DeleteBehavior.ClientSetNull);
    }
}
