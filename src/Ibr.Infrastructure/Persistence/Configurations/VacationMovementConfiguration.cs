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

        builder.HasIndex(e => new { e.EmployeeId, e.Date }).HasDatabaseName("IX_Mov_Empleado_Fecha");
        builder.HasIndex(e => new { e.EmployeeId, e.Bag, e.Period })
            .HasDatabaseName("IX_Mov_Empleado_Bolsa_Periodo");

        // Un solo asiento vigente por referencia + tipo + bolsa + periodo. Filas sin referencia
        // (devengos de importación) y anuladas quedan fuera del filtro.
        builder.HasIndex(e => new { e.ReferenceType, e.ReferenceId, e.Type, e.Bag, e.Period })
            .IsUnique()
            .HasFilter("ReferenciaID IS NOT NULL AND Estado = 'Vigente'")
            .HasDatabaseName("UX_Mov_Idempotencia");

        builder.HasIndex(e => e.PreviousMovementId).HasDatabaseName("IX_Mov_MovimientoAnterior");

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
    }
}
