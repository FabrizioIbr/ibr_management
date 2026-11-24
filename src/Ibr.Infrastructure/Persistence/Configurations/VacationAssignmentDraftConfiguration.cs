using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationAssignmentDraftConfiguration : IEntityTypeConfiguration<VacationAssignmentDraft>
{
    public void Configure(EntityTypeBuilder<VacationAssignmentDraft> builder)
    {
        builder.ToTable("Vacaciones_AsignacionBorrador");
        builder.HasKey(e => e.Id).HasName("PK_Vacaciones_AsignacionBorrador");
        builder.Property(e => e.Id).HasColumnName("BorradorID").ValueGeneratedOnAdd();

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.VacationId).HasColumnName("VacationID");
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.Bag).HasColumnName("Bolsa").HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.EsAcumulada).HasColumnName("EsAcumulada").HasDefaultValue(false);
        builder.Property(e => e.Days).HasColumnName("Dias").HasColumnType("decimal(10,2)");
        builder.Property(e => e.Author).HasColumnName("Autor").HasMaxLength(150);
        builder.Property(e => e.CreatedAt).HasColumnName("CreadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(e => e.UpdatedAt).HasColumnName("ActualizadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => new { e.EmployeeId, e.VacationId, e.Period, e.Bag, e.EsAcumulada })
            .IsUnique()
            .HasDatabaseName("UX_AsigBorrador_Detalle");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_AsigBorrador_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(e => e.Request)
            .WithMany()
            .HasForeignKey(e => e.VacationId)
            .HasConstraintName("FK_AsigBorrador_Solicitud")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
