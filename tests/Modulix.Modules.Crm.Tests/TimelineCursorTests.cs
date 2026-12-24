using Microsoft.AspNetCore.Http;
using Modulix.Modules.Crm.Contracts.Timeline;
using Modulix.Modules.Crm.Endpoints;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Çizelge imleci sayfa sınırında aynı anı taşıyan satırları atlamaz (ADR-0053); sahte kaynak imleci sınır hariç uygular.</summary>
public class TimelineCursorTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Rows_sharing_the_boundary_instant_arrive_complete_and_once()
    {
        var first = new FakeSource("test.a", 3, 2);
        var second = new FakeSource("test.b", 2, 1);

        var pages = await ReadAllAsync(2, first, second);

        // İlk sayfada yalnız 3 anı kalır: 2 anındaki iki satır birlikte sonraki sayfaya geçer.
        Assert.Single(pages[0].Items);
        var ids = pages.SelectMany(p => p.Items).Select(i => i.RecordId).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(first.Ids.Concat(second.Ids).Order(), ids.Order());
    }

    [Fact]
    public async Task A_page_is_shortened_when_a_source_with_more_rows_ends_on_the_boundary()
    {
        // Kaynak istenenden az satır döndürür (ör. arada silinen kayıt): 2 anındaki diğer satırı birleşimde görünmez.
        var source = new FakeSource("test.a", 3, 2, 2) { Cap = 2 };

        var pages = await ReadAllAsync(2, source);

        Assert.Single(pages[0].Items);
        Assert.Equal(Start.AddMinutes(3), pages[0].NextBefore);
        Assert.Equal(source.Ids.Order(), pages.SelectMany(p => p.Items).Select(i => i.RecordId).Order());
    }

    [Fact]
    public async Task A_page_made_of_a_single_instant_is_kept_and_the_cursor_moves_past_it()
    {
        var source = new FakeSource("test.a", 2, 2, 2, 1);

        var page = await ReadAsync(2, null, source);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal(Start.AddMinutes(2), page.NextBefore);
    }

    [Fact]
    public async Task A_page_without_shared_instants_is_unchanged()
    {
        var source = new FakeSource("test.a", 4, 3, 2, 1);

        var page = await ReadAsync(2, null, source);

        Assert.Equal([Start.AddMinutes(4), Start.AddMinutes(3)], page.Items.Select(i => i.OccurredAt));
        Assert.Equal(Start.AddMinutes(3), page.NextBefore);
    }

    private static async Task<List<CustomerTimelineDto>> ReadAllAsync(int take, params ICustomerTimelineSource[] sources)
    {
        List<CustomerTimelineDto> pages = [];
        DateTimeOffset? before = null;
        do
        {
            var page = await ReadAsync(take, before, sources);
            pages.Add(page);
            before = page.NextBefore;
        }
        while (before is not null && pages.Count < 10);

        return pages;
    }

    private static async Task<CustomerTimelineDto> ReadAsync(int take, DateTimeOffset? before, params ICustomerTimelineSource[] sources)
    {
        var query = new CustomerTimelineQuery(Guid.NewGuid(), null, before, take);
        IResult result = await TimelineComposer.ComposeAsync(query, null, sources, CancellationToken.None);
        return Assert.IsType<CustomerTimelineDto>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
    }

    /// <summary>Verilen dakikalarda satırı olan kaynak.</summary>
    private sealed class FakeSource(string key, params int[] minutes) : ICustomerTimelineSource
    {
        private readonly List<CustomerTimelineEntry> rows =
            [.. minutes.Select(m => new CustomerTimelineEntry("test.row", Guid.NewGuid(), Start.AddMinutes(m), key))];

        public string Key => key;

        public int Cap { get; init; } = int.MaxValue;

        public IEnumerable<Guid> Ids => rows.Select(r => r.RecordId);

        public Task<CustomerTimelineSlice?> ReadAsync(CustomerTimelineQuery query, CancellationToken cancellationToken)
        {
            var matching = rows.Where(r => query.Before is not { } before || r.OccurredAt < before).OrderByDescending(r => r.OccurredAt).ToList();
            int take = Math.Min(query.Take, Cap);
            return Task.FromResult<CustomerTimelineSlice?>(new CustomerTimelineSlice([.. matching.Take(take)], matching.Count > take));
        }
    }
}
