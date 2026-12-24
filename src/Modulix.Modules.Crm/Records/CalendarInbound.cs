using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Customization;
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

    /// <summary>İmlecin süresi doldu ya da sürüm çakıştı: bu turda yama yapılmaz.</summary>
    Incomplete,

    /// <summary>Çağrı hakkı bitti, okunacak değişiklik kaldı: bu turda yama yapılmaz.</summary>
    Backlog,

    /// <summary>Bağlı olaylar işlendi, oluşturulacak yeni olay kaldı: yazma sürer.</summary>
    NewBacklog,

    /// <summary>Sağlayıcı çağrısı başarısız (<see cref="CalendarInboundResult.Error"/>).</summary>
    Failed,

    /// <summary>Sahibin yetkisiyle çalışılamıyor (üyelik, lisans, tenant): bağlantı bu turda bırakılır.</summary>
    Stopped,

    /// <summary>Modulix takvimi sağlayıcıda yok.</summary>
    CalendarMissing,
}

/// <summary>
/// Bir okuma geçişi: <see cref="CalendarId"/> null ise birincil takvim. <see cref="Untitled"/> doluysa bağı olmayan yeni olaydan aktivite
/// oluşturulur (yalnız Modulix takvimi); <see cref="Cursor"/> geçişin kendi imlecidir.
/// </summary>
internal sealed record CalendarInboundPass(string? CalendarId, DateTimeOffset? Cursor, string? Untitled = null);

internal sealed record CalendarInboundResult(CalendarInboundState State, CalendarCallResult Error = CalendarCallResult.Ok);

