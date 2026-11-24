using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationMovementAuditConfiguration : IEntityTypeConfiguration<VacationMovementAudit>
{
    public void Configure(EntityTypeBuilder<VacationMovementAudit> builder)
    {
        builder.ToTable("Vacaciones_Movimientos_Auditoria");
        builder.HasKey(e => e.Id).HasName("PK_Vacaciones_Movimientos_Auditoria");
        builder.Property(e => e.Id).HasColumnName("AuditoriaID").ValueGeneratedOnAdd();

        builder.Property(e => e.MovementId).HasColumnName("MovimientoID");
        builder.Property(e => e.Action).HasColumnName("Accion").HasMaxLength(30).IsUnicode(false);
        builder.Property(e => e.PreviousValue).HasColumnName("ValorAnterior");
        builder.Property(e => e.NewValue).HasColumnName("ValorNuevo");
        builder.Property(e => e.Reason).HasColumnName("Motivo").HasMaxLength(500);
        builder.Property(e => e.Actor).HasColumnName("Actor").HasMaxLength(150);
        builder.Property(e => e.Date).HasColumnName("Fecha").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => new { e.MovementId, e.Date }).HasDatabaseName("IX_MovAudit_Movimiento");

        builder.HasOne(e => e.Movement)
            .WithMany()
            .HasForeignKey(e => e.MovementId)
            .HasConstraintName("FK_MovAudit_Movimiento")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
