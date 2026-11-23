using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationStgMapeoSolicitudConfiguration : IEntityTypeConfiguration<VacationStgMapeoSolicitud>
{
    public void Configure(EntityTypeBuilder<VacationStgMapeoSolicitud> builder)
    {
        builder.ToTable("Vacaciones_StgMapeoSolicitudes");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("MapeoID").ValueGeneratedOnAdd();

        builder.Property(e => e.LoteId).HasColumnName("LoteID");
        builder.Property(e => e.SolicitudId).HasColumnName("SolicitudID");
        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.FilaExcel).HasColumnName("FilaExcel");
        builder.Property(e => e.CreatedAt).HasColumnName("CreadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => new { e.LoteId, e.SolicitudId })
            .IsUnique().HasDatabaseName("UX_StgMapeo_Lote_Solicitud");

        builder.HasOne(e => e.Lote)
            .WithMany()
            .HasForeignKey(e => e.LoteId)
            .HasConstraintName("FK_StgMapeo_Lote")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_StgMapeo_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
