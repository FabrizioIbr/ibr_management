using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationFractionationPolicyConfiguration
    : IEntityTypeConfiguration<VacationFractionationPolicyRecord>
{
    public void Configure(EntityTypeBuilder<VacationFractionationPolicyRecord> builder)
    {
        builder.ToTable("Vacaciones_Fraccionamiento_Politica");

        builder.HasKey(policy => new
        {
            policy.EmployeeId,
            policy.VinculoLaboralId,
            policy.EarningPeriodId
        }).HasName("PK_VacFraccPolitica");

        builder.Property(policy => policy.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(policy => policy.VinculoLaboralId).HasColumnName("VinculoLaboralId")
            .HasMaxLength(160).IsUnicode(true);
        builder.Property(policy => policy.EarningPeriodId).HasColumnName("EarningPeriodId")
            .HasMaxLength(80).IsUnicode(true);
        builder.Property(policy => policy.Policy).HasColumnName("Politica")
            .HasMaxLength(60).IsUnicode(true);
        builder.Property(policy => policy.PolicyVersion).HasColumnName("PoliticaVersion")
            .HasMaxLength(40).IsUnicode(true);
        builder.Property(policy => policy.SpecialEntitlement).HasColumnName("DerechoEspecial")
            .HasPrecision(10, 4);
        builder.Property(policy => policy.AdoptedAt).HasColumnName("AdoptadaEl")
            .HasColumnType("datetime2(0)");
        builder.Property(policy => policy.Reason).HasColumnName("Motivo")
            .HasMaxLength(1000).IsUnicode(true);
        builder.Property(policy => policy.Origin).HasColumnName("Origen")
            .HasMaxLength(60).IsUnicode(true);
        builder.Property(policy => policy.ResponsibleEmployeeId).HasColumnName("ResponsableEmployeeID");
        builder.Property(policy => policy.ResponsibleEmail).HasColumnName("ResponsableEmail")
            .HasMaxLength(300).IsUnicode(true);
        builder.Property(policy => policy.CreatedAt).HasColumnName("CreadoEl")
            .HasColumnType("datetime2(0)").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(policy => policy.ModifiedAt).HasColumnName("ModificadoEl")
            .HasColumnType("datetime2(0)");
        builder.Property(policy => policy.ModifiedByEmployeeId).HasColumnName("ModificadoPorEmployeeID");
        builder.Property(policy => policy.ModifiedByEmail).HasColumnName("ModificadoPorEmail")
            .HasMaxLength(300).IsUnicode(true);
        builder.Property(policy => policy.RowVersion).HasColumnName("RowVersion");

        builder.HasOne(policy => policy.Employee)
            .WithMany()
            .HasForeignKey(policy => policy.EmployeeId)
            .HasConstraintName("FK_VacFraccPolitica_Empleado")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

