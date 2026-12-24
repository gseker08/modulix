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

        var rows = await CalendarActivitySource.InWindow(context.Data.Set<Activity>().AsNoTracking(), feed.UserId, now)
            .ToListAsync(cancellationToken);

        LocalizedTexts texts = await languages.ForExternalAsync(cancellationToken);
        string busy = texts.Get("crm.calendar-feed.busy");
        string baseUrl = publicUrl.TrimEnd('/');
        List<IcsEvent> events = new(rows.Count);
        foreach (CalendarActivityRow row in rows)
        {
            if (CalendarActivitySource.Project(row, busy) is not { } item)
            {
                continue;
            }

            string? url = item.IsPrivate ? null : $"{baseUrl}/crm/aktiviteler";
            events.Add(new IcsEvent(
                $"{item.ActivityId:N}@modulix", item.UpdatedAt, item.Start, item.End, item.Day, item.LastDay, item.Title, item.Location, url, item.Completed));
        }

        return IcsWriter.Write("Modulix CRM", events);
    }
}
