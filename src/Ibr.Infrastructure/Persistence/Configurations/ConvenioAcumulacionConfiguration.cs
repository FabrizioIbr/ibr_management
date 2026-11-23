using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class ConvenioAcumulacionConfiguration : IEntityTypeConfiguration<ConvenioAcumulacion>
{
    public void Configure(EntityTypeBuilder<ConvenioAcumulacion> builder)
    {
        builder.ToTable("Convenios_Acumulacion");
        builder.HasKey(convenio => convenio.Id);
        builder.Property(convenio => convenio.Id).ValueGeneratedOnAdd();
        builder.Property(convenio => convenio.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(convenio => convenio.PeriodoAcumulado).HasMaxLength(20).IsUnicode(false);
        builder.Property(convenio => convenio.DiasAcumulados).HasColumnType("decimal(5,2)");
        builder.Property(convenio => convenio.FechaDocumento).HasColumnType("date");
        builder.Property(convenio => convenio.DocumentoSubidoBuk).HasDefaultValue(false);
        builder.Property(convenio => convenio.DocumentoFirmado).HasDefaultValue(false);
        builder.Property(convenio => convenio.Estado).HasMaxLength(20).IsUnicode(false).HasDefaultValueSql("('Activo')");
        builder.Property(convenio => convenio.CreatedAt).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(convenio => convenio.EmployeeId).HasDatabaseName("IX_Convenios_EmployeeID");

        builder.HasOne(convenio => convenio.Employee)
            .WithMany()
            .HasForeignKey(convenio => convenio.EmployeeId)
            .HasConstraintName("FK_Convenios_Empleado")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
