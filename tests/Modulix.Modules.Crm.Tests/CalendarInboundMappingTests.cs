using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Tests;

public sealed class CalendarInboundMappingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 12, 24);

    private static CalendarActivityRow Row(
        bool isPrivate = false, bool allDay = false, DateOnly? startDate = null, DateOnly? endDate = null, DateTimeOffset? startAt = null,
        DateTimeOffset? endAt = null, DateTimeOffset? dueAt = null) =>
        new(Guid.NewGuid(), "Toplantı", ActivityStatus.Open, Guid.NewGuid(), isPrivate, allDay, startDate, endDate, startAt, endAt, dueAt,
            "Ofis", null, Start);

    private static CalendarExternalEvent Timed(DateTimeOffset start, DateTimeOffset end, string? title = "Toplantı", string? location = "Ofis") =>
        new(Start, false, false, title, location, start, end, null, null);

    private static CalendarExternalEvent AllDay(DateOnly day, DateOnly endExclusive) =>
        new(Start, false, false, "Toplantı", "Ofis", null, null, day, endExclusive);

    private static CalendarReverse Reverse(CalendarActivityRow row, CalendarExternalEvent external) =>
        CalendarActivitySource.Reverse(row, CalendarActivitySource.Project(row, "Meşgul")!, external);

    [Fact]
    public void Round_trip_produces_no_change()
    {
        CalendarActivityRow timed = Row(startAt: Start, endAt: Start.AddHours(1));
        CalendarActivityRow days = Row(allDay: true, startDate: Day, endDate: Day.AddDays(2));
        CalendarActivityRow due = Row(dueAt: Start);

        foreach (CalendarReverse reverse in new[]
        {
            Reverse(timed, Timed(Start, Start.AddHours(1))),
            Reverse(days, AllDay(Day, Day.AddDays(3))),
            Reverse(due, Timed(Start, Start.AddMinutes(30))),
        })
        {
            Assert.Empty(reverse.Values);
            Assert.False(reverse.Ignored);
        }
    }

    [Fact]
    public void All_day_exclusive_end_becomes_inclusive_end_date()
    {
        CalendarReverse reverse = Reverse(Row(startAt: Start, endAt: Start.AddHours(1)), AllDay(Day, Day.AddDays(2)));

        Assert.True(reverse.Values["isAllDay"]!.GetValue<bool>());
        Assert.Equal("2026-12-24", reverse.Values["startDate"]!.GetValue<string>());
        Assert.Equal("2026-12-25", reverse.Values["endDate"]!.GetValue<string>());
        Assert.Null(reverse.Values["startAt"]);
        Assert.True(reverse.Values.ContainsKey("endAt"));
    }

    [Fact]
    public void Moved_timed_event_updates_times_title_and_location()
    {
        CalendarReverse reverse = Reverse(
            Row(startAt: Start, endAt: Start.AddHours(1)), Timed(Start.AddHours(2), Start.AddHours(4), "Yeni başlık", null));

        Assert.Equal("2026-12-24T12:00:00Z", reverse.Values["startAt"]!.GetValue<string>());
        Assert.Equal("2026-12-24T14:00:00Z", reverse.Values["endAt"]!.GetValue<string>());
        Assert.Equal("Yeni başlık", reverse.Values["subject"]!.GetValue<string>());
        Assert.True(reverse.Values.ContainsKey("location"));
        Assert.Null(reverse.Values["location"]);
    }

    [Fact]
    public void Moved_due_only_activity_moves_due_date()
    {
        CalendarReverse reverse = Reverse(Row(dueAt: Start), Timed(Start.AddDays(1), Start.AddDays(1).AddMinutes(30)));

        Assert.Equal("2026-12-25T10:00:00Z", reverse.Values["dueAt"]!.GetValue<string>());
        Assert.False(reverse.Values.ContainsKey("startAt"));
    }

    [Fact]
    public void Invalid_range_is_rejected()
    {
        CalendarReverse timed = Reverse(Row(startAt: Start, endAt: Start.AddHours(1)), Timed(Start, Start.AddHours(-1)));
        CalendarReverse days = Reverse(Row(allDay: true, startDate: Day), AllDay(Day, Day));

        Assert.True(timed.Ignored);
        Assert.Empty(timed.Values);
        Assert.True(days.Ignored);
        Assert.Empty(days.Values);
    }

    [Fact]
    public void Private_activity_keeps_title_and_location()
    {
        CalendarReverse reverse = Reverse(
            Row(isPrivate: true, startAt: Start, endAt: Start.AddHours(1)),
            Timed(Start.AddHours(1), Start.AddHours(2), "Gizli ayrıntı", "Başka yer"));

        Assert.True(reverse.Ignored);
        Assert.False(reverse.Values.ContainsKey("subject"));
        Assert.False(reverse.Values.ContainsKey("location"));
        Assert.True(reverse.Values.ContainsKey("startAt"));
    }
}
