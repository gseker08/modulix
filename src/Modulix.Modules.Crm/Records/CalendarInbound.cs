using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

internal enum CalendarInboundState
{
    /// <summary>Bütün sayfalar ve adaylar işlendi.</summary>
    Complete,

    /// <summary>Çağrı hakkı bitti, imlecin süresi doldu ya da sürüm çakıştı: bu turda yama yapılmaz.</summary>
    Incomplete,

    /// <summary>Sağlayıcı çağrısı başarısız (<see cref="CalendarInboundResult.Error"/>).</summary>
    Failed,

    /// <summary>Sahibin yetkisiyle çalışılamıyor (üyelik, lisans, tenant): bağlantı bu turda bırakılır.</summary>
    Stopped,
}

internal sealed record CalendarInboundResult(CalendarInboundState State, CalendarCallResult Error = CalendarCallResult.Ok);

/// <summary>
/// Takvimden CRM'e gelen adım: yalnız Modulix'in yazdığı (bağı olan) olaylardaki değişiklik aktiviteye döner. Önce yalnız kimlik ve damga
/// listelenir, sonra yalnız bağlı ve damgası değişmiş olay tek tek okunur.
/// <list type="bullet">
///   <item>Aktivite sahibin yetkisiyle (ADR-0072) ve kayıt boru hattından güncellenir; bağ ve imleç teknik alanlardır, doğrudan yazılır.</item>
///   <item>Aktivitenin takvim alanları son yazımdan beri değişmediyse takvim kazanır; değiştiyse son değiştiren. Tamamlanmış aktivitede CRM kazanır.</item>
///   <item>Takvimdeki fark uygulanmıyorsa bağın özeti boşaltılır: yazma adımı olayı CRM değeriyle yeniden yazar.</item>
///   <item>Olay içeriği hiçbir loga ya da hata iletisine yazılmaz.</item>
/// </list>
/// </summary>
internal sealed class CalendarInbound(IModuleData data, IOwnerAuthorityScopes owners, TimeProvider time)
{
    public const string UpdateReason = "crm.calendar-sync.inbound";

