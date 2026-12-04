using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationClosureConfiguration : IEntityTypeConfiguration<VacationClosure>
{
    public void Configure(EntityTypeBuilder<VacationClosure> builder)
    {
        builder.ToTable("Vacaciones_Cierres");
        builder.HasKey(e => e.Id).HasName("PK_Vacaciones_Cierres");
        builder.Property(e => e.Id).HasColumnName("CierreID").ValueGeneratedOnAdd();

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.EmployeePeriodId).HasColumnName("EmpleadoPeriodoID");
        builder.Property(e => e.VinculoLaboralId).HasColumnName("VinculoLaboralId").HasMaxLength(80);
        builder.Property(e => e.EarningPeriodId).HasColumnName("EarningPeriodId").HasMaxLength(40);
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.CutoffDate).HasColumnName("FechaCorte").HasColumnType("date");
        builder.Property(e => e.EarnedDays).HasColumnName("DiasDevengados").HasColumnType("decimal(10,2)");
        builder.Property(e => e.TakenDays).HasColumnName("DiasGozados").HasColumnType("decimal(10,2)");
        builder.Property(e => e.RecognizedRights).HasColumnName("DerechosReconocidos").HasColumnType("decimal(10,2)");
        builder.Property(e => e.CompensatedDays).HasColumnName("DiasCompensados").HasColumnType("decimal(10,2)");
        builder.Property(e => e.ClosingBalance).HasColumnName("SaldoCierre").HasColumnType("decimal(10,2)");
        builder.Property(e => e.MovementId).HasColumnName("MovimientoID");
        builder.Property(e => e.ClosedBy).HasColumnName("CerradoPor").HasMaxLength(150);
        builder.Property(e => e.ClosedAt).HasColumnName("CerradoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => new { e.EmployeeId, e.VinculoLaboralId, e.Period })
            .IsUnique()
            .HasFilter("VinculoLaboralId IS NOT NULL AND Periodo IS NOT NULL")
            .HasDatabaseName("UX_Cierre_Empleado_Vinculo_Periodo");
        builder.HasIndex(e => new { e.EmployeeId, e.CutoffDate })
            .HasDatabaseName("IX_Cierre_Empleado_Fecha");
        builder.HasIndex(e => e.EmployeePeriodId).HasDatabaseName("IX_Cierre_EmpleadoPeriodo");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_Cierre_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne<EmployeePeriod>()
            .WithMany()
            .HasForeignKey(e => e.EmployeePeriodId)
            .HasConstraintName("FK_Cierre_EmpleadoPeriodo")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(e => e.Movement)
            .WithMany()
            .HasForeignKey(e => e.MovementId)
            .HasConstraintName("FK_Cierre_Movimiento")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
