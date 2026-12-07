using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class CalendarFeedConfiguration : IEntityTypeConfiguration<CalendarFeed>
{
    public void Configure(EntityTypeBuilder<CalendarFeed> builder)
    {
        CrmTables.ConfigureCommon(builder, "CalendarFeeds");
        builder.Property(f => f.UserId).IsRequired();
        builder.Property(f => f.TokenHash).HasMaxLength(CalendarFeed.TokenHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(f => f.ExpiresAt).IsRequired();
        builder.HasIndex(f => new { f.TenantId, f.TokenHash }).IsUnique().HasDatabaseName("UX_CalendarFeeds_Token");
        // Kullanıcı başına aynı anda tek etkin (iptal edilmemiş) bağlantı olur.
        builder.HasIndex(f => new { f.TenantId, f.UserId }).IsUnique().HasFilter("[RevokedAt] IS NULL").HasDatabaseName("UX_CalendarFeeds_ActiveUser");
    }
}
