using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).HasMaxLength(DefaultConfiguration.Name);
        builder.Property(x => x.DeletionMark).IsConcurrencyToken();
        builder.Property(x => x.IsActive).IsConcurrencyToken();
        builder.Property(x => x.Type).IsConcurrencyToken();
        builder.ToTable(table => table.HasCheckConstraint(
            "CK_Warehouses_OperationalType",
            "([Type] IS NULL AND [IsActive] = 0) OR ([Type] IS NOT NULL AND [Type] IN (1, 2))"));

        builder.Navigation(x => x.Zones)
            .HasField("_zones")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Navigation(x => x.StorageLocations)
            .HasField("_storageLocations")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
