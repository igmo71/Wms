using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class OneCNotificationConfiguration : IEntityTypeConfiguration<OneCNotification>
{
    public void Configure(EntityTypeBuilder<OneCNotification> builder)
    {
        builder.HasKey(x => new { x.Resource, x.RefKey });
        builder.Property(x => x.Resource).HasMaxLength(OneCNotification.ResourceLimit);
        builder.HasIndex(x => new { x.AvailableAtUtc, x.FirstPendingAtUtc })
            .HasFilter("[AvailableAtUtc] IS NOT NULL");
        builder.ToTable("OneCNotifications", table =>
        {
            table.HasCheckConstraint("CK_OneCNotifications_Identity",
                "LEN([Resource]) > 0 AND [RefKey] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_OneCNotifications_Claim",
                "[FirstPendingAtUtc] <= [LastReceivedAtUtc] AND ([ReceivedDuringClaim] = 0 OR [ClaimId] IS NOT NULL)");
            table.HasCheckConstraint("CK_OneCNotifications_Retry", """
                ([Failure] IS NULL AND [FailedAttempts] = 0 AND [LastErrorAtUtc] IS NULL AND [AvailableAtUtc] IS NOT NULL)
                OR ([Failure] IS NOT NULL AND [FailedAttempts] > 0 AND [LastErrorAtUtc] IS NOT NULL
                    AND (([Failure] IN (0,1,2) AND [AvailableAtUtc] IS NOT NULL)
                        OR ([Failure] = 3 AND [AvailableAtUtc] IS NULL AND [ClaimId] IS NULL)))
                """);
        });
    }
}
