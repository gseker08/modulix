using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class CalendarChannelConfiguration : IEntityTypeConfiguration<CalendarChannel>
{
    public void Configure(EntityTypeBuilder<CalendarChannel> builder)
    {
        CrmTables.ConfigureCommon(builder, "CalendarChannels");
        builder.Property(c => c.ConnectionId).IsRequired();
        builder.Property(c => c.CalendarId).HasMaxLength(CalendarConnection.CalendarIdMaxLength).IsUnicode(false);
        builder.Property(c => c.ChannelId).HasMaxLength(CalendarChannel.ChannelIdMaxLength).IsUnicode(false).IsRequired();
        builder.Property(c => c.ExternalResourceId).HasMaxLength(CalendarChannel.ExternalResourceIdMaxLength).IsUnicode(false);
        builder.Property(c => c.SecretHash).HasMaxLength(CalendarChannel.SecretHashLength).IsFixedLength().IsUnicode(false);
        builder.Property(c => c.ExpiresAt).IsRequired();
        builder.HasIndex(c => new { c.TenantId, c.ChannelId }).IsUnique().HasDatabaseName("UX_CalendarChannels_Channel");
        // Birincil takvim (null) da tektir: süzgeç yok.
        builder.HasIndex(c => new { c.TenantId, c.ConnectionId, c.CalendarId }).IsUnique().HasFilter(null)
            .HasDatabaseName("UX_CalendarChannels_Calendar");
        builder.HasIndex(c => new { c.TenantId, c.ExternalResourceId }).HasDatabaseName("IX_CalendarChannels_Resource");
    }
}
