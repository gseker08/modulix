using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Quotes;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Activities;

/// <summary>Takvim aboneliği akışını (ICS) belirteçle üretir (oturumsuz). <c>null</c> = bağlantı geçerli değil (çağıran tek tip 404 döner).</summary>
public interface ICalendarFeedReader
{
    Task<string?> RenderAsync(string? token, string publicUrl, CancellationToken cancellationToken);
}

/// <summary>
/// Takvim akışı okuyucusu. Bu okuma kayıt boru hattını bilerek atlar: sistem kimliğiyle ("crm.calendar-feed", yalnız aktivite okuma) oturumsuz okuma;
/// yalnız bağlantı sahibinin sorumlusu olduğu aktiviteler okunur, sahibi kendi kaydını her kapsamda görür; not ve katılımcı verilmez, özel aktivite
/// yalnız "Meşgul" olarak görünür. Geçersiz biçim, bilinmeyen/iptal/süresi dolmuş belirteç, kapalı ayar, etkin olmayan üye ve aktivite okuma izni
/// kalmamış sahip ayırt edilmez: hepsi <c>null</c>. İzin geri verilince aynı bağlantı yeniden çalışır.
/// </summary>
internal sealed class CalendarFeedReader(
    CrmStoreContext context, ITenantSettingReader settings, ITenantMembers members, IRecipientLanguage languages, TimeProvider time) : ICalendarFeedReader
{
    public const int PastDays = 30;
    public const int FutureDays = 180;
    public const int MaxEvents = 1000;
    private static readonly TimeSpan DefaultDuration = TimeSpan.FromMinutes(30);

    public async Task<string?> RenderAsync(string? token, string publicUrl, CancellationToken cancellationToken)
    {
        if (!QuoteTokens.LooksValid(token) || !await CalendarFeedSetting.IsEnabledAsync(settings, cancellationToken))
        {
            return null;
        }

        string hash = QuoteTokens.Hash(token!);
        DateTimeOffset now = time.GetUtcNow();
        CalendarFeed? feed = await context.Data.Set<CalendarFeed>().AsNoTracking().FirstOrDefaultAsync(f => f.TokenHash == hash, cancellationToken);
        if (feed is null || !feed.IsActive(now) || !await members.HasPermissionAsync(feed.UserId, CrmModule.Permissions.ActivitiesRead, cancellationToken))
        {
            return null;
        }

        DateTimeOffset from = now.AddDays(-PastDays);
        DateTimeOffset to = now.AddDays(FutureDays);
        DateOnly fromDate = DateOnly.FromDateTime(from.UtcDateTime);
        DateOnly toDate = DateOnly.FromDateTime(to.UtcDateTime);
        Guid userId = feed.UserId;
        var rows = await context.Data.Set<Activity>().AsNoTracking()
            .Where(a => a.OwnerId == userId && a.Status != ActivityStatus.Cancelled
                && ((a.IsAllDay && a.StartDate != null && a.StartDate >= fromDate && a.StartDate <= toDate)
                    || (!(a.IsAllDay && a.StartDate != null) && ((a.StartAt ?? a.DueAt) >= from) && ((a.StartAt ?? a.DueAt) <= to))))
            .OrderBy(a => a.StartAt ?? a.DueAt).ThenBy(a => a.Id)
            .Take(MaxEvents)
            .Select(a => new
            {
                a.Id, a.Subject, a.Status, a.IsPrivate, a.IsAllDay, a.StartDate, a.EndDate, a.StartAt, a.EndAt, a.DueAt, a.Location, a.OnlineMeetingUrl, a.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        LocalizedTexts texts = await languages.ForExternalAsync(cancellationToken);
        string busy = texts.Get("crm.calendar-feed.busy");
        string baseUrl = publicUrl.TrimEnd('/');
        List<IcsEvent> events = new(rows.Count);
        foreach (var row in rows)
        {
            DateTimeOffset? start = null;
            DateTimeOffset? end = null;
            DateOnly? day = null;
            DateOnly? lastDay = null;
            if (row.IsAllDay && row.StartDate is { } startDate)
            {
                day = startDate;
                lastDay = row.EndDate is { } endDate && endDate >= startDate ? endDate : startDate;
            }
            else if (row.StartAt is { } startAt)
            {
                start = startAt;
                end = row.EndAt is { } endAt && endAt >= startAt ? endAt : startAt.Add(DefaultDuration);
            }
            else if (row.DueAt is { } dueAt)
            {
                start = dueAt;
                end = dueAt.Add(DefaultDuration);
            }
            else
            {
                continue;
            }

            string? location = row.IsPrivate ? null : (string.IsNullOrWhiteSpace(row.Location) ? row.OnlineMeetingUrl : row.Location);
            string? url = row.IsPrivate ? null : $"{baseUrl}/crm/aktiviteler";
            events.Add(new IcsEvent(
                $"{row.Id:N}@modulix", row.UpdatedAt, start, end, day, lastDay, row.IsPrivate ? busy : row.Subject, location, url, row.Status == ActivityStatus.Completed));
        }

        return IcsWriter.Write("Modulix CRM", events);
    }
}
