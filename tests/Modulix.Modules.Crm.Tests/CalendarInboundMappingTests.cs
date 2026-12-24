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

    [Fact]
    public void Synced_hash_is_equal_after_a_round_trip_and_changes_only_with_synced_fields()
    {
        CalendarActivityEvent timed = CalendarActivitySource.Project(Row(startAt: Start, endAt: Start.AddHours(1)), "Meşgul")!;
        CalendarActivityEvent days = CalendarActivitySource.Project(Row(allDay: true, startDate: Day, endDate: Day.AddDays(2)), "Meşgul")!;
        CalendarExternalEvent same = Timed(Start, Start.AddHours(1), " Toplantı ", "Ofis ");
        string hash = CalendarActivitySource.SyncedHash(timed);

        Assert.Equal(hash, CalendarActivitySource.SyncedHash(same));
        Assert.Equal(hash, CalendarActivitySource.SyncedHash(same with { UpdatedAt = Start.AddDays(1) }));
        Assert.Equal(CalendarActivitySource.SyncedHash(days), CalendarActivitySource.SyncedHash(AllDay(Day, Day.AddDays(3))));
        Assert.Equal(
            CalendarActivitySource.SyncedHash(timed with { Location = null }),
            CalendarActivitySource.SyncedHash(same with { Location = string.Empty }));
        foreach (CalendarExternalEvent changed in new[]
        {
            same with { Title = "Başka" },
            same with { Location = "Başka" },
            same with { Start = Start.AddMinutes(1) },
            same with { End = Start.AddHours(2) },
            AllDay(Day, Day.AddDays(1)),
        })
        {
            Assert.NotEqual(hash, CalendarActivitySource.SyncedHash(changed));
        }

        Assert.NotEqual(CalendarActivitySource.SyncedHash(days), CalendarActivitySource.SyncedHash(AllDay(Day, Day.AddDays(2))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Google_and_graph_responses_of_the_same_event_give_the_same_hash(bool allDay)
    {
        string google = allDay
            ? """{"summary":"Toplantı","location":"Ofis","start":{"date":"2026-12-24"},"end":{"date":"2026-12-25"}}"""
            : """{"summary":"Toplantı","location":"Ofis","start":{"dateTime":"2026-12-24T13:00:00+03:00"},"end":{"dateTime":"2026-12-24T14:00:00+03:00"}}""";
        string graph = allDay
            ? """{"subject":"Toplantı","location":{"displayName":"Ofis"},"isAllDay":true,"start":{"dateTime":"2026-12-23T21:00:00.0000000"},"end":{"dateTime":"2026-12-24T21:00:00.0000000"}}"""
            : """{"subject":"Toplantı","location":{"displayName":"Ofis"},"isAllDay":false,"start":{"dateTime":"2026-12-24T10:00:00.0000000"},"end":{"dateTime":"2026-12-24T11:00:00.0000000"}}""";

        CalendarRead first = await new GoogleCalendarOAuthClient(new Responses(google), null!).GetEventAsync("t", "1", CancellationToken.None);
        CalendarRead second = await new MicrosoftCalendarOAuthClient(new Responses(graph), null!).GetEventAsync("t", "1", CancellationToken.None);

        Assert.Equal(CalendarActivitySource.SyncedHash(first.Event!), CalendarActivitySource.SyncedHash(second.Event!));
    }

    [Fact]
    public void Removed_location_that_mirrored_the_meeting_link_is_ignored()
    {
        CalendarActivityRow row = Row(startAt: Start, endAt: Start.AddHours(1)) with { Location = null, OnlineMeetingUrl = "https://toplanti.test/1" };

        CalendarReverse reverse = Reverse(row, Timed(Start, Start.AddHours(1), location: null));

        Assert.Empty(reverse.Values);
        Assert.True(reverse.Ignored);
    }

    private sealed class Responses(string json) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
    }

    private static CalendarExternalEvent Fresh(
        DateTimeOffset? start = null, DateTimeOffset? end = null, DateOnly? day = null, DateOnly? endDay = null, string? title = "Yeni",
        bool recurring = false, bool restricted = false, DateTimeOffset? created = null) =>
        new(Start, false, recurring, title, " Ofis ", start, end, day, endDay, created ?? Start, restricted);

    [Fact]
    public void New_timed_event_maps_to_activity_values()
    {
        System.Text.Json.Nodes.JsonObject values = CalendarActivitySource.NewActivity(
            Fresh(Start, Start.AddHours(1)), Start, "(Başlıksız)")!;

        Assert.Equal("Yeni", values["subject"]!.GetValue<string>());
        Assert.Equal("Ofis", values["location"]!.GetValue<string>());
        Assert.Equal("2026-12-24T10:00:00Z", values["startAt"]!.GetValue<string>());
        Assert.Equal("2026-12-24T11:00:00Z", values["endAt"]!.GetValue<string>());
        Assert.Equal("UTC", values["timeZone"]!.GetValue<string>());
    }

    [Fact]
    public void New_all_day_event_uses_inclusive_end_date()
    {
        System.Text.Json.Nodes.JsonObject values = CalendarActivitySource.NewActivity(
            Fresh(day: Day, endDay: Day.AddDays(2)), Start, "(Başlıksız)")!;

        Assert.True(values["isAllDay"]!.GetValue<bool>());
        Assert.Equal("2026-12-24", values["startDate"]!.GetValue<string>());
        Assert.Equal("2026-12-25", values["endDate"]!.GetValue<string>());
    }

    [Fact]
    public void New_event_title_is_defaulted_and_truncated()
    {
        Assert.Equal("(Başlıksız)", CalendarActivitySource.NewActivity(
            Fresh(Start, Start, title: "  "), Start, "(Başlıksız)")!["subject"]!.GetValue<string>());
        Assert.Equal(Activity.SubjectMaxLength, CalendarActivitySource.NewActivity(
            Fresh(Start, Start, title: new string('a', Activity.SubjectMaxLength + 5)), Start, "(Başlıksız)")!["subject"]!
            .GetValue<string>().Length);
    }

    [Fact]
    public void Private_recurring_and_old_events_are_not_imported()
    {
        foreach (CalendarExternalEvent external in new[]
        {
            Fresh(Start, Start, restricted: true),
            Fresh(Start, Start, recurring: true),
            Fresh(Start, Start, created: Start.AddMinutes(-6)),
        })
        {
            Assert.Null(CalendarActivitySource.NewActivity(external, Start, "(Başlıksız)"));
        }
    }
}
