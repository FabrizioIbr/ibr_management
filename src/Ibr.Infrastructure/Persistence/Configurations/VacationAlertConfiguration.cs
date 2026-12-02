using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationAlertConfiguration : IEntityTypeConfiguration<VacationAlert>
{
    public void Configure(EntityTypeBuilder<VacationAlert> builder)
    {
        builder.ToTable("Vacaciones_Alertas");
        builder.HasKey(alert => alert.AlertId).HasName("PK_Vacaciones_Alertas");
        builder.Property(alert => alert.AlertId).HasColumnName("AlertID").ValueGeneratedOnAdd();
        builder.Property(alert => alert.Periodo).HasColumnType("date");
        builder.Property(alert => alert.Tipo).HasColumnName("Tipo").HasMaxLength(20).IsUnicode(false);
        builder.Property(alert => alert.AprobadorEmployeeId).HasColumnName("AprobadorEmployeeID");
        builder.Property(alert => alert.AprobadorEmail).HasColumnName("AprobadorEmail").HasMaxLength(150).IsUnicode(false);
        builder.Property(alert => alert.AprobadorOriginalEmployeeId).HasColumnName("AprobadorOriginalEmployeeID");
        builder.Property(alert => alert.AprobadorDesdeEl).HasColumnName("AprobadorDesdeEl");
        builder.Property(alert => alert.ReasignadaEl).HasColumnName("ReasignadaEl");
        builder.Property(alert => alert.GerenteEmployeeId).HasColumnName("GerenteEmployeeID");
        builder.Property(alert => alert.Etapa).HasColumnName("Etapa").HasMaxLength(20).IsUnicode(false);
        builder.Property(alert => alert.Estado).HasColumnName("Estado").HasMaxLength(20).IsUnicode(false);
        builder.Property(alert => alert.DiasRiesgoTotal).HasColumnName("DiasRiesgoTotal").HasColumnType("decimal(10,2)");
        builder.Property(alert => alert.DiasPlanificados).HasColumnName("DiasPlanificados").HasColumnType("decimal(10,2)");
        builder.Property(alert => alert.DiasEjecutados).HasColumnName("DiasEjecutados").HasColumnType("decimal(10,2)");
        builder.Property(alert => alert.DiasDevengoTotal).HasColumnName("DiasDevengoTotal").HasColumnType("decimal(10,2)");
        builder.Property(alert => alert.FechaInicio).HasColumnName("FechaInicio").HasColumnType("date");
        builder.Property(alert => alert.FechaVencePlan).HasColumnName("FechaVencePlan").HasColumnType("date");
        builder.Property(alert => alert.FechaVenceEjecucion).HasColumnName("FechaVenceEjecucion").HasColumnType("date");
        builder.Property(alert => alert.CerradaEl).HasColumnName("CerradaEl");
        builder.Property(alert => alert.CreatedAt).HasColumnName("CreatedAt");
        builder.Property(alert => alert.UpdatedAt).HasColumnName("UpdatedAt");

        builder.HasIndex(alert => new { alert.Periodo, alert.Tipo, alert.AprobadorEmployeeId })
            .IsUnique()
            .HasDatabaseName("UX_Vacaciones_Alertas_Periodo_Tipo_Aprobador");
        builder.HasIndex(alert => new { alert.Estado, alert.FechaVencePlan, alert.FechaVenceEjecucion })
            .HasDatabaseName("IX_Vacaciones_Alertas_Estado_Vencimiento");

        builder.HasOne(alert => alert.Aprobador)
            .WithMany()
            .HasForeignKey(alert => alert.AprobadorEmployeeId)
            .HasConstraintName("FK_Vacaciones_Alertas_Aprobador")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(alert => alert.AprobadorOriginal)
            .WithMany()
            .HasForeignKey(alert => alert.AprobadorOriginalEmployeeId)
            .HasConstraintName("FK_Vacaciones_Alertas_AprobadorOriginal")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(alert => alert.Gerente)
            .WithMany()
            .HasForeignKey(alert => alert.GerenteEmployeeId)
            .HasConstraintName("FK_Vacaciones_Alertas_Gerente")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
