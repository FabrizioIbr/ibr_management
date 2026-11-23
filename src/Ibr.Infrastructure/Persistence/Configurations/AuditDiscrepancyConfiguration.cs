using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class AuditDiscrepancyConfiguration : IEntityTypeConfiguration<AuditDiscrepancy>
{
    public void Configure(EntityTypeBuilder<AuditDiscrepancy> builder)
    {
        builder.ToTable("Auditoria_Discrepancias");
        builder.HasKey(discrepancy => discrepancy.Id).HasName("PK_Auditoria_Discrepancias");
        builder.Property(discrepancy => discrepancy.Id).ValueGeneratedOnAdd();
        builder.Property(discrepancy => discrepancy.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(discrepancy => discrepancy.ErrorType).HasColumnName("TipoError").HasMaxLength(50).IsUnicode(false);
        builder.Property(discrepancy => discrepancy.Detail).HasColumnName("Detalle").HasMaxLength(1000);
        builder.Property(discrepancy => discrepancy.Date).HasColumnName("Fecha").HasColumnType("datetime2");

        builder.HasIndex(discrepancy => discrepancy.EmployeeId).HasDatabaseName("IX_Auditoria_Discrepancias_EmployeeID");

        builder.HasOne(discrepancy => discrepancy.Employee)
            .WithMany()
            .HasForeignKey(discrepancy => discrepancy.EmployeeId)
            .HasConstraintName("FK_Auditoria_Discrepancias_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
