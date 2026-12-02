using Ibr.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ibr.Infrastructure.Persistence.Configurations;

public class VacationMasterStateConfiguration : IEntityTypeConfiguration<VacationMasterState>
{
    public void Configure(EntityTypeBuilder<VacationMasterState> builder)
    {
        builder.ToTable("Vacaciones_MasterState");
        builder.HasKey(state => state.EmployeeId).HasName("PK_Vacaciones_MasterState");

        builder.Property(state => state.EmployeeId).HasColumnName("EmployeeID").ValueGeneratedNever();
        builder.Property(state => state.BatchId).HasColumnName("LoteID");
        builder.Property(state => state.AppliedAt).HasColumnName("AplicadoEl").HasColumnType("datetime2");

        builder.HasIndex(state => state.BatchId).HasDatabaseName("IX_Vacaciones_MasterState_LoteID");

        builder.HasOne(state => state.Employee)
            .WithMany()
            .HasForeignKey(state => state.EmployeeId)
            .HasConstraintName("FK_Vacaciones_MasterState_Empleados")
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(state => state.Batch)
            .WithMany(batch => batch.States)
            .HasForeignKey(state => state.BatchId)
            .HasConstraintName("FK_Vacaciones_MasterState_Snapshot")
            .OnDelete(DeleteBehavior.ClientSetNull);
    }
}
