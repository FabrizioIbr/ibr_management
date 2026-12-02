using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationDefinitionConfiguration : IEntityTypeConfiguration<VacationDefinition>
{
    public void Configure(EntityTypeBuilder<VacationDefinition> builder)
    {
        builder.ToTable("Vacaciones_Definitions");
        builder.HasKey(definition => definition.DefinitionId).HasName("PK_Vacaciones_Definitions");
        builder.Property(definition => definition.DefinitionId).HasColumnName("DefinitionID").ValueGeneratedNever();
        builder.Property(definition => definition.Code).HasMaxLength(100).IsUnicode(false);
        builder.Property(definition => definition.Name).HasMaxLength(200);
        builder.Property(definition => definition.VacationTypeCode).HasMaxLength(100).IsUnicode(false);
        builder.Property(definition => definition.VacationTypeName).HasMaxLength(200);
        builder.Property(definition => definition.LastSyncAt);
    }
}
