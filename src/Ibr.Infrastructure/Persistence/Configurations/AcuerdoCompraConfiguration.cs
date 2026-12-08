using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class AcuerdoCompraConfiguration : IEntityTypeConfiguration<AcuerdoCompra>
{
    public void Configure(EntityTypeBuilder<AcuerdoCompra> builder)
    {
        builder.ToTable("Acuerdos_Compra");
        builder.HasKey(acuerdo => acuerdo.Id);
        builder.Property(acuerdo => acuerdo.Id).ValueGeneratedOnAdd();
        builder.Property(acuerdo => acuerdo.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(acuerdo => acuerdo.MovementId).HasColumnName("MovimientoID");
        builder.Property(acuerdo => acuerdo.NumeroDocumentoLegal).HasColumnName("NumeroDocumentoLegal")
            .HasMaxLength(50).IsUnicode(false);
        builder.Property(acuerdo => acuerdo.PeriodoComprado).HasMaxLength(20).IsUnicode(false);
        builder.Property(acuerdo => acuerdo.DiasComprados).HasColumnType("decimal(12,4)");
        builder.Property(acuerdo => acuerdo.MontoPagado).HasColumnType("decimal(10,2)");
        builder.Property(acuerdo => acuerdo.FechaDocumento).HasColumnType("date");
        builder.Property(acuerdo => acuerdo.DocumentoSubidoBuk).HasDefaultValue(false);
        builder.Property(acuerdo => acuerdo.DocumentoFirmado).HasDefaultValue(false);
        builder.Property(acuerdo => acuerdo.Estado).HasMaxLength(20).IsUnicode(false).HasDefaultValueSql("('Aprobado')");
        builder.Property(acuerdo => acuerdo.EsHistorico).HasDefaultValue(false);
        builder.Property(acuerdo => acuerdo.EstadoContable).HasMaxLength(30).IsUnicode(false);
        builder.Property(acuerdo => acuerdo.SourceRecordKey).HasMaxLength(200);
        builder.Property(acuerdo => acuerdo.VinculoLaboralId).HasMaxLength(80);
        builder.Property(acuerdo => acuerdo.EarningPeriodId).HasMaxLength(40);
        builder.Property(acuerdo => acuerdo.CreatedAt).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");

        builder.HasIndex(acuerdo => acuerdo.EmployeeId).HasDatabaseName("IX_Compras_EmployeeID");
        builder.HasIndex(acuerdo => new { acuerdo.EmployeeId, acuerdo.PeriodoComprado, acuerdo.EsHistorico })
            .HasDatabaseName("IX_Compras_Empleado_Periodo_Historico");
        builder.HasIndex(acuerdo => acuerdo.SourceRecordKey)
            .IsUnique()
            .HasFilter("[SourceRecordKey] IS NOT NULL")
            .HasDatabaseName("UX_Compras_SourceRecordKey");

        builder.HasOne(acuerdo => acuerdo.Employee)
            .WithMany()
            .HasForeignKey(acuerdo => acuerdo.EmployeeId)
            .HasConstraintName("FK_Compras_Empleado")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}

