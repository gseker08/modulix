using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Lifecycle;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// CRM aktivitelerini bağlı harici takvime (Google ya da Microsoft) yazar (<see cref="CalendarSyncJob"/>). CRM kaynaktır; takvimden yalnız firma
/// açtıysa bağı olan olaylar ve (ayrı ayarla) Modulix takvimindeki yeni olaylar okunur (<see cref="CalendarInbound"/>, yazmadan önce).
/// <list type="bullet">
///   <item>Bağlar teknik eşlemedir, kayıt boru hattına girmez: ekleme değişiklik izleyicisine (zamanlayıcı kaydeder), silme ve güncelleme doğrudan.</item>
///   <item>Bağlantının "yeniden bağlan" durumuna alınması ve üyelik bitince kesilmesi boru hattından geçer (denetim kaydı yazılır).</item>
///   <item>Erişim belirteci yalnız yerel değişkendedir; hata yalnız sabit kodla saklanır.</item>
///   <item>Bağlantı kesilince sağlayıcıdaki olaylar kalır.</item>
/// </list>
/// </summary>
internal sealed class CalendarSynchronizer(
    IModuleData data, IRecordPipeline pipeline, CalendarConnectionWriteSlot slot, ITenantSettingReader settings, ITenantMembers members,
    IRecipientLanguage languages, IDataProtectionProvider protection, IEnumerable<ICalendarProvider> providers, TimeProvider time,
    CalendarInbound inbound, IConfiguration configuration, ILogger<CalendarSynchronizer> log)
{
    public const int MaxCallsPerConnection = 50;
    public const int MaxCallsPerRun = 500;
    public const string ReconnectRequiredReason = "crm.calendar-sync.reconnect-required";

    public const string InvalidGrantError = "invalid-grant";
    public const string TokenUnreadableError = "token-unreadable";
    public const string TokenRefreshError = "token-refresh-failed";
    public const string RateLimitedError = "rate-limited";
    public const string UnavailableError = "provider-unavailable";
    public const string EventRejectedError = "event-rejected";
    public const string ForbiddenError = "provider-forbidden";
    public const string InboundReadError = "inbound-read-failed";
    public const string InboundBacklogError = "inbound-backlog";
    public const string CalendarCreateError = "modulix-calendar-failed";
    public const string CalendarMissingError = "modulix-calendar-missing";

    /// <summary>Bir aşamada (silme, yama, ekleme) art arda bu kadar olay reddedilirse o turda yalnız o aşama bırakılır.</summary>
    private const int MaxConsecutiveRejections = 5;

    private static readonly TimeSpan MaxRunDuration = TimeSpan.FromSeconds(120);

    private static readonly TimeSpan WatchLifetime = TimeSpan.FromDays(3);

    private static readonly TimeSpan WatchRenewBefore = TimeSpan.FromHours(24);

    /// <summary>Kurulamayan abonelik yenileme eşiğinin bu kadar üstünde bir süre alır: bu süre sonra yeniden denenir.</summary>
    private static readonly TimeSpan WatchRetryDelay = TimeSpan.FromHours(1);

    /// <param name="only">
    /// Doluysa yalnız bu bağlantılar eşitlenir (anlık bildirim işi): genel temizlik yapılmaz, abonelik kurulmaz ve yenilenmez.
    /// </param>
    public async Task<CalendarSyncRun> RunAsync(
        Guid tenantId, CancellationToken cancellationToken, IReadOnlyCollection<Guid>? only = null)
    {
        // Kesilmiş bağlantıların bağları (ör. tur sürerken kesilen) temizlenir. Modulix takvimi bağları kalır: aynı hesap yeniden
        // bağlanınca devralınır (yoksa içeri alınmış aktivite birincil takvime kopyalanırdı).
        var revokedIds = data.Set<CalendarConnection>().Where(c => c.RevokedAt != null).Select(c => c.Id);
        if (only is null)
        {
            await data.Set<CalendarEventLink>()
                .Where(l => revokedIds.Contains(l.ConnectionId) && l.ExternalCalendarId == null).ExecuteDeleteAsync(cancellationToken);
            await data.Set<CalendarChannel>().Where(c => revokedIds.Contains(c.ConnectionId)).ExecuteDeleteAsync(cancellationToken);
        }

        bool enabled = string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncEnabled, cancellationToken), "true", StringComparison.OrdinalIgnoreCase);

        bool readBack = enabled && string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncInboundEnabled, cancellationToken), "true",
            StringComparison.OrdinalIgnoreCase);
        if (only is not null && !readBack)
        {
            return new CalendarSyncRun(0, 0, 0, 0);
        }

        if (!readBack)
        {
            // Gelen yön yeniden açılınca kapalıyken yapılan değişiklikler taranmaz.
            await data.Set<CalendarConnection>().Where(c => c.InboundCursorAt != null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.InboundCursorAt, (DateTimeOffset?)null), cancellationToken);
            await data.Set<CalendarConnection>().Where(c => c.ModulixCursorAt != null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.ModulixCursorAt, (DateTimeOffset?)null), cancellationToken);
            // Anlık bildirim yalnız gelen yön açıkken vardır.
            await data.Set<CalendarChannel>().ExecuteDeleteAsync(cancellationToken);
            await data.Set<CalendarConnection>().Where(c => c.NotifiedAt != null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NotifiedAt, (DateTimeOffset?)null), cancellationToken);
        }

        // Abonelik yalnız olağan turda ve geçerli dış adres varken kurulur.
        string? publicBaseUrl = null;
        if (only is null && readBack)
        {
            publicBaseUrl = CalendarPublicBaseUrl.Resolve(configuration, out bool invalidUrl);
            if (invalidUrl)
            {
                log.LogWarning("{Setting} geçersiz (mutlak https adresi olmalı); anlık takvim bildirimi kapalı.", CalendarPublicBaseUrl.Key);
            }
        }

        bool creates = readBack && string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncInboundCreateEnabled, cancellationToken), "true",
            StringComparison.OrdinalIgnoreCase);

        // En uzun süredir denenmeyen önce (hiç denenmemiş en başta): sınıra takılan tur diğerlerini aç bırakmaz.
        IQueryable<CalendarConnection> candidates = data.Set<CalendarConnection>().AsNoTracking().Where(c => c.RevokedAt == null);
        if (only is not null)
        {
            candidates = candidates.Where(c => only.Contains(c.Id));
        }

        var connections = await candidates
            .OrderBy(c => c.LastSyncAttemptAt).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var run = new Totals();
        var budget = new CallBudget(time, time.GetUtcNow().Add(MaxRunDuration));
        string? busy = null;
        string? untitled = null;
        // Yeni bağlar tur sonunda izleyiciye eklenir: araya giren boru hattı kaydı (ya da geri alınması) bekleyen bağları etkilemez.
        var added = new List<CalendarEventLink>();
        var channels = new List<CalendarChannel>();
        foreach (CalendarConnection connection in connections)
        {
            try
            {
                if (!await members.IsActiveMemberAsync(connection.UserId, cancellationToken))
                {
                    await DisconnectAsync(connection.Id, cancellationToken);
                    run.Disconnected++;
                    continue;
                }

                // Tanınmayan ya da yapılandırılmamış sağlayıcının bağlantısı atlanır.
                ICalendarProvider? provider = providers.FirstOrDefault(p => p.Key == connection.Provider);
                // Bütçe tükendiyse bildirim damgası kalır: bağlantı sonraki turda işlenir.
                if (budget.Exhausted)
                {
                    continue;
                }

                if (!enabled || provider is not { IsConfigured: true } || connection.Status != CalendarConnectionStatus.Active
                    || !await members.HasPermissionAsync(connection.UserId, CrmModule.Permissions.ActivitiesRead, cancellationToken))
                {
                    // İşlenemeyecek bağlantının damgası kalırsa bildirim işi onu her turda yeniden yükler.
                    await ClearNotificationAsync(connection, cancellationToken);
                    continue;
                }

                busy ??= (await languages.ForExternalAsync(cancellationToken)).Get("crm.calendar-feed.busy");
                if (creates)
                {
                    untitled ??= (await languages.ForExternalAsync(cancellationToken)).Get("crm.calendar-sync.untitled");
                }

                budget.StartConnection();
                var links = new List<CalendarEventLink>();
                await SyncAsync(
                    tenantId, connection, provider, busy, readBack, untitled, publicBaseUrl, budget, run, links, channels, cancellationToken);
                added.AddRange(links);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Bir bağlantının hatası diğerlerini durdurmaz. İleti belirteç ya da sağlayıcı gövdesi taşıyabilir: yalnız tür adı yazılır.
                log.LogWarning("Takvim bağlantısı {ConnectionId} eşitlenemedi ({ErrorType}).", connection.Id, exception.GetType().Name);

                // Geri alınan işlemin izleyicide kalan yarım değişiklikleri tur sonu kaydını bozmasın.
                data.Set<CalendarConnection>().GetService<ICurrentDbContext>().Context.ChangeTracker.Clear();
                run.Failed++;
                await TouchAsync(connection.Id, cancellationToken);
            }
        }

        data.Set<CalendarEventLink>().AddRange(added);
        data.Set<CalendarChannel>().AddRange(channels);
        return new CalendarSyncRun(run.Events, run.Disconnected, run.NeedsReconnect, run.Failed);
    }

    /// <summary>Damga yalnız okunan değer duruyorsa temizlenir.</summary>
    private async Task ClearNotificationAsync(CalendarConnection connection, CancellationToken cancellationToken)
    {
        if (connection.NotifiedAt is { } notifiedAt)
        {
            await data.Set<CalendarConnection>().Where(c => c.Id == connection.Id && c.NotifiedAt == notifiedAt)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.NotifiedAt, (DateTimeOffset?)null), cancellationToken);
        }
    }

    private async Task SyncAsync(
        Guid tenantId, CalendarConnection connection, ICalendarProvider provider, string busy, bool readBack, string? untitled,
        string? publicBaseUrl, CallBudget budget, Totals run, List<CalendarEventLink> added, List<CalendarChannel> channels,
        CancellationToken cancellationToken)
    {
        // Ayardan ve kapsamdan bağımsız: fark hesaplanmadan ve takvim okunmadan önce önceki bağlantının Modulix bağları devralınır.
        await AdoptAsync(connection, cancellationToken);

        // Gelen yön açıkken fark okumadan sonra hesaplanır.
        Plan? plan = readBack ? null : await PlanAsync(tenantId, connection, provider, busy, cancellationToken);
        bool stale = provider.IdleRefreshAfter is { } idle
            && time.GetUtcNow() - (connection.TokenRefreshedAt ?? connection.ConnectedAt) > idle;
        if (plan is not null && plan.Deletes.Count + plan.Patches.Count + plan.Inserts.Count == 0 && !stale)
        {
            await ReleaseAsync(plan, cancellationToken);
            if (plan.Skipped)
            {
                run.Failed++;
            }

            await FinishAsync(connection.Id, plan.Skipped ? EventRejectedError : null, synced: true, cancellationToken);
            return;
        }

        // Bildirim damgası takvim okunmadan önce ve yalnız okunan değer duruyorsa temizlenir: sonradan gelen bildirim kaybolmaz.
        await ClearNotificationAsync(connection, cancellationToken);

        string refreshToken;
        try
        {
            refreshToken = CalendarConnections.TokenProtector(protection, tenantId, connection.UserId).Unprotect(connection.ProtectedRefreshToken ?? string.Empty);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            // Anahtar halkası sorunu geçici olabilir: belirteç silinmez.
            await FailAsync(connection.Id, TokenUnreadableError, run, cancellationToken);
            return;
        }

        if (!budget.TryTake())
        {
            return;
        }

        (CalendarCallResult refreshed, string? accessToken, string? newRefreshToken) =
            await provider.RefreshAsync(refreshToken, cancellationToken);
        if (refreshed == CalendarCallResult.InvalidGrant)
        {
            await RequireReconnectAsync(connection.Id, cancellationToken);
            run.NeedsReconnect++;
            return;
        }

        if (accessToken is null)
        {
            await FailAsync(connection.Id, refreshed == CalendarCallResult.RateLimited ? RateLimitedError : TokenRefreshError, run, cancellationToken);
            return;
        }

        // Dönen belirteç olay çağrılarından önce saklanır.
        await StoreTokenAsync(tenantId, connection, provider, newRefreshToken, cancellationToken);

        bool rejected = false;
        bool partial = false;
        bool backlog = false;
        bool newBacklog = false;
        string? readError = null;
        // Modulix takvimine ait sorun: birincil takvimin yazımını durdurmaz, bağlantıda görünür.
        string? calendarError = null;
        if (readBack)
        {
            int reads = 0;
            Func<bool> tryRead = () => reads < MaxCallsPerConnection / 2 && budget.TryTake() && ++reads > 0;
            string? calendarId = connection.ModulixCalendarId;
            bool creates = untitled is not null;
            if (creates && connection.ModulixCalendarMissingAt is not null)
            {
                calendarError = CalendarMissingError;
            }
            else if (creates && calendarId is null && HasScope(connection, provider))
            {
                (CalendarCallResult outcome, calendarId) = await EnsureCalendarAsync(
                    connection, provider, accessToken, budget, cancellationToken);
                if (outcome is CalendarCallResult.RateLimited or CalendarCallResult.Unavailable)
                {
                    await FailAsync(connection.Id, ErrorOf(outcome), run, cancellationToken);
                    return;
                }

                if (outcome != CalendarCallResult.Ok)
                {
                    calendarError = CalendarCreateError;
                }
            }

            // Yazma izni olmayan sahipte yeni olay hiç okunmaz.
            bool mayCreate = creates
                && await members.HasPermissionAsync(connection.UserId, CrmModule.Permissions.ActivitiesWrite, cancellationToken);
            var passes = new List<CalendarInboundPass> { new(null, connection.InboundCursorAt) };
            if (calendarId is not null && connection.ModulixCalendarMissingAt is null)
            {
                // Ayar kapalıyken de önceden alınan olaylar izlenir; yeni olay okunmaz.
                bool tracked = await data.Set<CalendarEventLink>().AsNoTracking()
                    .AnyAsync(l => l.ConnectionId == connection.Id && l.ExternalCalendarId == calendarId, cancellationToken);
                if (mayCreate || tracked)
                {
                    passes.Add(new CalendarInboundPass(calendarId, connection.ModulixCursorAt, mayCreate ? untitled : null));
                }
                else if (connection.ModulixCursorAt is not null)
                {
                    await data.Set<CalendarConnection>().Where(c => c.Id == connection.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.ModulixCursorAt, (DateTimeOffset?)null), cancellationToken);
                }
            }

            // Abonelik okumadan önce kurulur: arada yapılan değişiklik kaçmaz.
            if (publicBaseUrl is not null)
            {
                string address = $"{publicBaseUrl}/api/public/crm/calendar-notify/{tenantId:N}/{provider.Key}";
                await MaintainChannelsAsync(
                    connection, provider, accessToken, address, passes.Select(p => p.CalendarId).ToList(), budget, channels,
                    cancellationToken);
            }

            foreach (CalendarInboundPass pass in passes)
            {
                CalendarInboundResult read = await inbound.ReadAsync(
                    tenantId, connection, provider, accessToken, busy, pass, tryRead, cancellationToken);
                switch (read.State)
                {
                    case CalendarInboundState.Stopped:
                        await TouchAsync(connection.Id, cancellationToken);
                        return;
                    case CalendarInboundState.Failed when Abandons(read.Error):
                        // Hız sınırı ve yetki reddi kendi koduyla görünür.
                        await FailAsync(
                            connection.Id, read.Error == CalendarCallResult.Unavailable ? InboundReadError : ErrorOf(read.Error), run,
                            cancellationToken);
                        return;
                    case CalendarInboundState.Failed:
                        readError = InboundReadError;
                        break;
                    case CalendarInboundState.Backlog:
                        partial = true;
                        backlog = true;
                        break;
                    case CalendarInboundState.Incomplete:
                        partial = true;
                        break;
                    case CalendarInboundState.NewBacklog:
                        // Yalnız yeni olaylar bekliyor: yazma sürer.
                        newBacklog = true;
                        break;
                    case CalendarInboundState.CalendarMissing:
                        DateTimeOffset missingAt = time.GetUtcNow();
                        await data.Set<CalendarConnection>().Where(c => c.Id == connection.Id && c.RevokedAt == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ModulixCalendarMissingAt, missingAt), cancellationToken);
                        calendarError = CalendarMissingError;
                        break;
                }
            }
        }

        plan ??= await PlanAsync(tenantId, connection, provider, busy, cancellationToken);
        // Atlanan aktivite reddedilen olay gibi görünür; diğerleri eşitlenir.
        rejected |= plan.Skipped;
        if (partial || readError is not null)
        {
            // Okunmamış bir takvim değişikliğinin üstüne yazılmaz.
            plan.Patches.Clear();
            plan.Releases.Clear();
        }

        await ReleaseAsync(plan, cancellationToken);

        int rejections = 0;
        foreach (CalendarEventLink link in Rotate(plan.Deletes))
        {
            if (!budget.TryTake())
            {
                partial = true;
                break;
            }

            CalendarCallResult result = await provider.DeleteEventAsync(
                accessToken, link.ExternalEventId, cancellationToken, link.ExternalCalendarId);
            if (result is CalendarCallResult.Ok or CalendarCallResult.Gone)
            {
                await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteDeleteAsync(cancellationToken);
                run.Events++;
                rejections = 0;
            }
            else if (Abandons(result))
            {
                await FailAsync(connection.Id, ErrorOf(result), run, cancellationToken);
                return;
            }
            else
            {
                rejected = true;
                if (++rejections >= MaxConsecutiveRejections)
                {
                    // Yalnız bu aşama bırakılır: kalıcı reddedilen olaylar sonraki aşamaları engellemez. Tur sonunda event-rejected yazılır.
                    break;
                }
            }
        }

        rejections = 0;
        foreach ((CalendarEventLink link, CalendarEventPayload outgoing) in Rotate(plan.Patches))
        {
            if (!budget.TryTake())
            {
                partial = true;
                break;
            }

            CalendarWrite write = await provider.PatchEventAsync(
                accessToken, link.ExternalEventId, outgoing.Body, cancellationToken, link.ExternalCalendarId);
            CalendarCallResult result = write.Result;
            if (result == CalendarCallResult.Ok)
            {
                DateTimeOffset now = time.GetUtcNow();
                await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id)
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(l => l.ContentHash, outgoing.Hash).SetProperty(l => l.SyncedFieldsHash, outgoing.SyncedHash)
                            .SetProperty(l => l.PushedAt, now)
                            .SetProperty(l => l.ExternalUpdatedAt, write.UpdatedAt),
                        cancellationToken);
                run.Events++;
                rejections = 0;
            }
            else if (result == CalendarCallResult.Gone && link.ExternalCalendarId is not null)
            {
                // Modulix takvimindeki olay (ya da takvim) yok: bağ kalır, olay birincil takvime taşınmaz.
                rejections = 0;
                DateTimeOffset now = time.GetUtcNow();
                await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteUpdateAsync(
                    s => s.SetProperty(l => l.DetachedAt, now).SetProperty(l => l.ContentHash, outgoing.Hash), cancellationToken);
            }
            else if (result == CalendarCallResult.Gone)
            {
                // Olay sağlayıcıda yok: bağ silinir, sonraki tur yeniden ekler.
                rejections = 0;
                await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteDeleteAsync(cancellationToken);
            }
            else if (Abandons(result))
            {
                await FailAsync(connection.Id, ErrorOf(result), run, cancellationToken);
                return;
            }
            else
            {
                rejected = true;
                if (++rejections >= MaxConsecutiveRejections)
                {
                    // Yalnız bu aşama bırakılır: kalıcı reddedilen olaylar sonraki aşamaları engellemez. Tur sonunda event-rejected yazılır.
                    break;
                }
            }
        }

        rejections = 0;
        foreach (CalendarEventPayload outgoing in Rotate(plan.Inserts))
        {
            CalendarInsert insert = await provider.InsertEventAsync(accessToken, outgoing, budget.TryTake, cancellationToken);
            if (insert.OutOfBudget)
            {
                partial = true;
                break;
            }

            CalendarCallResult result = insert.Result;
            if (result == CalendarCallResult.Ok && insert.ExternalEventId is { } externalEventId)
            {
                // Tur sürerken kesilen bağlantıya bağ yazılmaz.
                if (!await data.Set<CalendarConnection>().AsNoTracking()
                        .AnyAsync(c => c.Id == connection.Id && c.RevokedAt == null, cancellationToken))
                {
                    return;
                }

                added.Add(new CalendarEventLink
                {
                    ConnectionId = connection.Id,
                    ActivityId = outgoing.ActivityId,
                    ExternalEventId = externalEventId,
                    ContentHash = outgoing.Hash,
                    SyncedFieldsHash = outgoing.SyncedHash,
                    PushedAt = time.GetUtcNow(),
                    ExternalUpdatedAt = insert.UpdatedAt,
                });
                run.Events++;
                rejections = 0;
            }
            else if (Abandons(result))
            {
                await FailAsync(connection.Id, ErrorOf(result), run, cancellationToken);
                return;
            }
            else
            {
                rejected = true;
                if (++rejections >= MaxConsecutiveRejections)
                {
                    // Yalnız bu aşama bırakılır: kalıcı reddedilen olaylar sonraki aşamaları engellemez. Tur sonunda event-rejected yazılır.
                    break;
                }
            }
        }

        if (readError is not null)
        {
            await FailAsync(connection.Id, readError, run, cancellationToken);
            return;
        }

        if (rejected)
        {
            run.Failed++;
        }

        // Takvim okuması bütçeye sığmadıysa yamalar bekliyor demektir: kullanıcıya görünür.
        if (backlog || newBacklog)
        {
            await FinishAsync(connection.Id, InboundBacklogError, synced: false, cancellationToken);
            return;
        }

        // Sınır yüzünden yarıda kalan bağlantı "eşitlendi" sayılmaz; son hata da olduğu gibi kalır.
        if (partial)
        {
            await TouchAsync(connection.Id, cancellationToken);
            return;
        }

        await FinishAsync(connection.Id, rejected ? EventRejectedError : calendarError, synced: true, cancellationToken);
    }

    /// <summary>
    /// Okunan her takvim için anlık bildirim aboneliğini kurar ya da yeniler; artık okunmayan takvimin satırı silinir. Sağlayıcı hatası
    /// bağlantıyı hatalı saymaz (yoklama sürer).
    /// </summary>
    private async Task MaintainChannelsAsync(
        CalendarConnection connection, ICalendarProvider provider, string accessToken, string address, List<string?> calendarIds,
        CallBudget budget, List<CalendarChannel> added, CancellationToken cancellationToken)
    {
        List<CalendarChannel> existing = await data.Set<CalendarChannel>().AsNoTracking()
            .Where(c => c.ConnectionId == connection.Id).ToListAsync(cancellationToken);
        foreach (CalendarChannel obsolete in existing.Where(c => !calendarIds.Contains(c.CalendarId)))
        {
            await data.Set<CalendarChannel>().Where(c => c.Id == obsolete.Id).ExecuteDeleteAsync(cancellationToken);
        }

        foreach (string? calendarId in calendarIds)
        {
            DateTimeOffset now = time.GetUtcNow();
            CalendarChannel? channel = existing.FirstOrDefault(c => c.CalendarId == calendarId);
            if (channel is not null && channel.ExpiresAt - now >= WatchRenewBefore)
            {
                continue;
            }

            DateTimeOffset expiresAt = now.Add(WatchLifetime);
            DateTimeOffset retryAt = now.Add(WatchRenewBefore + WatchRetryDelay);
            if (provider.RenewsWatchInPlace && channel?.ExternalResourceId is { } resourceId)
            {
                if (!budget.TryTake())
                {
                    return;
                }

                CalendarWatch renewed = await provider.RenewWatchAsync(accessToken, resourceId, expiresAt, cancellationToken);
                if (renewed.Result != CalendarCallResult.Gone)
                {
                    DateTimeOffset until = renewed.Result == CalendarCallResult.Ok ? expiresAt : retryAt;
                    await data.Set<CalendarChannel>().Where(c => c.Id == channel.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.ExpiresAt, until), cancellationToken);
                    continue;
                }
            }

            if (!budget.TryTake())
            {
                return;
            }

            string secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            string channelId = Guid.NewGuid().ToString("N");
            CalendarWatch watch = await provider.WatchAsync(
                accessToken, new CalendarWatchRequest(calendarId, channelId, address, secret, expiresAt), cancellationToken);
            bool ok = watch is { Result: CalendarCallResult.Ok, ResourceId: not null };
            if (channel is null)
            {
                added.Add(new CalendarChannel
                {
                    ConnectionId = connection.Id,
                    CalendarId = calendarId,
                    ChannelId = channelId,
                    ExternalResourceId = ok ? watch.ResourceId : null,
                    SecretHash = ok ? CalendarProviderSupport.Sha256(secret) : null,
                    ExpiresAt = ok ? watch.ExpiresAt ?? expiresAt : retryAt,
                });
                continue;
            }

            IQueryable<CalendarChannel> target = data.Set<CalendarChannel>().Where(c => c.Id == channel.Id);
            if (!ok)
            {
                // Eski abonelik (varsa) süresi dolana kadar geçerlidir: kimliği korunur, yalnız yeniden deneme zamanı yazılır.
                await target.ExecuteUpdateAsync(s => s.SetProperty(c => c.ExpiresAt, retryAt), cancellationToken);
                continue;
            }

            string hash = CalendarProviderSupport.Sha256(secret);
            string? newResourceId = watch.ResourceId;
            DateTimeOffset newExpiresAt = watch.ExpiresAt ?? expiresAt;
            await target.ExecuteUpdateAsync(
                s => s.SetProperty(c => c.ChannelId, channelId).SetProperty(c => c.ExternalResourceId, newResourceId)
                    .SetProperty(c => c.SecretHash, hash).SetProperty(c => c.ExpiresAt, newExpiresAt),
                cancellationToken);
            // Süresi uzatılamayan sağlayıcıda eski kanal durdurulur; başarısızsa süresi dolunca biter.
            if (!provider.RenewsWatchInPlace && channel.ExternalResourceId is { } oldResourceId && budget.TryTake())
            {
                await provider.StopWatchAsync(accessToken, channel.ChannelId, oldResourceId, cancellationToken);
            }
        }
    }

    private static bool HasScope(CalendarConnection connection, ICalendarProvider provider) =>
        provider.ExtraCalendarScope is not { } extra || connection.Scopes.Split(' ').Contains(extra, StringComparer.Ordinal);

    /// <summary>
    /// Aynı kullanıcı, sağlayıcı ve hesabın kesilmiş bağlantılarından Modulix takvimi bağlarını, ardından takvim kimliğini devralır: içeri
    /// alınmış aktivite birincil takvime kopyalanmaz, olayı da ikinci bir aktivite üretmez. Kimlik en son yazılır: tur yarıda kalırsa sonraki
    /// tur tamamlar. Hesap e-postası boşsa devralınmaz.
    /// </summary>
    private async Task AdoptAsync(CalendarConnection connection, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(connection.AccountEmail))
        {
            return;
        }

        IQueryable<CalendarConnection> previous = data.Set<CalendarConnection>().AsNoTracking()
            .Where(c => c.RevokedAt != null && c.UserId == connection.UserId && c.Provider == connection.Provider
                && c.AccountEmail == connection.AccountEmail);
        List<Guid> withLinks = await previous
            .Where(c => data.Set<CalendarEventLink>().Any(l => l.ConnectionId == c.Id && l.ExternalCalendarId != null))
            .OrderByDescending(c => c.RevokedAt).Select(c => c.Id).ToListAsync(cancellationToken);
        Guid currentId = connection.Id;
        foreach (Guid previousId in withLinks)
        {
            // Aktivitesi bu bağlantıda zaten bağlı olan eski bağ taşınmaz, silinir.
            var already = data.Set<CalendarEventLink>().Where(l => l.ConnectionId == currentId).Select(l => l.ActivityId);
            await data.Set<CalendarEventLink>()
                .Where(l => l.ConnectionId == previousId && l.ExternalCalendarId != null && already.Contains(l.ActivityId))
                .ExecuteDeleteAsync(cancellationToken);
            await data.Set<CalendarEventLink>()
                .Where(l => l.ConnectionId == previousId && l.ExternalCalendarId != null)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ConnectionId, currentId), cancellationToken);
        }

        if (connection.ModulixCalendarId is not null)
        {
            return;
        }

        var last = await previous.Where(c => c.ModulixCalendarId != null)
            .OrderByDescending(c => c.RevokedAt)
            .Select(c => new { c.ModulixCalendarId, c.ModulixCalendarMissingAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (last is not { ModulixCalendarMissingAt: null })
        {
            return;
        }

        string? inherited = last.ModulixCalendarId;
        await data.Set<CalendarConnection>()
            .Where(c => c.Id == currentId && c.RevokedAt == null && c.ModulixCalendarId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ModulixCalendarId, inherited), cancellationToken);
        connection.ModulixCalendarId = inherited;
    }

    /// <summary>
    /// Yeni Modulix takvimi açar; adla arayıp sahiplenme yoktur. Kimlik hemen saklanır. Çağrı hakkı yoksa sonuç Ok ve kimlik null (sonraki
    /// tur dener).
    /// </summary>
    private async Task<(CalendarCallResult Result, string? CalendarId)> EnsureCalendarAsync(
        CalendarConnection connection, ICalendarProvider provider, string accessToken, CallBudget budget,
        CancellationToken cancellationToken)
    {
        if (!budget.TryTake())
        {
            return (CalendarCallResult.Ok, null);
        }

        CalendarCreation creation = await provider.CreateCalendarAsync(accessToken, cancellationToken);
        if (creation.Result != CalendarCallResult.Ok || creation.CalendarId is null)
        {
            return (creation.Result == CalendarCallResult.Ok ? CalendarCallResult.Failed : creation.Result, null);
        }

        string calendarId = creation.CalendarId;
        await data.Set<CalendarConnection>()
            .Where(c => c.Id == connection.Id && c.RevokedAt == null && c.ModulixCalendarId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ModulixCalendarId, calendarId), cancellationToken);
        return (CalendarCallResult.Ok, calendarId);
    }

    /// <summary>
    /// Fark: bağlı aktiviteler kimlikle okunur (yok, iptal, sorumlusu değişmiş ya da zamansız olan silinir; pencere dışına çıkan silinmez, değiştiyse
    /// yamalanır); bağı olmayan penceredekiler eklenir.
    /// </summary>
    private async Task<Plan> PlanAsync(
        Guid tenantId, CalendarConnection connection, ICalendarProvider provider, string busy, CancellationToken cancellationToken)
    {
        List<CalendarEventLink> links = await data.Set<CalendarEventLink>().AsNoTracking()
            .Where(l => l.ConnectionId == connection.Id).OrderBy(l => l.PushedAt).ToListAsync(cancellationToken);
        List<Guid> linkedIds = links.Select(l => l.ActivityId).ToList();
        Dictionary<Guid, CalendarActivityRow> linked = await data.Set<Activity>().AsNoTracking()
            .Where(a => linkedIds.Contains(a.Id)).Select(CalendarActivitySource.Row).ToDictionaryAsync(r => r.Id, cancellationToken);

        var plan = new Plan([], [], [], []);
        foreach (CalendarEventLink link in links)
        {
            if (!linked.TryGetValue(link.ActivityId, out CalendarActivityRow? row) || row.Status == ActivityStatus.Cancelled
                || row.OwnerId != connection.UserId)
            {
                plan.Deletes.Add(link);
                continue;
            }

            if (!TryBuildEvent(row, tenantId, connection.UserId, provider, busy, out CalendarEventPayload? outgoing))
            {
                // Hazırlanamayan aktivitenin bağına dokunulmaz (silinmez).
                plan.Skipped = true;
                continue;
            }

            if (outgoing is null)
            {
                plan.Deletes.Add(link);
                continue;
            }

            if (link.DetachedAt is not null)
            {
                // Takvimde silinen olay ancak aktivitenin takvim alanları değişirse yeniden yazılır: bağ bırakılır, sonraki tur ekler.
                // Modulix takviminden alınan bağ bırakılmaz: olay birincil takvime taşınmaz.
                if (link.ExternalCalendarId is null && outgoing.Hash != link.ContentHash)
                {
                    plan.Releases.Add(link);
                }
            }
            else if (outgoing.Hash != link.ContentHash)
            {
                plan.Patches.Add((link, outgoing));
            }
        }

        var known = linkedIds.ToHashSet();
        List<CalendarActivityRow> window = await CalendarActivitySource
            .InWindow(data.Set<Activity>().AsNoTracking(), connection.UserId, time.GetUtcNow())
            .ToListAsync(cancellationToken);
        foreach (CalendarActivityRow row in window)
        {
            if (known.Contains(row.Id))
            {
                continue;
            }

            if (!TryBuildEvent(row, tenantId, connection.UserId, provider, busy, out CalendarEventPayload? outgoing))
            {
                plan.Skipped = true;
            }
            else if (outgoing is not null)
            {
                plan.Inserts.Add(outgoing);
            }
        }

        return plan;
    }

    /// <summary>
    /// Aktivitenin takvim olayını hazırlar (zamanı yoksa <paramref name="outgoing"/> null). Hata yalnız o aktiviteyi bu tur atlatır:
    /// bağlantının turu sürer. İleti ya da gövde aktivite verisi taşıyabilir, günlüğe yalnız kimlik ve tür adı yazılır.
    /// </summary>
    private bool TryBuildEvent(
        CalendarActivityRow row, Guid tenantId, Guid userId, ICalendarProvider provider, string busy, out CalendarEventPayload? outgoing)
    {
        outgoing = null;
        try
        {
            if (CalendarActivitySource.Project(row, busy) is { } item)
            {
                outgoing = Outgoing(provider, tenantId, userId, item);
            }

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.LogWarning("Aktivite {ActivityId} takvim olayına çevrilemedi ({ErrorType}).", row.Id, exception.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Silme, yama ve ekleme döngülerinin başlangıcını zamana göre kaydırır: kalıcı reddedilenler her turda başta kalıp diğerlerini engellemesin. Saniyenin
    /// çarpımsal karması başlangıcı turdan tura dağıtır (tur aralığı liste boyunun katı olsa da çoğu turda farklı yerden başlar; kesin
    /// güvence değildir, kalıcı imleç tutulmaz); rastgelelik yoktur.
    /// </summary>
    private IEnumerable<T> Rotate<T>(IReadOnlyList<T> items)
    {
        if (items.Count < 2)
        {
            return items;
        }

        ulong mixed = unchecked((ulong)time.GetUtcNow().ToUnixTimeSeconds() * 0x9E3779B97F4A7C15UL) >> 32;
        int start = (int)(mixed % (ulong)items.Count);
        return items.Skip(start).Concat(items.Take(start));
    }

    private async Task ReleaseAsync(Plan plan, CancellationToken cancellationToken)
    {
        foreach (CalendarEventLink link in plan.Releases)
        {
            await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id).ExecuteDeleteAsync(cancellationToken);
        }
    }

    // Olay anahtarı tenant, kullanıcı ve aktiviteden türetilir: yinelenen ekleme kopya üretmez.
    internal static CalendarEventPayload Outgoing(ICalendarProvider provider, Guid tenantId, Guid userId, CalendarActivityEvent item) =>
        provider.BuildEvent(item, CalendarProviderSupport.Sha256($"{tenantId}|{userId}|{item.ActivityId}")[..32]) with
        {
            SyncedHash = CalendarActivitySource.SyncedHash(item),
        };

    /// <summary>
    /// Dönen yenileme belirtecini saklar: yalnız okunan belirteç hâlâ duruyorsa (kesilmemiş, başka tur yazmamış). Teknik alandır, denetim kaydı
    /// yazılmaz. Yazılamazsa sonraki tur eskisiyle dener.
    /// </summary>
    private async Task StoreTokenAsync(
        Guid tenantId, CalendarConnection connection, ICalendarProvider provider, string? newRefreshToken, CancellationToken cancellationToken)
    {
        if (newRefreshToken is null && provider.IdleRefreshAfter is null)
        {
            return;
        }

        string? current = connection.ProtectedRefreshToken;
        string? next = newRefreshToken is null
            ? current
            : CalendarConnections.TokenProtector(protection, tenantId, connection.UserId).Protect(newRefreshToken);
        DateTimeOffset now = time.GetUtcNow();
        await data.Set<CalendarConnection>()
            .Where(c => c.Id == connection.Id && c.RevokedAt == null && c.ProtectedRefreshToken == current)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.ProtectedRefreshToken, next).SetProperty(c => c.TokenRefreshedAt, now), cancellationToken);
    }

    private static bool Abandons(CalendarCallResult result) =>
        result is CalendarCallResult.RateLimited or CalendarCallResult.Unavailable or CalendarCallResult.Forbidden;

    private static string ErrorOf(CalendarCallResult result) => result switch
    {
        CalendarCallResult.RateLimited => RateLimitedError,
        CalendarCallResult.Forbidden => ForbiddenError,
        _ => UnavailableError,
    };

    private Task TouchAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        return data.Set<CalendarConnection>().Where(c => c.Id == connectionId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastSyncAttemptAt, now), cancellationToken);
    }

    private async Task FailAsync(Guid connectionId, string error, Totals run, CancellationToken cancellationToken)
    {
        run.Failed++;
        await FinishAsync(connectionId, error, synced: false, cancellationToken);
    }

    // Eşitleme zamanları teknik alanlardır: sürümü artırmaz, denetim kaydı yazılmaz.
    private async Task FinishAsync(Guid connectionId, string? error, bool synced, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        IQueryable<CalendarConnection> target = data.Set<CalendarConnection>().Where(c => c.Id == connectionId);
        await target.ExecuteUpdateAsync(
            s => s.SetProperty(c => c.LastSyncAttemptAt, now).SetProperty(c => c.LastSyncError, error), cancellationToken);
        if (synced)
        {
            await target.ExecuteUpdateAsync(s => s.SetProperty(c => c.LastSyncedAt, now), cancellationToken);
        }
    }

    private async Task RequireReconnectAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        await UpdateConnectionAsync(
            connectionId, () => slot.ReconnectReason = InvalidGrantError, ReconnectRequiredReason, deleteLinks: false, cancellationToken);
    }

    private Task DisconnectAsync(Guid connectionId, CancellationToken cancellationToken) =>
        UpdateConnectionAsync(connectionId, () => slot.Revoke = true, CalendarConnections.DisconnectedReason, deleteLinks: true, cancellationToken);

    private async Task UpdateConnectionAsync(
        Guid connectionId, Action prepare, string reason, bool deleteLinks, CancellationToken cancellationToken)
    {
        try
        {
            var updated = await pipeline.RunAtomicAsync(async ct =>
            {
                slot.SystemTargetId = connectionId;
                prepare();
                var result = await pipeline.UpdateAsync(
                    new RecordCommand(CrmModule.Entities.CalendarConnection, connectionId, new JsonObject(), null) { Reason = reason }, ct);
                slot.Clear();
                if (!result.IsSuccess)
                {
                    return RecordResult<bool>.Fail(result.Error!);
                }

                if (deleteLinks)
                {
                    await data.Set<CalendarChannel>().Where(c => c.ConnectionId == connectionId).ExecuteDeleteAsync(ct);
                    await data.Set<CalendarEventLink>()
                        .Where(l => l.ConnectionId == connectionId && l.ExternalCalendarId == null).ExecuteDeleteAsync(ct);
                }

                return RecordResult<bool>.Ok(true);
            }, cancellationToken);
            if (!updated.IsSuccess)
            {
                throw new InvalidOperationException($"Takvim bağlantısı güncellenemedi: {updated.Error!.Code}.");
            }
        }
        finally
        {
            slot.Clear();
        }
    }

    private sealed record Plan(
        List<CalendarEventLink> Deletes, List<(CalendarEventLink Link, CalendarEventPayload Event)> Patches, List<CalendarEventPayload> Inserts,
        List<CalendarEventLink> Releases)
    {
        /// <summary>Olayı hazırlanamadığı için bu tur atlanan aktivite var.</summary>
        public bool Skipped { get; set; }
    }

    private sealed class Totals
    {
        public int Events { get; set; }

        public int Disconnected { get; set; }

        public int NeedsReconnect { get; set; }

        public int Failed { get; set; }
    }

    /// <summary>Sağlayıcı çağrı sınırı: bağlantı başına ve tur başına sayı ile tur süresi.</summary>
    private sealed class CallBudget(TimeProvider time, DateTimeOffset deadline)
    {
        private int total;
        private int connection;

        public bool Exhausted => total >= MaxCallsPerRun || time.GetUtcNow() >= deadline;

        public void StartConnection() => connection = 0;

        public bool TryTake()
        {
            if (Exhausted || connection >= MaxCallsPerConnection)
            {
                return false;
            }

            total++;
            connection++;
            return true;
        }
    }
}
