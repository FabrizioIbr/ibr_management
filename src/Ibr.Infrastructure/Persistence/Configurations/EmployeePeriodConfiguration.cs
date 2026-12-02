using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class EmployeePeriodConfiguration : IEntityTypeConfiguration<EmployeePeriod>
{
    public void Configure(EntityTypeBuilder<EmployeePeriod> builder)
    {
        builder.ToTable("EmpleadoPeriodos");
        builder.HasKey(period => period.PeriodId).HasName("PK_EmpleadoPeriodos");
        builder.Property(period => period.PeriodId).HasColumnName("PeriodoID");
        builder.Property(period => period.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(period => period.PreviousHireDate).HasColumnName("HireDateAnterior").HasColumnType("date");
        builder.Property(period => period.TerminationDate).HasColumnName("FechaCese").HasColumnType("date");
        builder.Property(period => period.CompanyID).HasColumnName("CompanyID");
        builder.Property(period => period.CesadoProcesoID).HasColumnName("CesadoProcesoID");
        builder.Property(period => period.VinculoLaboralId).HasMaxLength(80);
        builder.Property(period => period.MotivoCese).HasMaxLength(100);
        builder.Property(period => period.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(period => period.CesadoProcesoID)
            .HasDatabaseName("UX_EmpleadoPeriodos_CesadoProceso")
            .IsUnique()
            .HasFilter("[CesadoProcesoID] IS NOT NULL");
        builder.HasIndex(period => new { period.EmployeeId, period.TerminationDate })
            .HasDatabaseName("IX_EmpleadoPeriodos_Empleado_Fechas");

        builder.HasOne(period => period.Company)
            .WithMany()
            .HasForeignKey(period => period.CompanyID)
            .HasConstraintName("FK_EmpleadoPeriodos_Company")
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(period => period.CesadoProceso)
            .WithMany()
            .HasForeignKey(period => period.CesadoProcesoID)
            .HasConstraintName("FK_EmpleadoPeriodos_CesadoProceso")
            .OnDelete(DeleteBehavior.NoAction);
    }
}
