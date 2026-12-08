using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationLedgerFinalConfiguration : IEntityTypeConfiguration<VacationLedgerFinal>
{
    public void Configure(EntityTypeBuilder<VacationLedgerFinal> builder)
    {
        builder.ToTable("Vacaciones_LedgerFinal");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("LedgerID").ValueGeneratedOnAdd();

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(e => e.PeriodStartDate).HasColumnName("InicioPeriodo").HasColumnType("date");
        builder.Property(e => e.PeriodEndDate).HasColumnName("FinPeriodo").HasColumnType("date");
        builder.Property(e => e.MaxUseDate).HasColumnName("MaximoGoce").HasColumnType("date");
        builder.Property(e => e.BagType).HasColumnName("Tipo").HasMaxLength(30).IsUnicode(false);

        builder.Property(e => e.EarnedDays).HasColumnName("Ganadas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.TakenDays).HasColumnName("Tomadas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.CompensatedDays).HasColumnName("Compensadas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.AdvancedDays).HasColumnName("Adelantadas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.ExpiredDays).HasColumnName("Vencidas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.TruncatedDays).HasColumnName("Truncas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.AccumulatedDays).HasColumnName("Acumuladas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.PendingBalance).HasColumnName("SaldoPendiente").HasColumnType("decimal(12,4)");

        builder.Property(e => e.SourceLoteId).HasColumnName("LoteOrigen");
        builder.Property(e => e.CalculatedAt).HasColumnName("CalculadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(e => e.IsCurrent).HasColumnName("EsVigente").HasDefaultValue(true);
        builder.Property(e => e.VinculoLaboralId).HasColumnName("VinculoLaboralId").HasMaxLength(80);
        builder.Property(e => e.EarningPeriodId).HasColumnName("EarningPeriodId").HasMaxLength(40);
        builder.Property(e => e.OpeningRunId).HasColumnName("OpeningRunId");
        builder.Property(e => e.ReservasAprobadas).HasColumnName("ReservasAprobadas").HasColumnType("decimal(12,4)");
        builder.Property(e => e.SuspenseDays).HasColumnName("Suspense").HasColumnType("decimal(12,4)");
        builder.Property(e => e.Confidence).HasColumnName("Confianza").HasMaxLength(10);

        builder.HasIndex(e => new { e.EmployeeId, e.Period, e.BagType })
            .IsUnique().HasFilter("EsVigente = 1").HasDatabaseName("UX_Ledger_Empleado_Periodo_Tipo");
        builder.HasIndex(e => e.IsCurrent).HasDatabaseName("IX_Ledger_EsVigente");
        builder.HasIndex(e => new { e.OpeningRunId, e.IsCurrent }).HasDatabaseName("IX_Ledger_OpeningRun");
        builder.HasIndex(e => new { e.VinculoLaboralId, e.Period }).HasDatabaseName("IX_Ledger_Vinculo_Periodo");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_Ledger_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
