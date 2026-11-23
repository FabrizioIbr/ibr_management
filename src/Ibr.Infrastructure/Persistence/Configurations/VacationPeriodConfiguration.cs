using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationPeriodConfiguration : IEntityTypeConfiguration<VacationPeriod>
{
    public void Configure(EntityTypeBuilder<VacationPeriod> builder)
    {
        builder.ToTable("Vacaciones_Periodos");
        builder.HasKey(period => period.PeriodId).HasName("PK_Vacaciones_Periodos");
        // NO único: tras consolidar un gémelo de Buk, la fila Def-16 (vencida) comparte el
        // inicio con su normal Def-8 por diseño (un bloque por anualidad, dos bolsas).
        // La BD real tampoco impone unicidad aquí; el modelo debe coincidir con ella.
        builder.HasIndex(period => new { period.EmployeeId, period.PeriodStartDate });
        builder.Property(period => period.PeriodId).HasColumnName("PeriodID");
        builder.Property(period => period.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(period => period.PeriodStartDate).HasColumnType("date");
        builder.Property(period => period.PeriodEndDate).HasColumnType("date");
        builder.Property(period => period.EarnedDays).HasColumnType("decimal(10,2)");
        builder.Property(period => period.IsProportional).HasDefaultValue(false);
        builder.Property(period => period.EarnedAt).HasColumnName("EarnedAt").HasColumnType("date");
        builder.Property(period => period.Compensated).HasColumnName("Compensated").HasDefaultValue(false);
        builder.Property(period => period.ExpirationDate).HasColumnType("date");
        builder.Property(period => period.VacationDefinitionId).HasColumnName("VacationDefinitionID");
        builder.Property(period => period.BagType).HasColumnName("TipoBolsa").HasMaxLength(20).IsUnicode(false).HasDefaultValue(VacationBagType.Normal);
        builder.Property(period => period.Origin).HasColumnName("Origen").HasMaxLength(20).IsUnicode(false).HasDefaultValue("api");
        builder.Property(period => period.CreatedAt).HasDefaultValueSql("(getdate())");

        builder.HasOne(period => period.Employee)
            .WithMany()
            .HasForeignKey(period => period.EmployeeId)
            .HasConstraintName("FK__Vacaciones_Periodos__EmployeeID")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
