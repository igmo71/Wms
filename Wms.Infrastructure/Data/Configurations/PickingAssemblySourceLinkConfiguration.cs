using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class PickingAssemblySourceLinkConfiguration
    : IEntityTypeConfiguration<PickingAssemblySourceLink>
{
    public void Configure(EntityTypeBuilder<PickingAssemblySourceLink> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PlanSourceSnapshotJson).IsRequired();
        builder.Property(x => x.AttachedBy).HasMaxLength(DefaultConfiguration.Guid).IsRequired();
        builder.Property(x => x.DetachedBy).HasMaxLength(DefaultConfiguration.Guid);
        builder.Property(x => x.LastStartError).HasMaxLength(2000);
        builder.Property(x => x.LastReturnError).HasMaxLength(2000);
        builder.ToTable(table => table.HasCheckConstraint("CK_PickingAssemblySourceLinks_StartExchangeChronology", """
            ([StartPatchConfirmedAtUtc] IS NULL OR ([StartPatchRequestedAtUtc] IS NOT NULL
                AND [StartPatchConfirmedAtUtc] >= [StartPatchRequestedAtUtc]))
            AND ([StartPostRequestedAtUtc] IS NULL OR ([StartPatchConfirmedAtUtc] IS NOT NULL
                AND [StartPostRequestedAtUtc] >= [StartPatchConfirmedAtUtc]))
            AND ([StartPostAcceptedAtUtc] IS NULL OR ([StartPostRequestedAtUtc] IS NOT NULL
                AND [StartPostAcceptedAtUtc] >= [StartPostRequestedAtUtc]))
            AND ([StartConfirmedAtUtc] IS NULL OR [StartPostAcceptedAtUtc] IS NULL
                OR [StartConfirmedAtUtc] >= [StartPostAcceptedAtUtc])
            """));
        builder.ToTable(table => table.HasCheckConstraint("CK_PickingAssemblySourceLinks_ReturnExchangeChronology", """
            ([ReturnPostRequestedAtUtc] IS NULL OR ([ReturnPatchConfirmedAtUtc] IS NOT NULL
                AND [ReturnPostRequestedAtUtc] >= [ReturnPatchConfirmedAtUtc]))
            AND ([ReturnPostAcceptedAtUtc] IS NULL OR ([ReturnPostRequestedAtUtc] IS NOT NULL
                AND [ReturnPostAcceptedAtUtc] >= [ReturnPostRequestedAtUtc]))
            AND ([ReturnPostConfirmedAtUtc] IS NULL OR [ReturnPostAcceptedAtUtc] IS NULL
                OR [ReturnPostConfirmedAtUtc] >= [ReturnPostAcceptedAtUtc])
            """));
        builder.HasIndex(x => x.ShippingOrderId).IsUnique()
            .HasFilter("[DetachedAtUtc] IS NULL")
            .HasDatabaseName(DatabaseObjectNames.PickingAssemblyActiveSourceIndex);
        builder.HasIndex(x => x.PickingAssemblyId);
        builder.HasOne(x => x.ShippingOrder).WithMany()
            .HasForeignKey(x => x.ShippingOrderId).OnDelete(DeleteBehavior.Restrict);
    }
}
