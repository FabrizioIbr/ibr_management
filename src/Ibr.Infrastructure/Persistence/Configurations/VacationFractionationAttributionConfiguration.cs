using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationFractionationAttributionConfiguration
    : IEntityTypeConfiguration<VacationFractionationAttributionRecord>
{
    public void Configure(EntityTypeBuilder<VacationFractionationAttributionRecord> builder)
    {
        builder.ToTable("Vacaciones_Fraccionamiento_Atribucion");

        builder.HasKey(attribution => attribution.AttributionId).HasName("PK_VacFraccAtribucion");
        builder.Property(attribution => attribution.AttributionId).HasColumnName("AtribucionID")
            .ValueGeneratedOnAdd();

        builder.Property(attribution => attribution.EmployeeId).HasColumnName("EmployeeID");
        builder.Property(attribution => attribution.VinculoLaboralId).HasColumnName("VinculoLaboralId")
            .HasMaxLength(160).IsUnicode(true);
        builder.Property(attribution => attribution.EarningPeriodId).HasColumnName("EarningPeriodId")
            .HasMaxLength(80).IsUnicode(true);
        builder.Property(attribution => attribution.OriginType).HasColumnName("OrigenTipo")
            .HasMaxLength(40).IsUnicode(true);
        builder.Property(attribution => attribution.OriginId).HasColumnName("OrigenID");
        builder.Property(attribution => attribution.Block).HasColumnName("Bloque")
            .HasMaxLength(40).IsUnicode(true);
        builder.Property(attribution => attribution.Days).HasColumnName("Dias")
            .HasPrecision(10, 4);
        builder.Property(attribution => attribution.Attribution).HasColumnName("Atribucion")
            .HasMaxLength(40).IsUnicode(true);
        builder.Property(attribution => attribution.EvidenceJson).HasColumnName("EvidenciaJson")
            .IsUnicode(true);
        builder.Property(attribution => attribution.CreatedAt).HasColumnName("CreadoEl")
            .HasColumnType("datetime2(0)").HasDefaultValueSql("(sysutcdatetime())");
        builder.Property(attribution => attribution.CreatedByEmployeeId).HasColumnName("CreadoPorEmployeeID");
        builder.Property(attribution => attribution.CreatedByEmail).HasColumnName("CreadoPorEmail")
            .HasMaxLength(300).IsUnicode(true);
        builder.Property(attribution => attribution.ModifiedAt).HasColumnName("ModificadoEl")
            .HasColumnType("datetime2(0)");
        builder.Property(attribution => attribution.ModifiedByEmployeeId).HasColumnName("ModificadoPorEmployeeID");
        builder.Property(attribution => attribution.ModifiedByEmail).HasColumnName("ModificadoPorEmail")
            .HasMaxLength(300).IsUnicode(true);
        builder.Property(attribution => attribution.RowVersion).HasColumnName("RowVersion");

        builder.HasIndex(attribution => new
        {
            attribution.EmployeeId,
            attribution.VinculoLaboralId,
            attribution.EarningPeriodId,
            attribution.OriginType,
            attribution.OriginId,
            attribution.Block
        }).IsUnique().HasDatabaseName("UX_VacFraccAtribucion_OrigenBloque");

        builder.HasIndex(attribution => new
        {
            attribution.EmployeeId,
            attribution.VinculoLaboralId,
            attribution.EarningPeriodId,
            attribution.Attribution
        }).HasDatabaseName("IX_VacFraccAtribucion_Periodo");

        builder.HasOne(attribution => attribution.Policy)
            .WithMany(policy => policy.Attributions)
            .HasForeignKey(attribution => new
            {
                attribution.EmployeeId,
                attribution.VinculoLaboralId,
                attribution.EarningPeriodId
            })
            .HasConstraintName("FK_VacFraccAtribucion_Politica")
            .OnDelete(DeleteBehavior.NoAction);
    }
}