/// <summary>
/// Takvimden CRM'e gelen adım: bağı olan olaylardaki değişiklik aktiviteye döner; firma açtıysa Modulix takvimindeki yeni olaydan aktivite
/// oluşur. Önce yalnız kimlik ve damga listelenir, sonra yalnız bağlı ve damgası değişmiş (ya da içeri alınacak) olay tek tek okunur.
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

    /// <summary>Bir turda bir bağlantı için oluşturulan en çok yeni aktivite.</summary>
    public const int MaxNewPerRun = 10;

    /// <summary>İlk okumada ve imleç ilerlerken bırakılan örtüşme.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    public async Task<CalendarInboundResult> ReadAsync(
        Guid tenantId, CalendarConnection connection, ICalendarProvider provider, string accessToken, string busy, CalendarInboundPass pass,
        Func<bool> tryTake, CancellationToken cancellationToken)
    {
        string? calendarId = pass.CalendarId;
        DateTimeOffset startedAt = time.GetUtcNow();
        DateTimeOffset since = pass.Cursor ?? startedAt - Overlap;
        if (pass.Cursor is null)
        {
            // İlk tur yarıda kalsa da başlangıç noktası kaybolmaz.
            await SetCursorAsync(connection.Id, calendarId, since, cancellationToken);
        }

        List<CalendarEventLink> all = await data.Set<CalendarEventLink>().AsNoTracking()
            .Where(l => l.ConnectionId == connection.Id).ToListAsync(cancellationToken);
        // Herhangi bir takvimde bağı olan olaydan (ayrılmış dahil) ikinci aktivite oluşmaz.
        var known = all.Select(l => l.ExternalEventId).ToHashSet(StringComparer.Ordinal);
        // Her geçiş yalnız kendi takviminin bağlarını günceller.
        Dictionary<string, CalendarEventLink> links = all.Where(l => l.ExternalCalendarId == calendarId)
            .GroupBy(l => l.ExternalEventId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool conflicted = false;
        // Yeni olaylar bağlı olanlardan sonra işlenir: oluşturma bağlı olayların okuma hakkını tüketmez.
        var pending = new List<CalendarChange>();
        string? page = null;
        // Görülen en son damga: liste damgaya göre sıralıysa bundan öncekilerin hepsi işlenmiştir.
        DateTimeOffset reached = since;
        // İmleç henüz oluşturulmamış yeni olayın ötesine geçmez.
        DateTimeOffset Safe() => pending.Count > 0 ? pending[0].UpdatedAt ?? since : reached;
        do
        {
            if (!tryTake())
            {
                return await BacklogAsync(connection.Id, calendarId, provider, since, Safe(), conflicted, cancellationToken);
            }

            CalendarChangePage changes = await provider.ListChangesAsync(accessToken, since, page, cancellationToken, calendarId);
            if (changes.Result == CalendarCallResult.CalendarMissing)
            {
                return new CalendarInboundResult(CalendarInboundState.CalendarMissing);
            }

            if (changes.Result == CalendarCallResult.Gone)
            {
                // İmlecin süresi dolmuş: sıfırlanır, sonraki tur yakın geçmişten başlar.
                await SetCursorAsync(connection.Id, calendarId, null, cancellationToken);
                return new CalendarInboundResult(CalendarInboundState.Incomplete);
            }

            if (changes.Result != CalendarCallResult.Ok)
            {
                return new CalendarInboundResult(CalendarInboundState.Failed, changes.Result);
            }

            foreach (CalendarChange change in changes.Changes)
            {
                reached = change.UpdatedAt ?? reached;
                if (!links.TryGetValue(change.Id, out CalendarEventLink? link))
                {
                    // Özel, yinelenen ve eski olay tek okuma hakkı harcamaz.
                    if (pass.Untitled is null || calendarId is null || known.Contains(change.Id) || !seen.Add(change.Id)
                        || !CalendarActivitySource.Importable(
                            change.Cancelled, change.Recurring, change.Restricted, change.Created, connection.ConnectedAt))
                    {
                        continue;
                    }

                    pending.Add(change);
                    continue;
                }

                if (!seen.Add(change.Id) || (change.UpdatedAt is not null && change.UpdatedAt == link.ExternalUpdatedAt))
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
                    return await BacklogAsync(connection.Id, calendarId, provider, since, Safe(), conflicted, cancellationToken);
                }

                CalendarRead read = await provider.GetEventAsync(accessToken, link.ExternalEventId, cancellationToken, calendarId);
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

                // İçeri alınmış olay sonradan özel/gizli yapıldıysa içeriği CRM'e yazılmaz.
                if (link.ExternalCalendarId is not null && external.Restricted)
                {
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                if (external.Recurring)
                {
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                // Eşitlenen alanları son uzlaşmadan beri aynı olan olayda takvim değişmemiştir (ör. yalnız hatırlatıcı): CRM'e yazılmaz.
                string synced = CalendarActivitySource.SyncedHash(external);
                if (synced == link.SyncedFieldsHash)
                {
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken);
                    continue;
                }

                CalendarReverse reverse = CalendarActivitySource.Reverse(row, projected, external);
                if (reverse.Values.Count == 0 && !reverse.Ignored)
                {
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken, synced);
                    continue;
                }

                if (row.Status == ActivityStatus.Completed)
                {
                    await StampAsync(link, updatedAt, clearHash: true, cancellationToken, synced);
                    continue;
                }

                if (hash != link.ContentHash && !(updatedAt > row.UpdatedAt))
                {
                    // CRM daha yeni: bekleyen yama takvimi düzeltir.
                    await StampAsync(link, updatedAt, clearHash: false, cancellationToken, synced);
                    continue;
                }

                if (reverse.Values.Count == 0)
                {
                    await StampAsync(link, updatedAt, clearHash: true, cancellationToken, synced);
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
                        await StampAsync(link, updatedAt, reverse.Ignored, cancellationToken, synced);
                        break;
                    case RecordErrorCode.Conflict:
                        conflicted = true;
                        break;
                    case RecordErrorCode.NoActiveTenant or RecordErrorCode.FeatureNotLicensed:
                        return new CalendarInboundResult(CalendarInboundState.Stopped);
                    default:
                        // Kalıcı ret (izin, doğrulama): takvim CRM değerine döndürülür.
                        await StampAsync(link, updatedAt, clearHash: true, cancellationToken, synced);
                        break;
                }
            }

            page = changes.NextPage;
        }
        while (page is not null);

        // Oluşturulamayan ilk yeni olayın damgası; doluysa imleç bunun ötesine geçmez.
        bool deferred = false;
        DateTimeOffset hold = since;
        if (pass.Untitled is { } untitled && calendarId is not null)
        {
            int created = 0;
            foreach (CalendarChange change in pending)
            {
                if (created >= MaxNewPerRun || !tryTake())
                {
                    hold = deferred ? hold : change.UpdatedAt ?? since;
                    deferred = true;
                    break;
                }

                CalendarRead found = await provider.GetEventAsync(accessToken, change.Id, cancellationToken, calendarId);
                if (found.Result is CalendarCallResult.RateLimited or CalendarCallResult.Unavailable or CalendarCallResult.Forbidden)
                {
                    return new CalendarInboundResult(CalendarInboundState.Failed, found.Result);
                }

                if (found.Event is not { } fresh
                    || CalendarActivitySource.NewActivity(fresh, connection.ConnectedAt, untitled) is not { } values)
                {
                    continue;
                }

                OwnerRunResult<RecordError?> outcome = await CreateAsync(
                    tenantId, connection, provider, busy, calendarId, change.Id, fresh, values, fresh.UpdatedAt ?? change.UpdatedAt,
                    cancellationToken);
                if (!outcome.Ran || outcome.Value?.Code is RecordErrorCode.NoActiveTenant or RecordErrorCode.FeatureNotLicensed)
                {
                    return new CalendarInboundResult(CalendarInboundState.Stopped);
                }

                // Kalıcı ret (doğrulama, zorunlu özel alan): bağ yazılmaz, tur sürer.
                if (outcome.Value is null)
                {
                    created++;
                }
                else if (outcome.Value.Code == RecordErrorCode.Conflict)
                {
                    hold = deferred ? hold : change.UpdatedAt ?? since;
                    deferred = true;
                }
            }
        }

        if (conflicted)
        {
            return new CalendarInboundResult(CalendarInboundState.Incomplete);
        }

        if (deferred)
        {
            if (provider.ChangesOrderedByUpdate && hold > since)
            {
                await SetCursorAsync(connection.Id, calendarId, hold, cancellationToken);
            }

            return new CalendarInboundResult(CalendarInboundState.NewBacklog);
        }

        DateTimeOffset next = startedAt - Overlap;
        if (next > since)
        {
            await SetCursorAsync(connection.Id, calendarId, next, cancellationToken);
        }

        return new CalendarInboundResult(CalendarInboundState.Complete);
    }

    // Aktivite sahibin yetkisiyle boru hattından oluşur; bağ yuva ile aynı kayda eklenir.
    private Task<OwnerRunResult<RecordError?>> CreateAsync(
        Guid tenantId, CalendarConnection connection, ICalendarProvider provider, string busy, string calendarId, string eventId,
        CalendarExternalEvent external, JsonObject values, DateTimeOffset? updatedAt, CancellationToken cancellationToken) =>
        owners.RunAsAsync<RecordError?>(
            CrmModule.ModuleKey, connection.UserId,
            async (services, token) =>
            {
                ChoiceList types = await services.GetRequiredService<IChoiceLists>().GetAsync(CrmModule.Lists.ActivityType, token);
                values["type"] = (types.Find("Meeting") is { Active: true } meeting ? meeting : types.DefaultValue)?.Key;
                values["ownerId"] = connection.UserId.ToString();
                CalendarActivityWriteSlot slot = services.GetRequiredService<CalendarActivityWriteSlot>();
                Func<Activity, CalendarActivityRow> row = CalendarActivitySource.Row.Compile();
                slot.Link = activity => new CalendarEventLink
                {
                    ConnectionId = connection.Id,
                    ActivityId = activity.Id,
                    ExternalCalendarId = calendarId,
                    ExternalEventId = eventId,
                    // Güncel projeksiyonun özeti: olay hemen yeniden yazılmaz.
                    ContentHash = CalendarActivitySource.Project(row(activity), busy) is { } item
                        ? CalendarSynchronizer.Outgoing(provider, tenantId, connection.UserId, item).Hash
                        : string.Empty,
                    SyncedFieldsHash = CalendarActivitySource.SyncedHash(external),
                    PushedAt = time.GetUtcNow(),
                    ExternalUpdatedAt = updatedAt,
                };
                try
                {
                    var command = new RecordCommand(CrmModule.Entities.Activity, null, values) { Reason = UpdateReason };
                    return (await services.GetRequiredService<IRecordPipeline>().CreateAsync(command, token)).Error;
                }
                finally
                {
                    slot.Link = null;
                }
            },
            cancellationToken);

    // Sıralı listede imleç görülen son damgaya ilerler (sınır dahildir); böylece her turda baştan sayfalanmaz.
    private async Task<CalendarInboundResult> BacklogAsync(
        Guid connectionId, string? calendarId, ICalendarProvider provider, DateTimeOffset since, DateTimeOffset reached, bool conflicted,
        CancellationToken cancellationToken)
    {
        if (provider.ChangesOrderedByUpdate && !conflicted && reached > since)
        {
            await SetCursorAsync(connectionId, calendarId, reached, cancellationToken);
        }

        return new CalendarInboundResult(CalendarInboundState.Backlog);
    }

    private Task SetCursorAsync(Guid connectionId, string? calendarId, DateTimeOffset? cursor, CancellationToken cancellationToken)
    {
        IQueryable<CalendarConnection> target = data.Set<CalendarConnection>().Where(c => c.Id == connectionId && c.RevokedAt == null);
        return calendarId is null
            ? target.ExecuteUpdateAsync(s => s.SetProperty(c => c.InboundCursorAt, cursor), cancellationToken)
            : target.ExecuteUpdateAsync(s => s.SetProperty(c => c.ModulixCursorAt, cursor), cancellationToken);
    }

    /// <summary>Damgayı yazar; olay takvimde yeniden göründüyse silinme işareti kalkar.</summary>
    private async Task StampAsync(
        CalendarEventLink link, DateTimeOffset? updatedAt, bool clearHash, CancellationToken cancellationToken, string? synced = null)
    {
        string hash = clearHash ? string.Empty : link.ContentHash;
        string? syncedHash = synced ?? link.SyncedFieldsHash;
        await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteUpdateAsync(
            s => s.SetProperty(l => l.ExternalUpdatedAt, updatedAt).SetProperty(l => l.ContentHash, hash)
                .SetProperty(l => l.SyncedFieldsHash, syncedHash).SetProperty(l => l.DetachedAt, (DateTimeOffset?)null),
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
