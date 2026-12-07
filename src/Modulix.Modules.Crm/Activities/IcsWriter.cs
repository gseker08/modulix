using System.Globalization;
using System.Text;

namespace Modulix.Modules.Crm.Activities;

/// <summary>
/// Takvim akışındaki tek olay. Saatli olay için <see cref="Start"/>/<see cref="End"/>, tüm gün olay için <see cref="AllDayStart"/>/<see cref="AllDayEndInclusive"/>
/// (bitiş dahil gün) dolu olur.
/// </summary>
internal sealed record IcsEvent(
    string Uid, DateTimeOffset Stamp, DateTimeOffset? Start, DateTimeOffset? End, DateOnly? AllDayStart, DateOnly? AllDayEndInclusive,
    string Summary, string? Location, string? Url, bool Completed);

/// <summary>RFC 5545 VCALENDAR üreticisi (saf; girdi dışında bir şeye bağlı değildir). Satır sonu CRLF, satırlar 75 oktette katlanır.</summary>
internal static class IcsWriter
{
    private const int MaxLineOctets = 75;

    public static string Write(string calendarName, IEnumerable<IcsEvent> events)
    {
        StringBuilder sb = new();
        AppendLine(sb, "BEGIN:VCALENDAR");
        AppendLine(sb, "VERSION:2.0");
        AppendLine(sb, "PRODID:-//Modulix//CRM//TR");
        AppendLine(sb, "CALSCALE:GREGORIAN");
        AppendLine(sb, "METHOD:PUBLISH");
        AppendLine(sb, "X-WR-CALNAME:" + Escape(calendarName));
        foreach (IcsEvent e in events)
        {
            AppendLine(sb, "BEGIN:VEVENT");
            AppendLine(sb, "UID:" + Escape(e.Uid));
            AppendLine(sb, "DTSTAMP:" + Utc(e.Stamp));
            if (e.AllDayStart is { } day)
            {
                DateOnly lastDay = e.AllDayEndInclusive is { } end && end >= day ? end : day;
                AppendLine(sb, "DTSTART;VALUE=DATE:" + Date(day));
                AppendLine(sb, "DTEND;VALUE=DATE:" + Date(lastDay.AddDays(1)));
            }
            else if (e.Start is { } start)
            {
                AppendLine(sb, "DTSTART:" + Utc(start));
                AppendLine(sb, "DTEND:" + Utc(e.End is { } stop && stop >= start ? stop : start));
            }

            AppendLine(sb, "SUMMARY:" + Escape(e.Summary));
            if (!string.IsNullOrWhiteSpace(e.Location))
            {
                AppendLine(sb, "LOCATION:" + Escape(e.Location));
            }

            if (!string.IsNullOrWhiteSpace(e.Url))
            {
                AppendLine(sb, "URL:" + Escape(e.Url));
            }

            AppendLine(sb, "STATUS:CONFIRMED");
            AppendLine(sb, "END:VEVENT");
        }

        AppendLine(sb, "END:VCALENDAR");
        return sb.ToString();
    }

    /// <summary>Metin değeri kaçışı: \ ; , ve satır sonu (CR atılır, LF "\n" olur).</summary>
    internal static string Escape(string text)
    {
        StringBuilder sb = new(text.Length + 8);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case ';': sb.Append("\\;"); break;
                case ',': sb.Append("\\,"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Satırı 75 oktette katlar: devam satırı tek boşlukla başlar (boşluk da 75'e dahildir); çok baytlı karakter bölünmez.</summary>
    internal static void AppendLine(StringBuilder sb, string line)
    {
        int octets = 0;
        int limit = MaxLineOctets;
        for (int i = 0; i < line.Length;)
        {
            int length = char.IsHighSurrogate(line[i]) && i + 1 < line.Length ? 2 : 1;
            int size = Encoding.UTF8.GetByteCount(line.AsSpan(i, length));
            if (octets + size > limit)
            {
                sb.Append("\r\n ");
                octets = 1;
            }

            sb.Append(line, i, length);
            octets += size;
            i += length;
        }

        sb.Append("\r\n");
    }

    private static string Utc(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Date(DateOnly value) => value.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
}
