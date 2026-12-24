using System.Linq.Expressions;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Activities;

/// <summary>Takvime aktarılacak aktivitenin okunan sütunları; not ve katılımcı hiç okunmaz.</summary>
internal sealed record CalendarActivityRow(
    Guid Id, string Subject, string Status, Guid? OwnerId, bool IsPrivate, bool IsAllDay, DateOnly? StartDate, DateOnly? EndDate,
    DateTimeOffset? StartAt, DateTimeOffset? EndAt, DateTimeOffset? DueAt, string? Location, string? OnlineMeetingUrl, DateTimeOffset UpdatedAt);

/// <summary>
/// Gizlilik kuralı uygulanmış takvim olayı: zamanlıda <see cref="Start"/>/<see cref="End"/>, tüm günde <see cref="Day"/>/<see cref="LastDay"/> (dahil).
/// </summary>
internal sealed record CalendarActivityEvent(
    Guid ActivityId, DateTimeOffset UpdatedAt, DateTimeOffset? Start, DateTimeOffset? End, DateOnly? Day, DateOnly? LastDay, string Title,
    string? Location, bool IsPrivate, bool Completed);

/// <summary>
/// Harici takvime çıkan aktivitelerin ortak sorgusu ve gizlilik projeksiyonu (ICS aboneliği ve Google eşitlemesi): sahibin sorumlusu olduğu,
/// iptal edilmemiş, zamanı olan aktiviteler; özel aktivite yalnız "Meşgul" başlığıyla ve konumsuz görünür.
/// </summary>
internal static class CalendarActivitySource
{
    public const int PastDays = 30;
    public const int FutureDays = 180;
    public const int MaxEvents = 1000;
    private static readonly TimeSpan DefaultDuration = TimeSpan.FromMinutes(30);

    public static Expression<Func<Activity, CalendarActivityRow>> Row { get; } = a => new CalendarActivityRow(
        a.Id, a.Subject, a.Status, a.OwnerId, a.IsPrivate, a.IsAllDay, a.StartDate, a.EndDate, a.StartAt, a.EndAt, a.DueAt, a.Location,
        a.OnlineMeetingUrl, a.UpdatedAt);

    /// <summary>Kullanıcının penceredeki (geçmiş <see cref="PastDays"/>, gelecek <see cref="FutureDays"/> gün) aktiviteleri.</summary>
    public static IQueryable<CalendarActivityRow> InWindow(IQueryable<Activity> source, Guid userId, DateTimeOffset now)
    {
        DateTimeOffset from = now.AddDays(-PastDays);
        DateTimeOffset to = now.AddDays(FutureDays);
        DateOnly fromDate = DateOnly.FromDateTime(from.UtcDateTime);
        DateOnly toDate = DateOnly.FromDateTime(to.UtcDateTime);
        return source
            .Where(a => a.OwnerId == userId && a.Status != ActivityStatus.Cancelled
                && ((a.IsAllDay && a.StartDate != null && a.StartDate >= fromDate && a.StartDate <= toDate)
                    || (!(a.IsAllDay && a.StartDate != null) && ((a.StartAt ?? a.DueAt) >= from) && ((a.StartAt ?? a.DueAt) <= to))))
            .OrderBy(a => a.StartAt ?? a.DueAt).ThenBy(a => a.Id)
            .Take(MaxEvents)
            .Select(Row);
    }

    /// <summary>Satırı takvim olayına çevirir; zamanı olmayan aktivite için <c>null</c>.</summary>
    public static CalendarActivityEvent? Project(CalendarActivityRow row, string busy)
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
            return null;
        }

        string? location = row.IsPrivate ? null : (string.IsNullOrWhiteSpace(row.Location) ? row.OnlineMeetingUrl : row.Location);
        return new CalendarActivityEvent(
            row.Id, row.UpdatedAt, start, end, day, lastDay, row.IsPrivate ? busy : row.Subject, location, row.IsPrivate,
            row.Status == ActivityStatus.Completed);
    }
}
