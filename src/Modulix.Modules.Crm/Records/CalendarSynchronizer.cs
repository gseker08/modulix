using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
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
/// CRM aktivitelerini bağlı Google takvimine tek yönlü yazar (<see cref="CalendarSyncJob"/>). CRM kaynaktır; takvimden CRM'e hiçbir şey okunmaz.
/// <list type="bullet">
///   <item>Bağlar teknik eşlemedir, kayıt boru hattına girmez: ekleme değişiklik izleyicisine (zamanlayıcı kaydeder), silme ve güncelleme doğrudan.</item>
///   <item>Bağlantının "yeniden bağlan" durumuna alınması ve üyelik bitince kesilmesi boru hattından geçer (denetim kaydı yazılır).</item>
///   <item>Erişim belirteci yalnız yerel değişkendedir; hata yalnız sabit kodla saklanır.</item>
///   <item>Bağlantı kesilince Google'daki olaylar kalır.</item>
/// </list>
/// </summary>
internal sealed class CalendarSynchronizer(
    IModuleData data, IRecordPipeline pipeline, CalendarConnectionWriteSlot slot, ITenantSettingReader settings, ITenantMembers members,
    IRecipientLanguage languages, IConfiguration configuration, IDataProtectionProvider protection, GoogleCalendarOAuthClient google, TimeProvider time,
    ILogger<CalendarSynchronizer> log)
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

    /// <summary>Art arda bu kadar olay reddedilirse bağlantı o turda bırakılır.</summary>
    private const int MaxConsecutiveRejections = 5;

    private static readonly TimeSpan MaxRunDuration = TimeSpan.FromSeconds(120);

    public async Task<CalendarSyncRun> RunAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Kesilmiş bağlantıların bağları (ör. tur sürerken kesilen) temizlenir.
        var revokedIds = data.Set<CalendarConnection>().Where(c => c.RevokedAt != null).Select(c => c.Id);
        await data.Set<CalendarEventLink>().Where(l => revokedIds.Contains(l.ConnectionId)).ExecuteDeleteAsync(cancellationToken);

        bool enabled = string.Equals(
            await settings.GetValueAsync(CrmModule.SettingKeys.CalendarSyncEnabled, cancellationToken), "true", StringComparison.OrdinalIgnoreCase);
        (string ClientId, string ClientSecret)? credentials = CalendarConnections.CredentialsFrom(configuration);

        // En uzun süredir denenmeyen önce (hiç denenmemiş en başta): sınıra takılan tur diğerlerini aç bırakmaz.
        var connections = await data.Set<CalendarConnection>().AsNoTracking()
            .Where(c => c.RevokedAt == null)
            .OrderBy(c => c.LastSyncAttemptAt).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var run = new Totals();
        var budget = new CallBudget(time, time.GetUtcNow().Add(MaxRunDuration));
        string? busy = null;
        // Yeni bağlar tur sonunda izleyiciye eklenir: araya giren boru hattı kaydı (ya da geri alınması) bekleyen bağları etkilemez.
        var added = new List<CalendarEventLink>();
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

                if (!enabled || credentials is not { } client || connection.Status != CalendarConnectionStatus.Active || budget.Exhausted
                    || !await members.HasPermissionAsync(connection.UserId, CrmModule.Permissions.ActivitiesRead, cancellationToken))
                {
                    continue;
                }

                busy ??= (await languages.ForExternalAsync(cancellationToken)).Get("crm.calendar-feed.busy");
                budget.StartConnection();
                var links = new List<CalendarEventLink>();
                await SyncAsync(tenantId, connection, client, busy, budget, run, links, cancellationToken);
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
        return new CalendarSyncRun(run.Events, run.Disconnected, run.NeedsReconnect, run.Failed);
    }

    private async Task SyncAsync(
        Guid tenantId, CalendarConnection connection, (string ClientId, string ClientSecret) client, string busy, CallBudget budget, Totals run,
        List<CalendarEventLink> added, CancellationToken cancellationToken)
    {
        Plan plan = await PlanAsync(tenantId, connection, busy, cancellationToken);
        if (plan.Deletes.Count + plan.Patches.Count + plan.Inserts.Count == 0)
        {
            await FinishAsync(connection.Id, null, synced: true, cancellationToken);
            return;
        }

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

        (GoogleCallResult refreshed, string? accessToken) = await google.RefreshAsync(client.ClientId, client.ClientSecret, refreshToken, cancellationToken);
        if (refreshed == GoogleCallResult.InvalidGrant)
        {
            await RequireReconnectAsync(connection.Id, cancellationToken);
            run.NeedsReconnect++;
            return;
        }

        if (accessToken is null)
        {
            await FailAsync(connection.Id, refreshed == GoogleCallResult.RateLimited ? RateLimitedError : TokenRefreshError, run, cancellationToken);
            return;
        }

        bool rejected = false;
        bool partial = false;
        int rejections = 0;
        foreach (CalendarEventLink link in plan.Deletes)
        {
            if (!budget.TryTake())
            {
                partial = true;
                break;
            }

            GoogleCallResult result = await google.DeleteEventAsync(accessToken, link.ExternalEventId, cancellationToken);
            if (result is GoogleCallResult.Ok or GoogleCallResult.Gone)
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
                    await FailAsync(connection.Id, EventRejectedError, run, cancellationToken);
                    return;
                }
            }
        }

        foreach ((CalendarEventLink link, OutgoingEvent outgoing) in plan.Patches)
        {
            if (!budget.TryTake())
            {
                partial = true;
                break;
            }

            GoogleCallResult result = await google.PatchEventAsync(accessToken, link.ExternalEventId, outgoing.Body, cancellationToken);
            if (result == GoogleCallResult.Ok)
            {
                DateTimeOffset now = time.GetUtcNow();
                await data.Set<CalendarEventLink>().Where(l => l.Id == link.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.ContentHash, outgoing.Hash).SetProperty(l => l.PushedAt, now), cancellationToken);
                run.Events++;
            }
            else if (result == GoogleCallResult.Gone)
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
                    await FailAsync(connection.Id, EventRejectedError, run, cancellationToken);
                    return;
                }
            }
        }

        foreach (OutgoingEvent outgoing in plan.Inserts)
        {
            if (!budget.TryTake())
            {
                partial = true;
                break;
            }

            GoogleCallResult result = await google.InsertEventAsync(accessToken, outgoing.InsertBody, cancellationToken);
            if (result == GoogleCallResult.Conflict)
            {
                // Aynı kimlikte olay var (ör. yarıda kalan tur ya da silinmiş olay): tam içerikle yamalanır, silinmiş olay canlanır.
                if (!budget.TryTake())
                {
                    partial = true;
                    break;
                }

                result = await google.PatchEventAsync(accessToken, outgoing.EventId, outgoing.Body, cancellationToken);
            }

            if (result == GoogleCallResult.Ok)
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
                    ExternalEventId = outgoing.EventId,
                    ContentHash = outgoing.Hash,
                    PushedAt = time.GetUtcNow(),
                });
                run.Events++;
                rejections = 0;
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
                    await FailAsync(connection.Id, EventRejectedError, run, cancellationToken);
                    return;
                }
            }
        }

        if (rejected)
        {
            run.Failed++;
        }

        // Sınır yüzünden yarıda kalan bağlantı "eşitlendi" sayılmaz; son hata da olduğu gibi kalır.
        if (partial)
        {
            await TouchAsync(connection.Id, cancellationToken);
            return;
        }

        await FinishAsync(connection.Id, rejected ? EventRejectedError : null, synced: true, cancellationToken);
    }

    /// <summary>
    /// Fark: bağlı aktiviteler kimlikle okunur (yok, iptal, sorumlusu değişmiş ya da zamansız olan silinir; pencere dışına çıkan silinmez, değiştiyse
    /// yamalanır); bağı olmayan penceredekiler eklenir.
    /// </summary>
    private async Task<Plan> PlanAsync(Guid tenantId, CalendarConnection connection, string busy, CancellationToken cancellationToken)
    {
        List<CalendarEventLink> links = await data.Set<CalendarEventLink>().AsNoTracking()
            .Where(l => l.ConnectionId == connection.Id).OrderBy(l => l.PushedAt).ToListAsync(cancellationToken);
        List<Guid> linkedIds = links.Select(l => l.ActivityId).ToList();
        Dictionary<Guid, CalendarActivityRow> linked = await data.Set<Activity>().AsNoTracking()
            .Where(a => linkedIds.Contains(a.Id)).Select(CalendarActivitySource.Row).ToDictionaryAsync(r => r.Id, cancellationToken);

        var plan = new Plan([], [], []);
        foreach (CalendarEventLink link in links)
        {
            if (!linked.TryGetValue(link.ActivityId, out CalendarActivityRow? row) || row.Status == ActivityStatus.Cancelled
                || row.OwnerId != connection.UserId || CalendarActivitySource.Project(row, busy) is not { } item)
            {
                plan.Deletes.Add(link);
                continue;
            }

            OutgoingEvent outgoing = Outgoing(tenantId, connection.UserId, item);
            if (outgoing.Hash != link.ContentHash)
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
            if (!known.Contains(row.Id) && CalendarActivitySource.Project(row, busy) is { } item)
            {
                plan.Inserts.Add(Outgoing(tenantId, connection.UserId, item));
            }
        }

        return plan;
    }

    // Olay kimliği tenant, kullanıcı ve aktiviteden türetilir: yinelenen ekleme kopya üretmez (Google base32hex kabul eder).
    private static OutgoingEvent Outgoing(Guid tenantId, Guid userId, CalendarActivityEvent item)
    {
        string eventId = Sha256($"{tenantId}|{userId}|{item.ActivityId}")[..32];

        // Yamada eski alanlar kalmasın diye boş olanlar da açıkça null gönderilir (tüm gün ile zamanlı arasında geçiş).
        var body = new JsonObject
        {
            ["status"] = "confirmed",
            ["summary"] = item.Title,
            ["location"] = item.Location,
            ["start"] = Moment(item.Start, item.Day),
            // Tüm gün olayında bitiş tarihi hariçtir.
            ["end"] = Moment(item.End, item.LastDay?.AddDays(1)),
            ["extendedProperties"] = new JsonObject
            {
                ["private"] = new JsonObject { ["modulixActivityId"] = item.ActivityId.ToString() },
            },
        };
        string json = body.ToJsonString();
        body["id"] = eventId;
        return new OutgoingEvent(item.ActivityId, eventId, json, body.ToJsonString(), Sha256(json));
    }

    private static JsonObject Moment(DateTimeOffset? instant, DateOnly? day) => new()
    {
        ["date"] = day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["dateTime"] = instant?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
    };

    private static string Sha256(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool Abandons(GoogleCallResult result) =>
        result is GoogleCallResult.RateLimited or GoogleCallResult.Unavailable or GoogleCallResult.Forbidden;

    private static string ErrorOf(GoogleCallResult result) => result switch
    {
        GoogleCallResult.RateLimited => RateLimitedError,
        GoogleCallResult.Forbidden => ForbiddenError,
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
                    await data.Set<CalendarEventLink>().Where(l => l.ConnectionId == connectionId).ExecuteDeleteAsync(ct);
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

    private sealed record OutgoingEvent(Guid ActivityId, string EventId, string Body, string InsertBody, string Hash);

    private sealed record Plan(
        List<CalendarEventLink> Deletes, List<(CalendarEventLink Link, OutgoingEvent Event)> Patches, List<OutgoingEvent> Inserts);

    private sealed class Totals
    {
        public int Events { get; set; }

        public int Disconnected { get; set; }

        public int NeedsReconnect { get; set; }

        public int Failed { get; set; }
    }

    /// <summary>Google çağrı sınırı: bağlantı başına ve tur başına sayı ile tur süresi.</summary>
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
