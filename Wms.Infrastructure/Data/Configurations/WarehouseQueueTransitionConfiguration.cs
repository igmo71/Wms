using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class WarehouseQueueTransitionConfiguration : IEntityTypeConfiguration<WarehouseQueueTransition>
{
    public void Configure(EntityTypeBuilder<WarehouseQueueTransition> builder)
    {
        builder.HasKey(transition => transition.Id);
        builder.Property(transition => transition.CycleNumber).HasDefaultValue(1);
        builder.Property(transition => transition.SessionUserId).HasMaxLength(DefaultConfiguration.Guid).IsRequired();
        builder.Property(transition => transition.OperatorUserId).HasMaxLength(DefaultConfiguration.Guid).IsRequired();
        builder.Property(transition => transition.RequestHash).HasMaxLength(DefaultConfiguration.Fingerprint).IsFixedLength().IsRequired();
        builder.Property(transition => transition.ReviewedSourceJson).IsRequired();
        builder.Property(transition => transition.TargetJson).IsRequired();
        builder.Property(transition => transition.LastError).HasMaxLength(WarehouseQueueTransition.MaximumErrorLength);
        builder.Property(transition => transition.OperationalRevision).IsConcurrencyToken();
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(transition => transition.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(transition => new { transition.Kind, transition.RefKey, transition.CycleNumber, transition.Action }).IsUnique();
        builder.HasIndex(transition => new { transition.SessionUserId, transition.Action, transition.RequestId }).IsUnique();
        builder.HasIndex(transition => new { transition.Kind, transition.RefKey }).IsUnique()
            .HasFilter("[ConfirmedAtUtc] IS NULL");
        builder.ToTable(table =>
        {
            table.HasCheckConstraint("CK_WarehouseQueueTransitions_Milestones", """
                [Kind] IN (0, 1) AND [Action] IN (1, 2) AND [OperationalRevision] >= 0 AND [CycleNumber] >= 1
                AND [UpdatedAtUtc] >= [CreatedAtUtc]
                AND ([PatchRequestedAtUtc] IS NULL OR [PatchRequestedAtUtc] BETWEEN [CreatedAtUtc] AND [UpdatedAtUtc])
                AND ([PatchConfirmedAtUtc] IS NULL OR ([PatchRequestedAtUtc] IS NOT NULL
                    AND [PatchConfirmedAtUtc] BETWEEN [PatchRequestedAtUtc] AND [UpdatedAtUtc]))
                AND ([PostRequestedAtUtc] IS NULL OR ([PatchConfirmedAtUtc] IS NOT NULL
                    AND [PostRequestedAtUtc] BETWEEN [PatchConfirmedAtUtc] AND [UpdatedAtUtc]))
                AND (([PostAcceptedAtUtc] IS NULL AND [PostStatusCode] IS NULL)
                    OR ([PostAcceptedAtUtc] IS NOT NULL AND [PostRequestedAtUtc] IS NOT NULL
                    AND [PostAcceptedAtUtc] BETWEEN [PostRequestedAtUtc] AND [UpdatedAtUtc]
                    AND [PostStatusCode] IS NOT NULL AND [PostStatusCode] BETWEEN 200 AND 299))
                AND (([ConfirmedAtUtc] IS NULL AND [ConfirmedSourceJson] IS NULL)
                    OR ([ConfirmedAtUtc] IS NOT NULL AND [PostAcceptedAtUtc] IS NOT NULL
                    AND [ConfirmedAtUtc] BETWEEN [PostAcceptedAtUtc] AND [UpdatedAtUtc]
                    AND [ConfirmedSourceJson] IS NOT NULL))
                """);
            table.HasCheckConstraint("CK_WarehouseQueueTransitions_Stage", """
                ([Stage] = 1 AND [PatchRequestedAtUtc] IS NULL)
                OR ([Stage] = 2 AND [PatchRequestedAtUtc] IS NOT NULL AND [PatchConfirmedAtUtc] IS NULL)
                OR ([Stage] = 3 AND [PatchConfirmedAtUtc] IS NOT NULL AND [PostRequestedAtUtc] IS NULL)
                OR ([Stage] = 4 AND [PostRequestedAtUtc] IS NOT NULL AND [PostAcceptedAtUtc] IS NULL)
                OR ([Stage] = 5 AND [PostAcceptedAtUtc] IS NOT NULL AND [ConfirmedAtUtc] IS NULL)
                OR ([Stage] = 6 AND [ConfirmedAtUtc] IS NOT NULL AND [LastError] IS NULL)
                OR ([Stage] = 7 AND [ConfirmedAtUtc] IS NULL AND [LastError] IS NOT NULL)
                """);
        });
    }
}