    /// <summary>İlk okumada ve imleç ilerlerken bırakılan örtüşme.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    public async Task<CalendarInboundResult> ReadAsync(
        Guid tenantId, CalendarConnection connection, ICalendarProvider provider, string accessToken, string busy, Func<bool> tryTake,
        CancellationToken cancellationToken)
    {
        DateTimeOffset startedAt = time.GetUtcNow();
        DateTimeOffset since = connection.InboundCursorAt ?? startedAt - Overlap;
        if (connection.InboundCursorAt is null)
        {
            // İlk tur yarıda kalsa da başlangıç noktası kaybolmaz.
            await SetCursorAsync(connection.Id, since, cancellationToken);
        }

        Dictionary<string, CalendarEventLink> links = (await data.Set<CalendarEventLink>().AsNoTracking()
                .Where(l => l.ConnectionId == connection.Id).ToListAsync(cancellationToken))
            .GroupBy(l => l.ExternalEventId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool conflicted = false;
        string? page = null;
        do
        {
            if (!tryTake())
            {
                return new CalendarInboundResult(CalendarInboundState.Incomplete);
            }

            CalendarChangePage changes = await provider.ListChangesAsync(accessToken, since, page, cancellationToken);
            if (changes.Result == CalendarCallResult.Gone)
            {
                // İmlecin süresi dolmuş: sıfırlanır, sonraki tur yakın geçmişten başlar.
                await SetCursorAsync(connection.Id, null, cancellationToken);
                return new CalendarInboundResult(CalendarInboundState.Incomplete);
            }

            if (changes.Result != CalendarCallResult.Ok)
            {
                return new CalendarInboundResult(CalendarInboundState.Failed, changes.Result);
            }

            foreach (CalendarChange change in changes.Changes)
            {
                if (!links.TryGetValue(change.Id, out CalendarEventLink? link) || !seen.Add(change.Id)
                    || (change.UpdatedAt is not null && change.UpdatedAt == link.ExternalUpdatedAt))
                {
                    continue;
                }

                // Sürüm, satırdan önce okunur: araya giren değişiklik güncellemede çakışma üretir.
                var current = await data.Set<Activity>().AsNoTracking()
                    .Where(a => a.Id == link.ActivityId).Select(a => new { a.Version, a.TimeZone }).FirstOrDefaultAsync(cancellationToken);
                CalendarActivityRow? row = current is null
                    ? null
                    : await data.Set<Activity>().AsNoTracking()
                        .Where(a => a.Id == link.ActivityId).Select(CalendarActivitySource.Row).FirstOrDefaultAsync(cancellationToken);

                // Silinecek bağlar (aktivite yok, iptal, sorumlusu değişmiş, zamansız) yazma adımınındır.
                if (current is null || row is null || row.Status == ActivityStatus.Cancelled || row.OwnerId != connection.UserId
                    || CalendarActivitySource.Project(row, busy) is not { } projected)
                {
                    continue;
                }

                string hash = CalendarSynchronizer.Outgoing(provider, tenantId, connection.UserId, projected).Hash;
                if (change.Cancelled)
                {
                    await DetachAsync(link, hash, change.UpdatedAt, cancellationToken);
                    continue;
                }

                if (!tryTake())
                {
                    return new CalendarInboundResult(CalendarInboundState.Incomplete);
                }

                CalendarRead read = await provider.GetEventAsync(accessToken, link.ExternalEventId, cancellationToken);
                if (read.Result is CalendarCallResult.RateLimited or CalendarCallResult.Unavailable or CalendarCallResult.Forbidden)
                {
                    return new CalendarInboundResult(CalendarInboundState.Failed, read.Result);
                }

                if (read.Result == CalendarCallResult.Gone)
                {
                    continue;
                }

                // Çözülemeyen ya da reddedilen tek olay turu kilitlemesin: damgalanıp geçilir.
                if (read.Event is not { } external)
                {
                    await StampAsync(link, change.UpdatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                DateTimeOffset? updatedAt = external.UpdatedAt ?? change.UpdatedAt;
                if (external.Cancelled)
                {
                    await DetachAsync(link, hash, updatedAt, cancellationToken);
                    continue;
                }

                if (external.Recurring)
                {
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                CalendarReverse reverse = CalendarActivitySource.Reverse(row, projected, external);
                if (reverse.Values.Count == 0 && !reverse.Ignored)
                {
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                if (row.Status == ActivityStatus.Completed)
                {
                    await StampAsync(link, updatedAt, clearHash: true, cancellationToken);
                    continue;
                }

                if (hash != link.ContentHash && !(updatedAt > row.UpdatedAt))
                {
                    // CRM daha yeni: bekleyen yama takvimi düzeltir.
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                if (reverse.Values.Count == 0)
                {
                    await StampAsync(link, updatedAt, clearHash: true, cancellationToken);
                    continue;
                }

                if (reverse.Values["startAt"] is not null && current.TimeZone is null)
                {
                    reverse.Values["timeZone"] = "UTC";
                }

                var command = new RecordCommand(CrmModule.Entities.Activity, link.ActivityId, reverse.Values, current.Version)
                {
                    Reason = UpdateReason,
                };
                OwnerRunResult<RecordError?> applied = await owners.RunAsAsync(
                    CrmModule.ModuleKey, connection.UserId,
                    async (services, token) => (await services.GetRequiredService<IRecordPipeline>().UpdateAsync(command, token)).Error,
                    cancellationToken);
                if (!applied.Ran)
                {
                    return new CalendarInboundResult(CalendarInboundState.Stopped);
                }

                switch (applied.Value?.Code)
                {
                    case null:
                        await StampAsync(link, updatedAt, reverse.Ignored, cancellationToken);
                        break;
                    case RecordErrorCode.Conflict:
                        conflicted = true;
                        break;
                    case RecordErrorCode.NoActiveTenant or RecordErrorCode.FeatureNotLicensed:
                        return new CalendarInboundResult(CalendarInboundState.Stopped);
                    default:
                        // Kalıcı ret (izin, doğrulama): takvim CRM değerine döndürülür.
                        await StampAsync(link, updatedAt, clearHash: true, cancellationToken);
                        break;
                }
            }

            page = changes.NextPage;
        }
        while (page is not null);

        if (conflicted)
        {
            return new CalendarInboundResult(CalendarInboundState.Incomplete);
        }

        DateTimeOffset next = startedAt - Overlap;
        if (next > since)
        {
            await SetCursorAsync(connection.Id, next, cancellationToken);
        }

        return new CalendarInboundResult(CalendarInboundState.Complete);
    }

    private Task SetCursorAsync(Guid connectionId, DateTimeOffset? cursor, CancellationToken cancellationToken) =>
        data.Set<CalendarConnection>().Where(c => c.Id == connectionId && c.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.InboundCursorAt, cursor), cancellationToken);

    /// <summary>Damgayı yazar; olay takvimde yeniden göründüyse silinme işareti kalkar.</summary>
    private async Task StampAsync(CalendarEventLink link, DateTimeOffset? updatedAt, bool clearHash, CancellationToken cancellationToken)
    {
        string hash = clearHash ? string.Empty : link.ContentHash;
        await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteUpdateAsync(
            s => s.SetProperty(l => l.ExternalUpdatedAt, updatedAt).SetProperty(l => l.ContentHash, hash)
                .SetProperty(l => l.DetachedAt, (DateTimeOffset?)null),
            cancellationToken);
    }

    // Özet şimdiki içeriğe çekilir: yalnız bundan sonraki CRM değişikliği olayı yeniden yazdırır.
    private async Task DetachAsync(CalendarEventLink link, string hash, DateTimeOffset? updatedAt, CancellationToken cancellationToken)
    {
        if (link.DetachedAt is not null)
        {
            await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExternalUpdatedAt, updatedAt), cancellationToken);
            return;
        }

        DateTimeOffset now = time.GetUtcNow();
        await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteUpdateAsync(
            s => s.SetProperty(l => l.DetachedAt, now).SetProperty(l => l.ContentHash, hash)
                .SetProperty(l => l.ExternalUpdatedAt, updatedAt),
            cancellationToken);
    }
}
