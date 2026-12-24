using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class CalendarEventLinkConfiguration : IEntityTypeConfiguration<CalendarEventLink>
{
    public void Configure(EntityTypeBuilder<CalendarEventLink> builder)
    {
        CrmTables.ConfigureCommon(builder, "CalendarEventLinks");
        builder.Property(l => l.ConnectionId).IsRequired();
        builder.Property(l => l.ActivityId).IsRequired();
        builder.Property(l => l.ExternalEventId).HasMaxLength(CalendarEventLink.ExternalEventIdMaxLength).IsUnicode(false).IsRequired();
        builder.Property(l => l.ContentHash).HasMaxLength(CalendarEventLink.ContentHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(l => l.PushedAt).IsRequired();
        builder.Property(l => l.SyncedFieldsHash).HasMaxLength(CalendarEventLink.ContentHashLength).IsUnicode(false);
        builder.Property(l => l.ExternalCalendarId).HasMaxLength(CalendarConnection.CalendarIdMaxLength).IsUnicode(false);
        // Modulix takviminden alınan bir olay bağlantı başına yalnız bir aktiviteye bağlanır.
        builder.HasIndex(l => new { l.TenantId, l.ConnectionId, l.ExternalEventId }).IsUnique().HasFilter("[ExternalCalendarId] IS NOT NULL")
            .HasDatabaseName("UX_CalendarEventLinks_ModulixEvent");
        builder.HasIndex(l => new { l.TenantId, l.ConnectionId, l.ActivityId }).IsUnique().HasDatabaseName("UX_CalendarEventLinks_Activity");
    }
}
