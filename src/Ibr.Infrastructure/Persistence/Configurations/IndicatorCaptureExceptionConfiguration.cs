using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class IndicatorCaptureExceptionConfiguration : IEntityTypeConfiguration<IndicatorCaptureException>
{
    public void Configure(EntityTypeBuilder<IndicatorCaptureException> builder)
    {
        builder.ToTable("Indicadores_Ciclo_Excepcion");
        builder.HasKey(row => row.ExceptionId);
        builder.Property(row => row.ExceptionId).HasColumnName("ExceptionID").ValueGeneratedOnAdd();
        builder.Property(row => row.CaptureId).HasColumnName("CaptureID");
        builder.Property(row => row.Anio).HasColumnType("smallint");
        builder.Property(row => row.Mes).HasColumnType("tinyint");
        builder.Property(row => row.CicloHito).HasColumnName("CicloHito").HasMaxLength(20).IsUnicode(false);
        builder.Property(row => row.VersionCalculo).HasColumnType("smallint");
        builder.Property(row => row.CapturaVersion).HasColumnType("smallint");
        builder.Property(row => row.FechaFotografia).HasColumnType("date");
        builder.Property(row => row.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(row => row.TipoExcepcion).HasMaxLength(40).IsUnicode(false);
        builder.Property(row => row.Estado).HasMaxLength(30).IsUnicode(false);
        builder.Property(row => row.Motivo).HasMaxLength(500);
        builder.Property(row => row.VinculoLaboralId).HasMaxLength(80);
        builder.Property(row => row.EarningPeriodId).HasMaxLength(40);
        builder.Property(row => row.Periodo).HasMaxLength(20).IsUnicode(false);
        builder.Property(row => row.Bolsa).HasMaxLength(30).IsUnicode(false);
        builder.Property(row => row.FechaVencimiento).HasColumnType("date");
        builder.Property(row => row.NeedKey).HasMaxLength(64).IsUnicode(false);
        builder.Property(row => row.DiasConocidos).HasColumnType("decimal(12,4)");
        builder.Property(row => row.Evidencia).HasMaxLength(2000);
        builder.Property(row => row.DetectadoEnUtc).HasColumnType("datetime2");
        builder.Property(row => row.ResueltoEnUtc).HasColumnType("datetime2");
        builder.Property(row => row.ResueltoPor).HasMaxLength(150);
        builder.Property(row => row.EvaluacionOrigenId);
        builder.Property(row => row.EvaluacionResolucionId);

        builder.HasIndex(row => new { row.Anio, row.Mes, row.CicloHito, row.CapturaVersion, row.EmployeeId })
            .HasDatabaseName("IX_Indicadores_Excepcion_Captura_Empleado");
        builder.HasIndex(row => new { row.EmployeeId, row.Estado })
            .HasDatabaseName("IX_Indicadores_Excepcion_Empleado_Estado");
        builder.HasIndex(row => row.NeedKey)
            .HasDatabaseName("IX_Indicadores_Excepcion_NeedKey");

        builder.HasOne<IndicatorCaptureManifest>()
            .WithMany()
            .HasForeignKey(row => row.CaptureId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_Indicadores_Excepcion_Captura");
        builder.HasOne(row => row.Employee)
            .WithMany()
            .HasForeignKey(row => row.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_Indicadores_Excepcion_Empleado");
    }
}
