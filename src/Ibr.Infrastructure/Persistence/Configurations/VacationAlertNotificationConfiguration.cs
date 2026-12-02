using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationAlertNotificationConfiguration : IEntityTypeConfiguration<VacationAlertNotification>
{
    public void Configure(EntityTypeBuilder<VacationAlertNotification> builder)
    {
        builder.ToTable("Vacaciones_Notificaciones");
        builder.HasKey(notification => notification.NotificacionId).HasName("PK_Vacaciones_Notificaciones");
        builder.Property(notification => notification.NotificacionId).HasColumnName("NotificacionID").ValueGeneratedOnAdd();
        builder.Property(notification => notification.AlertId).HasColumnName("AlertID");
        builder.Property(notification => notification.TipoEvento).HasColumnName("TipoEvento").HasMaxLength(30).IsUnicode(false);
        builder.Property(notification => notification.Destinatario).HasColumnName("Destinatario").HasMaxLength(150).IsUnicode(false);
        builder.Property(notification => notification.CC).HasColumnName("CC").HasMaxLength(500).IsUnicode(false);
        builder.Property(notification => notification.Asunto).HasColumnName("Asunto").HasMaxLength(250);
        // Sin tipo explícito: SQL Server usa nvarchar(max) y SQLite TEXT (mismo criterio que
        // Planificacion_Vacaciones.DesgloseBolsas).
        builder.Property(notification => notification.CuerpoHtml).HasColumnName("CuerpoHtml");
        builder.Property(notification => notification.Estado).HasColumnName("Estado").HasMaxLength(20).IsUnicode(false);
        builder.Property(notification => notification.ProgramadaEl).HasColumnName("ProgramadaEl");
        builder.Property(notification => notification.EnviadaEl).HasColumnName("EnviadaEl");
        builder.Property(notification => notification.Intentos).HasColumnName("Intentos");
        builder.Property(notification => notification.ProximoIntentoEl).HasColumnName("ProximoIntentoEl");
        builder.Property(notification => notification.Error).HasColumnName("Error").HasMaxLength(1000);
        builder.Property(notification => notification.ClaveIdempotencia).HasColumnName("ClaveIdempotencia").HasMaxLength(200).IsUnicode(false);
        builder.Property(notification => notification.CreatedAt).HasColumnName("CreatedAt");

        builder.HasIndex(notification => notification.ClaveIdempotencia)
            .IsUnique()
            .HasDatabaseName("UX_Vacaciones_Notificaciones_Idempotencia");
        builder.HasIndex(notification => new { notification.Estado, notification.ProgramadaEl, notification.ProximoIntentoEl })
            .HasDatabaseName("IX_Vacaciones_Notificaciones_Outbox");
        builder.HasIndex(notification => new { notification.AlertId, notification.CreatedAt })
            .HasDatabaseName("IX_Vacaciones_Notificaciones_Alerta");

        builder.HasOne(notification => notification.Alert)
            .WithMany(alert => alert.Notificaciones)
            .HasForeignKey(notification => notification.AlertId)
            .HasConstraintName("FK_Vacaciones_Notificaciones_Alerta")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
