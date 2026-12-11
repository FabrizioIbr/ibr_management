using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public sealed class IndicatorGoalPolicyConfiguration : IEntityTypeConfiguration<IndicatorGoalPolicy>
{
    public void Configure(EntityTypeBuilder<IndicatorGoalPolicy> builder)
    {
        builder.ToTable("Indicadores_Objetivos");
        builder.HasKey(x => x.VigenteDesde);
        builder.Property(x => x.VigenteDesde).HasColumnType("date");
        builder.Property(x => x.ObjetivoPlanificacion).HasColumnType("decimal(5,2)");
        builder.Property(x => x.ObjetivoRegistroBuk).HasColumnType("decimal(5,2)");
        builder.Property(x => x.ObjetivoGoce).HasColumnType("decimal(5,2)");
        builder.Property(x => x.CreadoEl).HasColumnType("datetime2").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(x => x.CreadoPor).HasMaxLength(256);
        builder.Property(x => x.Nota).HasMaxLength(500);
    }
}
