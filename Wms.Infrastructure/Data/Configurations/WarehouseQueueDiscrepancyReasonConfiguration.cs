using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class WarehouseQueueDiscrepancyReasonConfiguration : IEntityTypeConfiguration<WarehouseQueueDiscrepancyReason>
{
    public void Configure(EntityTypeBuilder<WarehouseQueueDiscrepancyReason> builder)
    {
        builder.HasKey(reason => reason.Id);
        builder.Property(reason => reason.Name).HasMaxLength(WarehouseQueueDiscrepancyReason.MaximumNameLength).IsRequired();
        builder.Property(reason => reason.OperationalRevision).IsConcurrencyToken();
        builder.ToTable(table => table.HasCheckConstraint("CK_WarehouseQueueDiscrepancyReasons_Applicability",
            "[Applicability] IN (1, 2, 3)"));
    }
}
