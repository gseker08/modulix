using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json.Nodes;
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

    /// <summary>Takvime gönderilen olayın eşitlenen alanlarının özeti.</summary>
    public static string SyncedHash(CalendarActivityEvent item) =>
        SyncedHash(item.Title, item.Location, item.Start, item.End, item.Day, item.LastDay);

    /// <summary>Takvimden okunan olayın aynı nötr biçimdeki özeti (tüm günde takvimin bitişi hariçtir).</summary>
    public static string SyncedHash(CalendarExternalEvent item) =>
        SyncedHash(item.Title, item.Location, item.Start, item.End, item.Day, item.EndDay?.AddDays(-1) ?? item.Day);

    // Normalleştirme tek yerdedir: saatler UTC saniye, boş ve null konum eşit, baştaki ve sondaki boşluk yok sayılır.
    private static string SyncedHash(
        string? title, string? location, DateTimeOffset? start, DateTimeOffset? end, DateOnly? day, DateOnly? lastDay)
    {
        var fields = new JsonArray(
            title?.Trim() ?? string.Empty,
            location?.Trim() ?? string.Empty,
            day is null && start is { } from ? InstantValue(from) : null,
            day is null && end is { } to ? InstantValue(to) : null,
            day is { } first ? DateValue(first) : null,
            day is not null && lastDay is { } last ? DateValue(last) : null);
        return CalendarProviderSupport.Sha256(fields.ToJsonString());
    }

    /// <summary>
    /// <see cref="Project"/> işleminin tersi (tek yer): takvimdeki olayın, aktivitenin şimdiki projeksiyonundan ayrılan alanlarını kayıt
    /// değerlerine çevirir. Özel aktivitede başlık ve konum geri yazılmaz; not, katılımcı ve durum hiç taşınmaz.
    /// </summary>
    public static CalendarReverse Reverse(CalendarActivityRow row, CalendarActivityEvent projected, CalendarExternalEvent external)
    {
        var values = new JsonObject();
        bool ignored = false;

        string title = external.Title?.Trim() ?? string.Empty;
        if (!string.Equals(title, projected.Title.Trim(), StringComparison.Ordinal))
        {
            if (row.IsPrivate || title.Length == 0)
            {
                ignored = true;
            }
            else
            {
                values["subject"] = Truncate(title, Activity.SubjectMaxLength);
            }
        }

        string location = external.Location?.Trim() ?? string.Empty;
        if (!string.Equals(location, projected.Location?.Trim() ?? string.Empty, StringComparison.Ordinal))
        {
            // Aktivitede konum boşsa takvimdeki değer toplantı bağlantısından yansımıştır: silinmesi geri yazılmaz.
            if (row.IsPrivate || (location.Length == 0 && string.IsNullOrWhiteSpace(row.Location)))
            {
                ignored = true;
            }
            else
            {
                values["location"] = location.Length == 0 ? null : Truncate(location, Activity.LocationMaxLength);
            }
        }

        if (external.Day is { } day)
        {
            // Tüm gün olayında takvimin bitişi hariç, aktivitenin bitiş tarihi dahildir.
            DateOnly last = external.EndDay is { } exclusive ? exclusive.AddDays(-1) : day;
            if (last < day)
            {
                ignored = true;
            }
            else if (projected.Day != day || projected.LastDay != last)
            {
                values["isAllDay"] = true;
                values["startDate"] = DateValue(day);
                values["endDate"] = row.IsAllDay && row.EndDate is null && last == day ? null : DateValue(last);
                values["startAt"] = null;
                values["endAt"] = null;
            }
        }
        else if (external is { Start: { } start, End: { } end } && end >= start)
        {
            if (projected.Start is not { } oldStart || projected.End is not { } oldEnd
                || Seconds(oldStart) != Seconds(start) || Seconds(oldEnd) != Seconds(end))
            {
                Timed(values, row, start, end);
            }
        }
        else
        {
            ignored = true;
        }

        return new CalendarReverse(values, ignored);
    }

    /// <summary>İçeri alınacak olayın en erken oluşturulma anı, bağlanmadan bu kadar öncesidir.</summary>
    private static readonly TimeSpan ImportOverlap = TimeSpan.FromMinutes(5);

    /// <summary>Özel, yinelenen, silinmiş ya da bağlanmadan önce oluşmuş olay içeri alınmaz.</summary>
    public static bool Importable(bool cancelled, bool recurring, bool restricted, DateTimeOffset? created, DateTimeOffset connectedAt) =>
        !cancelled && !recurring && !restricted && created is { } at && at >= connectedAt - ImportOverlap;

    /// <summary>
    /// Modulix takvimindeki yeni olayın aktivite alanları (tür ve sorumlu çağıranındır); içeri alınmayacak ya da zamanı çözülemeyen olayda null.
    /// Açıklama ve katılımcı hiç okunmaz.
    /// </summary>
    public static JsonObject? NewActivity(CalendarExternalEvent external, DateTimeOffset connectedAt, string untitled)
    {
        if (!Importable(external.Cancelled, external.Recurring, external.Restricted, external.Created, connectedAt))
        {
            return null;
        }

        string title = external.Title?.Trim() ?? string.Empty;
        string location = external.Location?.Trim() ?? string.Empty;
        var values = new JsonObject { ["subject"] = Truncate(title.Length == 0 ? untitled : title, Activity.SubjectMaxLength) };
        if (location.Length > 0)
        {
            values["location"] = Truncate(location, Activity.LocationMaxLength);
        }

        if (external.Day is { } day)
        {
            DateOnly last = external.EndDay is { } exclusive ? exclusive.AddDays(-1) : day;
            if (last < day)
            {
                return null;
            }

            values["isAllDay"] = true;
            values["startDate"] = DateValue(day);
            values["endDate"] = last == day ? null : DateValue(last);
        }
        else if (external is { Start: { } start, End: { } end } && end >= start)
        {
            values["startAt"] = InstantValue(start);
            values["endAt"] = end == start ? null : InstantValue(end);
            values["timeZone"] = "UTC";
        }
        else
        {
            return null;
        }

        return values;
    }

    private static void Timed(JsonObject values, CalendarActivityRow row, DateTimeOffset start, DateTimeOffset end)
    {
        bool fromAllDay = row.IsAllDay && row.StartDate is not null;
        bool dueOnly = !fromAllDay && row.StartAt is null && row.DueAt is not null;
        bool defaultLength = end - start == DefaultDuration;
        if (row.IsAllDay)
        {
            values["isAllDay"] = false;
            values["startDate"] = null;
            values["endDate"] = null;
        }

        if (dueOnly)
        {
            // Yalnız vadesi olan aktivitede vade taşınır; süre değiştirildiyse zaman bloğu da yazılır.
            values["dueAt"] = InstantValue(start);
            if (defaultLength || end == start)
            {
                return;
            }
        }

        values["startAt"] = InstantValue(start);
        bool keepOpenEnd = end == start || (!fromAllDay && row.EndAt is null && defaultLength);
        values["endAt"] = keepOpenEnd ? null : InstantValue(end);
    }

    private static long Seconds(DateTimeOffset value) => value.UtcTicks / TimeSpan.TicksPerSecond;

    private static string DateValue(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string InstantValue(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    // Vekil çift ortadan bölünmez.
    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)].TrimEnd();
}

/// <summary>
/// Ters eşleme sonucu: <see cref="Values"/> aktiviteye yazılacak alanlar (boşsa fark yok), <see cref="Ignored"/> takvimde geri yazılmayan bir
/// fark olduğunu gösterir (olay CRM değeriyle yeniden yazılmalıdır).
/// </summary>
internal sealed record CalendarReverse(JsonObject Values, bool Ignored);
