using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationMovementConfiguration : IEntityTypeConfiguration<VacationMovement>
{
    public void Configure(EntityTypeBuilder<VacationMovement> builder)
    {
        builder.ToTable("Vacaciones_Movimientos");
        builder.HasKey(e => e.Id).HasName("PK_Vacaciones_Movimientos");
        builder.Property(e => e.Id).HasColumnName("MovimientoID").ValueGeneratedOnAdd();

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.Type).HasColumnName("TipoMovimiento").HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Bag).HasColumnName("Bolsa").HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.Date).HasColumnName("Fecha").HasColumnType("date");
        builder.Property(e => e.Days).HasColumnName("Dias").HasColumnType("decimal(10,2)");
        builder.Property(e => e.ReferenceType).HasColumnName("ReferenciaTipo").HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.ReferenceId).HasColumnName("ReferenciaID");
        builder.Property(e => e.Reason).HasColumnName("Motivo").HasMaxLength(500);
        builder.Property(e => e.State).HasColumnName("Estado").HasMaxLength(15).IsUnicode(false)
            .HasDefaultValue(VacationMovementState.Vigente);
        builder.Property(e => e.CreatedBy).HasColumnName("CreadoPor").HasMaxLength(150);
        builder.Property(e => e.CreatedAt).HasColumnName("CreadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(e => e.VoidedBy).HasColumnName("AnuladoPor").HasMaxLength(150);
        builder.Property(e => e.VoidedAt).HasColumnName("AnuladoEl").HasColumnType("datetime2");
        builder.Property(e => e.VoidReason).HasColumnName("MotivoAnulacion").HasMaxLength(500);
        builder.Property(e => e.EsAcumulada).HasColumnName("EsAcumulada").HasDefaultValue(false);
        builder.Property(e => e.PreviousMovementId).HasColumnName("MovimientoAnteriorID");

        builder.Property(e => e.VinculoLaboralId).HasColumnName("VinculoLaboralId").HasMaxLength(80);
        builder.Property(e => e.EarningPeriodId).HasColumnName("EarningPeriodId").HasMaxLength(40);
        builder.Property(e => e.PostingKey).HasColumnName("PostingKey").HasMaxLength(200);
        builder.Property(e => e.ReversalOfMovementId).HasColumnName("ReversalOfMovementId");
        builder.Property(e => e.SourceSystem).HasColumnName("SourceSystem").HasMaxLength(30).IsUnicode(false);
        builder.Property(e => e.SourceRecordKey).HasColumnName("SourceRecordKey").HasMaxLength(200);
        builder.Property(e => e.SourceHash).HasColumnName("SourceHash").HasMaxLength(64).IsUnicode(false);
        builder.Property(e => e.OpeningRunId).HasColumnName("OpeningRunId");
        builder.Property(e => e.Confidence).HasColumnName("Confianza").HasMaxLength(10);
        builder.Property(e => e.ReviewState).HasColumnName("EstadoRevision").HasMaxLength(30);

        builder.HasIndex(e => new { e.EmployeeId, e.Date }).HasDatabaseName("IX_Mov_Empleado_Fecha");
        builder.HasIndex(e => new { e.EmployeeId, e.Bag, e.Period })
            .HasDatabaseName("IX_Mov_Empleado_Bolsa_Periodo");
        builder.HasIndex(e => new { e.VinculoLaboralId, e.Period, e.Bag })
            .HasDatabaseName("IX_Mov_Vinculo_Periodo_Bolsa");
        builder.HasIndex(e => new { e.SourceSystem, e.SourceRecordKey })
            .HasDatabaseName("IX_Mov_Source");

        // Índice de consulta por referencia. La unicidad de hechos V2 la garantizan PostingKey y
        // la validación de un único Goce vigente; el original y su reverso comparten referencia.
        builder.HasIndex(e => new { e.ReferenceType, e.ReferenceId, e.Type, e.Bag, e.Period })
            .HasDatabaseName("IX_Mov_Referencia");

        // Los movimientos legacy sin PostingKey conservan su protección de unicidad.
        builder.HasIndex(e => new { e.ReferenceType, e.ReferenceId, e.Type, e.Bag, e.Period })
            .IsUnique()
            .HasFilter("ReferenciaID IS NOT NULL AND Estado = 'Vigente' AND PostingKey IS NULL AND ReversalOfMovementId IS NULL")
            .HasDatabaseName("UX_Mov_Idempotencia_Legacy");

        builder.HasIndex(e => e.PreviousMovementId).HasDatabaseName("IX_Mov_MovimientoAnterior");

        // Idempotencia por hecho de negocio. Los históricos sin clave quedan fuera del filtro.
        builder.HasIndex(e => e.PostingKey)
            .IsUnique()
            .HasFilter("PostingKey IS NOT NULL AND Estado = 'Vigente'")
            .HasDatabaseName("UX_Mov_PostingKey");

        // Una sola contrapartida vigente por asiento original.
        builder.HasIndex(e => e.ReversalOfMovementId)
            .IsUnique()
            .HasFilter("ReversalOfMovementId IS NOT NULL AND Estado = 'Vigente'")
            .HasDatabaseName("UX_Mov_Reverso");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_Mov_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(e => e.PreviousMovement)
            .WithMany()
            .HasForeignKey(e => e.PreviousMovementId)
            .HasConstraintName("FK_Mov_MovimientoAnterior")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(e => e.ReversalOf)
            .WithMany()
            .HasForeignKey(e => e.ReversalOfMovementId)
            .HasConstraintName("FK_Mov_Reverso")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
