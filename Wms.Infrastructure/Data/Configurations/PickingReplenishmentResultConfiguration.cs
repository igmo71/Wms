using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class PickingReplenishmentResultConfiguration : IEntityTypeConfiguration<PickingReplenishmentResult>
{
    public void Configure(EntityTypeBuilder<PickingReplenishmentResult> builder)
    {
        builder.HasKey(x => new { x.PickingAssemblyId, x.StockKeepingUnitId });
        builder.HasOne<PickingAssembly>().WithMany().HasForeignKey(x => x.PickingAssemblyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockKeepingUnit>().WithMany().HasForeignKey(x => x.StockKeepingUnitId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReplenishmentTask>().WithMany().HasForeignKey(x => x.ReplenishmentTaskId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
