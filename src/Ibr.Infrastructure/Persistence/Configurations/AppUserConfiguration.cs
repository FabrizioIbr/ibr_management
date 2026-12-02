using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> builder)
    {
        builder.ToTable("Usuarios");
        builder.HasKey(user => user.UserId).HasName("PK_Usuarios");
        builder.Property(user => user.UserId).HasColumnName("UserID");
        builder.Property(user => user.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(user => user.EmailCorporativo).HasMaxLength(150);

        // El correo corporativo es la única identidad de login. Filtrado: las cuentas sin vínculo
        // (NULL) no chocan entre sí; dos cuentas no pueden compartir el mismo correo.
        builder.HasIndex(user => user.EmailCorporativo)
            .HasDatabaseName("UX_Usuarios_EmailCorporativo")
            .IsUnique()
            .HasFilter("[EmailCorporativo] IS NOT NULL");
        builder.Property(user => user.ExternalProvider).HasMaxLength(50).IsUnicode(false);
        builder.Property(user => user.ExternalSubject).HasMaxLength(200).IsUnicode(false);
        builder.Property(user => user.AuthenticationSource)
            .HasMaxLength(20)
            .IsUnicode(false)
            .HasDefaultValue(AppUserAuthentication.Local);
        builder.HasIndex(user => new { user.ExternalProvider, user.ExternalSubject })
            .IsUnique()
            .HasFilter("[ExternalProvider] IS NOT NULL AND [ExternalSubject] IS NOT NULL")
            .HasDatabaseName("UX_Usuarios_IdentidadExterna");
        builder.Property(user => user.CanImpersonate).HasDefaultValue(false);
        builder.Property(user => user.IsActive).HasDefaultValue(true);
        builder.Property(user => user.CreatedAt).HasDefaultValueSql("(getdate())");
        builder.Property(user => user.UpdatedAt).HasDefaultValueSql("(getdate())");

        builder.HasOne(user => user.Employee)
            .WithMany()
            .HasForeignKey(user => user.EmployeeId)
            .HasConstraintName("FK__Usuarios__Employ__07C12930")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasMany(user => user.Roles)
            .WithMany()
            .UsingEntity<Dictionary<string, object>>(
                "Usuarios_Roles",
                right => right.HasOne<Role>().WithMany().HasForeignKey("RoleID")
                    .OnDelete(DeleteBehavior.Cascade),
                left => left.HasOne<AppUser>().WithMany().HasForeignKey("UserID")
                    .OnDelete(DeleteBehavior.Cascade),
                join =>
                {
                    join.HasKey("UserID", "RoleID");
                    join.IndexerProperty<DateTime>("AssignedAt").HasDefaultValueSql("(getdate())");
                });
    }
}
