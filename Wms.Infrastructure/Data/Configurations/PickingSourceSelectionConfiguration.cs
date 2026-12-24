using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Common;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class PickingSourceSelectionConfiguration : IEntityTypeConfiguration<PickingSourceSelection>
{
    public void Configure(EntityTypeBuilder<PickingSourceSelection> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(DefaultConfiguration.Guid).IsRequired();
        builder.Property(x => x.ExpirationDate).HasColumnType("date");
        builder.Property(x => x.SelectedQuantity).HasPrecision(WarehouseQuantity.Precision, WarehouseQuantity.Scale);
        builder.Property(x => x.ExpectedPhysicalQuantity).HasPrecision(WarehouseQuantity.Precision, WarehouseQuantity.Scale);
        builder.HasOne<PickingAssembly>().WithMany().HasForeignKey(x => x.PickingAssemblyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StorageLocation>().WithMany().HasForeignKey(x => x.StorageLocationId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockKeepingUnit>().WithMany().HasForeignKey(x => x.StockKeepingUnitId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t => t.HasCheckConstraint("CK_PickingSourceSelections_Quantity",
            "[SelectedQuantity] > 0 AND [ExpectedPhysicalQuantity] >= 0 AND [OperationalRevision] >= 0"));
    }
}
