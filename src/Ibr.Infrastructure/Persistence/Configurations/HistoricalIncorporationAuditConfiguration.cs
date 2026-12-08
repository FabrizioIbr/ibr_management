using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class HistoricalIncorporationAuditConfiguration : IEntityTypeConfiguration<HistoricalIncorporationAudit>
{
    public void Configure(EntityTypeBuilder<HistoricalIncorporationAudit> builder)
    {
        builder.ToTable("Remuneraciones_Historico_Auditoria");
        builder.HasKey(audit => audit.Id);
        builder.Property(audit => audit.Id).ValueGeneratedOnAdd();
        builder.Property(audit => audit.Action).HasColumnName("Accion").HasMaxLength(40).IsUnicode(false);
        builder.Property(audit => audit.Actor).HasColumnName("Actor").HasMaxLength(150);
        builder.Property(audit => audit.Tipo).HasColumnName("Tipo").HasMaxLength(20).IsUnicode(false);
        builder.Property(audit => audit.SourceRecordKey).HasColumnName("SourceRecordKey").HasMaxLength(200);
        builder.Property(audit => audit.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(audit => audit.Period).HasColumnName("Periodo").HasMaxLength(20);
        builder.Property(audit => audit.Days).HasColumnName("Dias").HasColumnType("decimal(10,2)");
        builder.Property(audit => audit.MovementId).HasColumnName("MovimientoID");
        builder.Property(audit => audit.Detail).HasColumnName("Detalle").HasMaxLength(2000);
        builder.Property(audit => audit.Date).HasColumnName("Fecha").HasColumnType("datetime2");

        builder.HasIndex(audit => audit.SourceRecordKey).HasDatabaseName("IX_Hist_Audit_SourceRecordKey");
        builder.HasIndex(audit => new { audit.Tipo, audit.Date }).HasDatabaseName("IX_Hist_Audit_Tipo_Fecha");

        builder.HasOne(audit => audit.Employee)
            .WithMany()
            .HasForeignKey(audit => audit.EmployeeId)
            .HasConstraintName("FK_Hist_Audit_Empleado")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}

