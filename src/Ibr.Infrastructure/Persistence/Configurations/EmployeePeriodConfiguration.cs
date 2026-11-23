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
    }
}
