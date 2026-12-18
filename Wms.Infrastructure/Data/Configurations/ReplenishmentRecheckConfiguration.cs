using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class ReplenishmentRecheckConfiguration : IEntityTypeConfiguration<ReplenishmentRecheck>
{
    public void Configure(EntityTypeBuilder<ReplenishmentRecheck> builder)
    {
        builder.ToTable("ReplenishmentRechecks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Fact).HasMaxLength(80);
        builder.Property(x => x.CommandUserId).HasMaxLength(DefaultConfiguration.Guid);
        builder.HasIndex(x => new { x.Fact, x.CommandUserId, x.RequestId, x.WarehouseId, x.StockKeepingUnitId })
            .IsUnique().HasDatabaseName(DatabaseObjectNames.ReplenishmentRecheckFactIndex);
        builder.HasIndex(x => new { x.AvailableAtUtc, x.Id }).HasFilter("[ProcessedAtUtc] IS NULL");
    }
}
