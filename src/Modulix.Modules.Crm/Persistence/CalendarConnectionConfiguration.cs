using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class CalendarConnectionConfiguration : IEntityTypeConfiguration<CalendarConnection>
{
    public void Configure(EntityTypeBuilder<CalendarConnection> builder)
    {
        CrmTables.ConfigureCommon(builder, "CalendarConnections");
        builder.Property(c => c.UserId).IsRequired();
        builder.Property(c => c.MembershipId).IsRequired();
        builder.Property(c => c.Provider).HasMaxLength(CalendarConnection.ProviderMaxLength).IsUnicode(false).IsRequired();
        builder.Property(c => c.AccountEmail).HasMaxLength(CalendarConnection.AccountEmailMaxLength).IsRequired();
        builder.Property(c => c.ProtectedRefreshToken);
        builder.Property(c => c.Scopes).HasMaxLength(CalendarConnection.ScopesMaxLength).IsRequired();
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(CalendarConnection.StatusMaxLength).IsRequired();
        builder.Property(c => c.ConnectedAt).IsRequired();
        builder.Property(c => c.LastError).HasMaxLength(CalendarConnection.LastErrorMaxLength).IsUnicode(false);
        builder.Property(c => c.ConnectNonce).IsRequired();
        builder.Property(c => c.ModulixCalendarId).HasMaxLength(CalendarConnection.CalendarIdMaxLength).IsUnicode(false);
        builder.Property(c => c.LastSyncError).HasMaxLength(CalendarConnection.LastErrorMaxLength).IsUnicode(false);
        // Üyeliğe bileşik yabancı anahtarın dizini (anahtarın kendisi migration'da).
        builder.HasIndex(c => new { c.TenantId, c.MembershipId }).HasDatabaseName("IX_CalendarConnections_Membership");
        // Kullanıcı başına aynı anda tek etkin (kesilmemiş) bağlantı olur.
        builder.HasIndex(c => new { c.TenantId, c.UserId }).IsUnique().HasFilter("[RevokedAt] IS NULL").HasDatabaseName("UX_CalendarConnections_ActiveUser");
        // Aynı bağlanma durumu (nonce) bir kez kullanılır; yarışı bu dizin keser.
        builder.HasIndex(c => new { c.TenantId, c.ConnectNonce }).IsUnique().HasDatabaseName("UX_CalendarConnections_Nonce");
    }
}
