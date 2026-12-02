using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationApiBukConfiguration : IEntityTypeConfiguration<VacationApiBuk>
{
    public void Configure(EntityTypeBuilder<VacationApiBuk> builder)
    {
        builder.ToTable("Vacaciones_ApiBuk");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("ApiPeriodoID").ValueGeneratedOnAdd();

        builder.Property(e => e.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(e => e.VacationDefinitionId).HasColumnName("VacationDefinitionID");
        builder.Property(e => e.PeriodStartDate).HasColumnName("PeriodStartDate").HasColumnType("date");
        builder.Property(e => e.PeriodEndDate).HasColumnName("PeriodEndDate").HasColumnType("date");
        builder.Property(e => e.EarnedDays).HasColumnName("EarnedDays").HasColumnType("decimal(10,2)");
        builder.Property(e => e.IsProportional).HasColumnName("IsProportional").HasDefaultValue(false);
        builder.Property(e => e.EarnedAt).HasColumnName("EarnedAt").HasColumnType("date");
        builder.Property(e => e.Compensated).HasColumnName("Compensated").HasDefaultValue(false);
        builder.Property(e => e.ExpirationDate).HasColumnName("ExpirationDate").HasColumnType("date");
        builder.Property(e => e.SyncedAt).HasColumnName("SincronizadoEl").HasColumnType("datetime2")
            .HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(e => new { e.EmployeeId, e.PeriodStartDate }).HasDatabaseName("IX_ApiBuk_EmployeeID");

        builder.HasOne(e => e.Employee)
            .WithMany()
            .HasForeignKey(e => e.EmployeeId)
            .HasConstraintName("FK_ApiBuk_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
