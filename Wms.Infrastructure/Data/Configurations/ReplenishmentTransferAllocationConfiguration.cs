using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class ReplenishmentTransferAllocationConfiguration : IEntityTypeConfiguration<ReplenishmentTransferAllocation>
{
    public void Configure(EntityTypeBuilder<ReplenishmentTransferAllocation> builder)
    {
        builder.HasKey(x => new { x.ReplenishmentTransferId, x.PickingAssemblyId });
        builder.HasOne<PickingAssembly>().WithMany().HasForeignKey(x => x.PickingAssemblyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Quantity).HasPrecision(WarehouseQuantity.Precision, WarehouseQuantity.Scale);
        builder.ToTable("ReplenishmentTransferAllocations", t => t.HasCheckConstraint("CK_ReplenishmentTransferAllocations_Quantity", "[Quantity] > 0"));
    }
}
