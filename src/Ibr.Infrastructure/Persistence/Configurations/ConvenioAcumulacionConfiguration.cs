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
        builder.Property(convenio => convenio.MovementId).HasColumnName("MovimientoID");
        builder.Property(convenio => convenio.NumeroDocumentoLegal).HasColumnName("NumeroDocumentoLegal")
            .HasMaxLength(50).IsUnicode(false);
        builder.Property(convenio => convenio.PeriodoAcumulado).HasMaxLength(20).IsUnicode(false);
        builder.Property(convenio => convenio.DiasAcumulados).HasColumnType("decimal(12,4)");
        builder.Property(convenio => convenio.FechaDocumento).HasColumnType("date");
        builder.Property(convenio => convenio.DocumentoSubidoBuk).HasDefaultValue(false);
        builder.Property(convenio => convenio.DocumentoFirmado).HasDefaultValue(false);
        builder.Property(convenio => convenio.Estado).HasMaxLength(20).IsUnicode(false).HasDefaultValueSql("('Activo')");
        builder.Property(convenio => convenio.EsHistorico).HasDefaultValue(false);
        builder.Property(convenio => convenio.EstadoContable).HasMaxLength(30).IsUnicode(false);
        builder.Property(convenio => convenio.SourceRecordKey).HasMaxLength(200);
        builder.Property(convenio => convenio.VinculoLaboralId).HasMaxLength(80);
        builder.Property(convenio => convenio.EarningPeriodId).HasMaxLength(40);
        builder.Property(convenio => convenio.CreatedAt).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(convenio => convenio.EmployeeId).HasDatabaseName("IX_Convenios_EmployeeID");
        builder.HasIndex(convenio => new { convenio.EmployeeId, convenio.PeriodoAcumulado, convenio.EsHistorico })
            .HasDatabaseName("IX_Convenios_Empleado_Periodo_Historico");
        builder.HasIndex(convenio => convenio.SourceRecordKey)
            .IsUnique()
            .HasFilter("[SourceRecordKey] IS NOT NULL")
            .HasDatabaseName("UX_Convenios_SourceRecordKey");

        builder.HasOne(convenio => convenio.Employee)
            .WithMany()
            .HasForeignKey(convenio => convenio.EmployeeId)
            .HasConstraintName("FK_Convenios_Empleado")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}

