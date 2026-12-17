using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class ReplenishmentCancellationWaitConfiguration : IEntityTypeConfiguration<ReplenishmentCancellationWait>
{
    public void Configure(EntityTypeBuilder<ReplenishmentCancellationWait> builder)
    {
        builder.ToTable("ReplenishmentCancellationWaits");
        builder.HasKey(x => new { x.PickingAssemblyId, x.ReplenishmentSourceCycleId });
        builder.HasOne<PickingAssembly>().WithMany().HasForeignKey(x => x.PickingAssemblyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Cycle).WithMany().HasForeignKey(x => x.ReplenishmentSourceCycleId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
