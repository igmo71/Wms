using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class WarehouseEventConfiguration : IEntityTypeConfiguration<WarehouseEvent>
{
    public void Configure(EntityTypeBuilder<WarehouseEvent> builder)
    {
        builder.ToTable("WarehouseEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EventType).HasMaxLength(100).IsRequired();
        builder.Property(x => x.SourceCommandType).HasMaxLength(100).IsRequired();
        builder.Property(x => x.SourceUserId).HasMaxLength(DefaultConfiguration.Guid).IsRequired();
        builder.HasIndex(x => new
        {
            x.EventType, x.SourceCommandType, x.SourceUserId, x.SourceRequestId,
            x.WarehouseId, x.StockKeepingUnitId
        }).IsUnique().HasFilter(null).HasDatabaseName(DatabaseObjectNames.WarehouseEventFactIndex);
        builder.HasMany(x => x.Processings).WithOne(x => x.WarehouseEvent)
            .HasForeignKey(x => x.WarehouseEventId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Processings).HasField("_processings")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
