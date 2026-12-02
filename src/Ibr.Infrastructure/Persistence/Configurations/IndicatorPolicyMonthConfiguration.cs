using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class IndicatorPolicyMonthConfiguration : IEntityTypeConfiguration<IndicatorPolicyMonth>
{
    public void Configure(EntityTypeBuilder<IndicatorPolicyMonth> builder)
    {
        builder.ToTable("Indicadores_PoliticaVencidos");
        builder.HasKey(policy => policy.PolicyId).HasName("PK_Indicadores_PoliticaVencidos");
        builder.Property(policy => policy.PolicyId).HasColumnName("PoliticaID").ValueGeneratedOnAdd();
        builder.Property(policy => policy.EffectiveFrom).HasColumnName("VigenteDesde").HasColumnType("date");
        builder.Property(policy => policy.Policy).HasColumnName("Politica").HasMaxLength(1).IsUnicode(false).IsRequired();
        builder.Property(policy => policy.CreatedAt).HasColumnName("CreadoEl").HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(policy => policy.CreatedBy).HasColumnName("CreadoPor").HasMaxLength(150);
        builder.Property(policy => policy.Note).HasColumnName("Nota").HasMaxLength(300);

        builder.HasIndex(policy => policy.EffectiveFrom)
            .IsUnique()
            .HasDatabaseName("UX_Indicadores_Politica_VigenteDesde");

        builder.ToTable(table => table.HasCheckConstraint(
            "CK_Indicadores_Politica_Codigo",
            "[Politica] IN ('C','F')"));
    }
}
