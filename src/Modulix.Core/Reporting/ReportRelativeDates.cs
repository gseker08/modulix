using System.Globalization;
using Modulix.Core.Contracts.Reporting;

namespace Modulix.Core.Reporting;

public enum RelativeRange
{
    Today = 1,
    ThisWeek = 2,
    ThisMonth = 3,
    ThisQuarter = 4,
    ThisYear = 5,
    LastMonth = 6,
    NextMonth = 7,
    LastDays = 8,
    NextDays = 9,
}

/// <summary>Göreli tarih ifadesi; <see cref="Days"/> yalnızca son/önümüzdeki N gün için doludur.</summary>
public readonly record struct RelativeDate(RelativeRange Range, int Days = 0);

/// <summary>
/// Göreli tarih hesabı (saf: saat bilmez, "bugün" dışarıdan verilir). Sınır günleri dahildir; hafta Pazartesi başlar; "bu X" dönemin tamamıdır;
/// son ve önümüzdeki N gün bugünü içerir; çeyrek ve yıl takvim çeyreği/yılıdır (mali takvim değil).
/// </summary>
public static class ReportRelativeDates
{
    public const int MaxDays = 365;

    private const string LastDaysPrefix = "lastDays:";
    private const string NextDaysPrefix = "nextDays:";

    public static bool TryParse(string? value, out RelativeDate date)
    {
        date = value switch
        {
            "today" => new(RelativeRange.Today),
            "thisWeek" => new(RelativeRange.ThisWeek),
            "thisMonth" => new(RelativeRange.ThisMonth),
            "thisQuarter" => new(RelativeRange.ThisQuarter),
            "thisYear" => new(RelativeRange.ThisYear),
            "lastMonth" => new(RelativeRange.LastMonth),
            "nextMonth" => new(RelativeRange.NextMonth),
            _ when value is not null && value.StartsWith(LastDaysPrefix, StringComparison.Ordinal) => Days(RelativeRange.LastDays, value[LastDaysPrefix.Length..]),
            _ when value is not null && value.StartsWith(NextDaysPrefix, StringComparison.Ordinal) => Days(RelativeRange.NextDays, value[NextDaysPrefix.Length..]),
            _ => default,
        };
        return date.Range != default;
    }

    private static RelativeDate Days(RelativeRange range, string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 1 and <= MaxDays ? new(range, days) : default;

    /// <summary>Dönemin ilk ve son günü (ikisi de dahil).</summary>
    public static (DateOnly From, DateOnly To) Bounds(RelativeDate date, DateOnly today)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var quarter = new DateOnly(today.Year, ((today.Month - 1) / 3 * 3) + 1, 1);
        return date.Range switch
        {
            RelativeRange.Today => (today, today),
            RelativeRange.ThisWeek => (week, week.AddDays(6)),
            RelativeRange.ThisMonth => (month, month.AddMonths(1).AddDays(-1)),
            RelativeRange.ThisQuarter => (quarter, quarter.AddMonths(3).AddDays(-1)),
            RelativeRange.ThisYear => (new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31)),
            RelativeRange.LastMonth => (month.AddMonths(-1), month.AddDays(-1)),
            RelativeRange.NextMonth => (month.AddMonths(1), month.AddMonths(2).AddDays(-1)),
            RelativeRange.LastDays => (today.AddDays(1 - date.Days), today),
            RelativeRange.NextDays => (today, today.AddDays(date.Days - 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(date)),
        };
    }

    /// <summary>
    /// Doğrulanmış tanımdaki her göreli koşulu "başlangıçtan büyük eşit VE bitişten küçük eşit" grubuna çevirir. Sonuç yalnızca o çalıştırma
    /// içindir, saklanmaz.
    /// </summary>
    public static ReportSpec Expand(ReportSpec spec, DateOnly today) =>
        spec.Leaves().Any(f => f.Operator == FilterOperator.Relative) ? spec with { Filters = Expand(spec.Filters, today) } : spec;

    private static IReadOnlyList<ReportFilter> Expand(IReadOnlyList<ReportFilter> filters, DateOnly today) =>
        [.. filters.Select(f =>
        {
            if (f.IsGroup)
            {
                return f with { Items = Expand(f.Items ?? [], today) };
            }

            if (f.Operator != FilterOperator.Relative)
            {
                return f;
            }

            if (!TryParse(f.Value, out var date))
            {
                throw new FormatException("Göreli tarih ifadesi geçersiz.");
            }

            var (from, to) = Bounds(date, today);
            return new ReportFilter(string.Empty, FilterOperator.AllOf, Items:
            [
                new ReportFilter(f.Field, FilterOperator.GreaterOrEqual, Iso(from)),
                new ReportFilter(f.Field, FilterOperator.LessOrEqual, Iso(to)),
            ]);
        })];

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Zaman damgası sütununda depo gün sınırını kendi saatine göre yorumlayabilir; bir gün geniş okunur, kesin süzgeç bellektedir.</summary>
    public static string WidenDay(string value, int days)
    {
        DateOnly date = DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Takvimin ucundaki tarih genişletilemez (AddDays taşar); olduğu gibi kalır, kesin süzgeç yine bellektedir.
        bool atEdge = days < 0 ? date.DayNumber < -days : DateOnly.MaxValue.DayNumber - date.DayNumber < days;
        return (atEdge ? date : date.AddDays(days)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
