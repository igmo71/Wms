using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class OperatorTransitLocationConfiguration : IEntityTypeConfiguration<OperatorTransitLocation>
{
    public void Configure(EntityTypeBuilder<OperatorTransitLocation> builder)
    {
        builder.HasKey(x => new { x.WarehouseId, x.UserId })
            .HasName(DatabaseObjectNames.OperatorTransitLocationsPrimaryKey);

        // Keep the Identity foreign key type and bound the stored key to WMS command user IDs.
        builder.Property(x => x.UserId).HasColumnType("nvarchar(450)");
        builder.ToTable("OperatorTransitLocations", table => table.HasCheckConstraint(
            "CK_OperatorTransitLocations_UserIdLength",
            $"DATALENGTH([UserId]) BETWEEN 2 AND {OperatorTransitLocation.MaximumUserIdLength * 2}"));

        builder.HasIndex(x => x.StorageLocationId)
            .IsUnique()
            .HasDatabaseName(DatabaseObjectNames.OperatorTransitLocationsStorageLocationIndex);

        builder.HasOne<Warehouse>().WithMany()
            .HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StorageLocation>().WithMany()
            .HasForeignKey(x => x.StorageLocationId).OnDelete(DeleteBehavior.Restrict);
    }
}
