using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Bildirimdeki kanal başvurusu: Google'da kanal kimliği, Microsoft'ta abonelik kimliği ve geri gönderilen sır.</summary>
internal sealed record CalendarNotification(string Reference, string Secret);

/// <summary>
/// Sağlayıcı bildirimini işaretler: kanalı ve sırrı doğrular, bağlantıya yalnız "değişiklik var" damgası yazar. Sağlayıcıyı çağırmaz, aktivite
/// yazmaz. Tanınmayan kanal ve yanlış sır sessizce yok sayılır.
/// </summary>
internal sealed class CalendarNotifications(IModuleData data, TimeProvider time)
{
    /// <summary>Bildirim bekleyen, etkin ve son <paramref name="minGap"/> içinde denenmemiş bağlantılar.</summary>
    public Task<List<Guid>> PendingAsync(TimeSpan minGap, CancellationToken cancellationToken)
    {
        DateTimeOffset latest = time.GetUtcNow() - minGap;
        return data.Set<CalendarConnection>().AsNoTracking()
            .Where(c => c.NotifiedAt != null && c.RevokedAt == null && c.Status == CalendarConnectionStatus.Active
                && (c.LastSyncAttemptAt == null || c.LastSyncAttemptAt <= latest))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task AcceptAsync(string provider, IReadOnlyList<CalendarNotification> notifications, CancellationToken cancellationToken)
    {
        bool google = provider == GoogleCalendarOAuthClient.ProviderKey;
        foreach (CalendarNotification notification in notifications)
        {
            string reference = notification.Reference;
            IQueryable<CalendarChannel> channels = data.Set<CalendarChannel>().AsNoTracking();
            channels = google
                ? channels.Where(c => c.ChannelId == reference)
                : channels.Where(c => c.ExternalResourceId == reference);
            var channel = await channels.Select(c => new { c.ConnectionId, c.SecretHash }).FirstOrDefaultAsync(cancellationToken);
            if (channel?.SecretHash is not { } expected || !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(CalendarProviderSupport.Sha256(notification.Secret))))
            {
                continue;
            }

            // Bekleyen damga varsa yeniden yazılmaz: eşitleme takvimi damgayı temizledikten sonra okur.
            DateTimeOffset now = time.GetUtcNow();
            await data.Set<CalendarConnection>()
                .Where(c => c.Id == channel.ConnectionId && c.Provider == provider && c.RevokedAt == null && c.NotifiedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NotifiedAt, now), cancellationToken);
        }
    }
}
