using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationRequestAssignmentConfiguration : IEntityTypeConfiguration<VacationRequestAssignment>
{
    public void Configure(EntityTypeBuilder<VacationRequestAssignment> builder)
    {
        builder.ToTable("Solicitud_Asignaciones");
        builder.HasKey(e => e.Id).HasName("PK_Solicitud_Asignaciones");
        builder.Property(e => e.Id).HasColumnName("AsignacionID").ValueGeneratedOnAdd();

        builder.Property(e => e.VacationId).HasColumnName("VacationID");
        builder.Property(e => e.MovementId).HasColumnName("MovimientoID");
        builder.Property(e => e.Bag).HasColumnName("Bolsa").HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.Days).HasColumnName("Dias").HasColumnType("decimal(10,2)");
        builder.Property(e => e.VinculoLaboralId).HasColumnName("VinculoLaboralId").HasMaxLength(80);
        builder.Property(e => e.EarningPeriodId).HasColumnName("EarningPeriodId").HasMaxLength(40);
        builder.Property(e => e.CreatedAt).HasColumnName("CreadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => e.VacationId).HasDatabaseName("IX_Asig_Vacation");
        builder.HasIndex(e => e.MovementId).HasDatabaseName("IX_Asig_Movimiento");
        builder.HasIndex(e => new { e.VacationId, e.MovementId, e.Bag, e.Period })
            .IsUnique()
            .HasDatabaseName("UX_Asig_Detalle");

        builder.HasOne(e => e.Request)
            .WithMany()
            .HasForeignKey(e => e.VacationId)
            .HasConstraintName("FK_Asig_Solicitud")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(e => e.Movement)
            .WithMany()
            .HasForeignKey(e => e.MovementId)
            .HasConstraintName("FK_Asig_Movimiento")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
