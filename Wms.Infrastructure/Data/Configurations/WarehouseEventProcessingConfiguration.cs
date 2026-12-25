using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class WarehouseEventProcessingConfiguration : IEntityTypeConfiguration<WarehouseEventProcessing>
{
    public void Configure(EntityTypeBuilder<WarehouseEventProcessing> builder)
    {
        builder.ToTable("WarehouseEventProcessing", table => table.HasCheckConstraint(
            "CK_WarehouseEventProcessing_FailedAttempts", "[FailedAttempts] >= 0"));
        builder.HasKey(x => new { x.WarehouseEventId, x.HandlerKey })
            .HasName(DatabaseObjectNames.WarehouseEventProcessingPrimaryKey);
        builder.Property(x => x.HandlerKey).HasMaxLength(80).IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(1024);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.AvailableAtUtc, x.WarehouseEventId, x.HandlerKey })
            .HasFilter("[ProcessedAtUtc] IS NULL");
        builder.HasIndex(x => new { x.WarehouseEventId, x.ProcessedAtUtc });
    }
}
