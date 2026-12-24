using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wms.Domain;

namespace Wms.Data.Configurations;

internal sealed class WarehouseEventCalendarConfiguration : IEntityTypeConfiguration<WarehouseEventCalendar>
{
    public void Configure(EntityTypeBuilder<WarehouseEventCalendar> builder)
    {
        builder.ToTable("WarehouseEventCalendars");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(32);
        builder.Property(x => x.LastLocalDate).HasColumnType("date");
        builder.Property(x => x.RowVersion).IsRowVersion();
    }
}
