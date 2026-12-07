using System.Text;
using Modulix.Modules.Crm.Activities;

namespace Modulix.Modules.Crm.Tests;

public sealed class IcsWriterTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static IcsEvent Timed(string summary, string? location = null) =>
        new("a@modulix", Stamp, new DateTimeOffset(2026, 12, 8, 13, 30, 0, TimeSpan.FromHours(3)), new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.FromHours(3)),
            null, null, summary, location, null, false);

    [Fact]
    public void EmptyList_IsValidCalendar()
    {
        string ics = IcsWriter.Write("Modulix", []);
        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Modulix//CRM//TR\r\nCALSCALE:GREGORIAN\r\n", ics);
        Assert.Contains("X-WR-CALNAME:Modulix\r\n", ics);
        Assert.EndsWith("END:VCALENDAR\r\n", ics);
        Assert.DoesNotContain("BEGIN:VEVENT", ics);
    }

    [Fact]
    public void TimedEvent_ConvertsToUtc()
    {
        string ics = IcsWriter.Write("x", [Timed("Toplantı")]);
        Assert.Contains("DTSTART:20261208T103000Z\r\n", ics);
        Assert.Contains("DTEND:20261208T110000Z\r\n", ics);
        Assert.Contains("DTSTAMP:20261207T090000Z\r\n", ics);
        Assert.Contains("STATUS:CONFIRMED\r\n", ics);
        Assert.DoesNotContain("DESCRIPTION", ics);
    }

    [Fact]
    public void AllDayEvent_EndIsExclusiveNextDay()
    {
        IcsEvent e = new("b@modulix", Stamp, null, null, new DateOnly(2026, 12, 30), new DateOnly(2026, 12, 31), "Tatil", null, null, false);
        string ics = IcsWriter.Write("x", [e]);
        Assert.Contains("DTSTART;VALUE=DATE:20261230\r\n", ics);
        Assert.Contains("DTEND;VALUE=DATE:20270101\r\n", ics);
    }

    [Fact]
    public void Text_IsEscaped()
    {
        string ics = IcsWriter.Write("x", [Timed("a\\b;c,d\r\ne", "Ofis; kat 2")]);
        Assert.Contains("SUMMARY:a\\\\b\\;c\\,d\\ne\r\n", ics);
        Assert.Contains("LOCATION:Ofis\\; kat 2\r\n", ics);
    }

    [Fact]
    public void LongLine_FoldsAt75Octets_WithoutSplittingMultiByteCharacters()
    {
        string ics = IcsWriter.Write("x", [Timed(new string('ğ', 100) + "😀" + new string('ş', 50))]);
        string[] lines = ics.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.All(lines, l => Assert.True(Encoding.UTF8.GetByteCount(l) <= 75, l));
        Assert.Contains(lines, l => l.StartsWith(' '));
        string unfolded = ics.Replace("\r\n ", string.Empty);
        Assert.Contains("SUMMARY:" + new string('ğ', 100) + "😀" + new string('ş', 50) + "\r\n", unfolded);
    }
}
