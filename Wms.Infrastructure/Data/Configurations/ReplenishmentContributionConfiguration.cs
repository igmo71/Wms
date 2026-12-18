using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class ReplenishmentContributionConfiguration : IEntityTypeConfiguration<ReplenishmentContribution>
{
    public void Configure(EntityTypeBuilder<ReplenishmentContribution> builder)
    {
        builder.HasKey(x => new { x.ReplenishmentTaskId, x.PickingAssemblyId });
        builder.HasOne<PickingAssembly>().WithMany().HasForeignKey(x => x.PickingAssemblyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.OrderedQuantity).HasPrecision(WarehouseQuantity.Precision, WarehouseQuantity.Scale);
        builder.Property(x => x.RemainingQuantity).HasPrecision(WarehouseQuantity.Precision, WarehouseQuantity.Scale);
        builder.ToTable("ReplenishmentContributions", t => t.HasCheckConstraint("CK_ReplenishmentContributions_Quantity",
            "[OrderedQuantity] >= 0 AND [RemainingQuantity] >= 0 AND [RemainingQuantity] <= [OrderedQuantity]"));
    }
}
