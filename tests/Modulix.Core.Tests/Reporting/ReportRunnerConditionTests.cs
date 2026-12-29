using System.Reflection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Customization;
using Modulix.Core.Lookups;
using Modulix.Core.Modules;
using Modulix.Core.Reporting;
using System.Text.Json.Nodes;

namespace Modulix.Core.Tests.Reporting;

/// <summary>
/// Çalıştırıcının koşul ağacı davranışı, veritabanı olmadan: depo süzgecine itme, firmanın saat dilimindeki "bugün", iç gruptaki türetilmiş
/// sütun ve yetkisiz/geçersiz tanımda hiç okuma yapılmaması. Depo taklidi süzgeçleri kaydeder ve "stage" süzgecini gerçekten uygular.
/// </summary>
public sealed class ReportRunnerConditionTests
{
    private static readonly Guid Ayse = Guid.NewGuid();
    private static readonly Guid Bora = Guid.NewGuid();
    private static readonly Guid Support = Guid.NewGuid();

    private static readonly DatasetDefinition Data = new("sales.deals", "Anlaşmalar", "sales.deal", 1,
    [
        new DatasetColumn("title", "Başlık", DatasetColumnKind.Text, ColumnUse.Filter | ColumnUse.Show),
        new DatasetColumn("stage", "Aşama", DatasetColumnKind.Choice, ColumnUse.Filter | ColumnUse.Show)
            { Options = [new("new", "Yeni"), new("won", "Kazanıldı")], StoreFilter = "stage" },
        new DatasetColumn("seenAt", "Görülme", DatasetColumnKind.DateTime, ColumnUse.Filter | ColumnUse.Show)
            { StoreFilterFrom = "seenFrom", StoreFilterTo = "seenTo" },
        new DatasetColumn("ownerId", "Sorumlu", DatasetColumnKind.User, ColumnUse.Filter | ColumnUse.Show),
        new DatasetColumn("ownerUnit", "Departman", DatasetColumnKind.BusinessUnit, ColumnUse.Filter | ColumnUse.Show) { DerivedFrom = "ownerId" },
    ])
    {
        DefaultColumns = ["title"],
    };

    private readonly List<IReadOnlyDictionary<string, string>> reads = [];
    private HashSet<string> permissions = [];

    private static ReportFilter Group(FilterOperator op, params ReportFilter[] items) => new(string.Empty, op, Items: items);

    private static ReportFilter Stage(string stage) => new("stage", FilterOperator.Equals, stage);

    [Fact]
    public async Task Conditions_under_an_or_group_are_not_pushed_to_the_store()
    {
        var result = await RunAsync(Group(FilterOperator.AnyOf, Stage("new"), Stage("won")));

        Assert.Equal(["Eski", "Yeni"], Titles(result));
        Assert.Empty(Assert.Single(reads));
    }

    [Fact]
    public async Task And_conditions_are_pushed_even_inside_an_all_of_group()
    {
        var result = await RunAsync(Group(FilterOperator.AllOf, Stage("won")), Group(FilterOperator.AnyOf, Stage("new"), Stage("won")));

        Assert.Equal(["Eski"], Titles(result));
        Assert.Equal([("stage", "won")], Assert.Single(reads).Select(p => (p.Key, p.Value)));
    }

    [Fact]
    public async Task Relative_dates_use_the_tenant_day_and_widen_the_store_range_for_date_times()
    {
        // UTC 31.12.2026 21:30, İstanbul'da 01.01.2027'dir: "bu yıl" 2027'dir.
        var result = await RunAsync(new ReportFilter("seenAt", FilterOperator.Relative, "thisYear"));

        Assert.Equal(["Yeni"], Titles(result));
        var pushed = Assert.Single(reads);
        Assert.Equal(("2026-12-31", "2028-01-01"), (pushed["seenFrom"], pushed["seenTo"]));
    }

    [Fact]
    public async Task A_derived_column_is_filled_when_it_appears_only_inside_a_nested_group()
    {
        var result = await RunAsync(Group(FilterOperator.AnyOf,
            new ReportFilter("title", FilterOperator.Equals, "yok"),
            Group(FilterOperator.AllOf, new ReportFilter("ownerUnit", FilterOperator.Equals, Support.ToString()))));

        Assert.Equal(["Yeni"], Titles(result));
    }

    [Fact]
    public async Task A_hidden_column_in_a_nested_group_is_forbidden_and_nothing_is_read()
    {
        var spec = Group(FilterOperator.AnyOf, Stage("new"), Group(FilterOperator.AllOf, new ReportFilter("title", FilterOperator.Contains, "E")));

        var result = await RunAsync(spec);
        Assert.Equal(ReportRunStatus.Ok, result.Status);

        reads.Clear();
        permissions = null!;
        var hidden = await RunAsync(spec);
        Assert.Equal(ReportRunStatus.Forbidden, hidden.Status);
        Assert.Empty(hidden.Rows);
        Assert.Empty(reads);
    }

    [Fact]
    public async Task An_invalid_tree_reads_nothing()
    {
        var result = await RunAsync(Group(FilterOperator.AnyOf));

        Assert.Equal(ReportRunStatus.Invalid, result.Status);
        Assert.Empty(reads);
    }

    private static string[] Titles(ReportResult result) => [.. result.Rows.Select(r => (string)r.Cells[0]!).Order()];

    /// <summary><see cref="permissions"/> null ise çağıranın "title" alanını görme izni yoktur.</summary>
    private Task<ReportResult> RunAsync(params ReportFilter[] filters)
    {
        var granted = permissions is null ? new HashSet<string>() : new HashSet<string> { "sales.deals.title" };
        var access = Fake<ICurrentAccess>((method, _) => method switch
        {
            nameof(ICurrentAccess.IsModuleEnabledAsync) => Task.FromResult(true),
            nameof(ICurrentAccess.GetPermissionsAsync) => Task.FromResult<IReadOnlySet<string>>(granted),
            _ => null,
        });
        var records = Fake<IRecordAccess>((method, _) => method == nameof(IRecordAccess.CanAsync) ? Task.FromResult(true) : null);
        var resolver = new ReportColumnResolver(new ModuleCatalog([new CoreModule(), new SalesModule()]), access, records, Fake<ICustomFieldService>((_, _) => null));
        var pipeline = Fake<IRecordPipeline>((method, args) => method == nameof(IRecordPipeline.QueryAsync) ? Query((RecordQuery)args[0]!) : null);
        var units = Fake<IBusinessUnitDirectory>((method, _) => method == nameof(IBusinessUnitDirectory.UnitsOfUsersAsync)
            ? Task.FromResult<IReadOnlyDictionary<Guid, Guid>>(new Dictionary<Guid, Guid> { [Ayse] = Support })
            : null);
        var clock = Fake<ITenantClock>((_, _) => Task.FromResult(
            new TenantDay(new DateTimeOffset(2026, 12, 31, 21, 30, 0, TimeSpan.Zero), ReportingKit.Istanbul)));
        var runner = new ReportRunner(resolver, pipeline, Fake<IChoiceLists>((_, _) => null), Fake<ILookupSearch>((_, _) => null),
            Fake<ITenantMembers>((_, _) => null), units, Fake<ITeamDirectory>((_, _) => null), clock);

        return runner.RunAsync(new ReportRunRequest(new ReportSpec(Data.Key, ["title"], filters, [], [], null, ChartKind.None)), CancellationToken.None);
    }

    private Task<RecordResult<RecordPage>> Query(RecordQuery query)
    {
        var filters = query.Filters ?? new Dictionary<string, string>();
        reads.Add(filters);
        RecordData[] rows =
        [
            Row("Eski", "won", "2026-06-01T10:00:00Z", Bora),
            Row("Yeni", "new", "2027-01-01T10:00:00Z", Ayse),
        ];
        RecordData[] matched = [.. rows.Where(r => !filters.TryGetValue("stage", out var stage) || (string)r.Values["stage"]! == stage)];
        return Task.FromResult(RecordResult<RecordPage>.Ok(new RecordPage(matched, 1, query.PageSize, matched.Length)));
    }

    private static RecordData Row(string title, string stage, string seenAt, Guid owner) => new("sales.deal", Guid.NewGuid(), 1,
        new JsonObject { ["title"] = title, ["stage"] = stage, ["seenAt"] = seenAt, ["ownerId"] = owner.ToString() });

    private static T Fake<T>(Func<string, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, FakeProxy>();
        ((FakeProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    /// <summary>Yalnızca testin beklediği üyeler yanıtlanır; diğer çağrı testi düşürür.</summary>
    public class FakeProxy : DispatchProxy
    {
        public Func<string, object?[], object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler(targetMethod!.Name, args ?? []) ?? throw new NotSupportedException(targetMethod.Name);
    }

    private sealed class SalesModule : IModule
    {
        public string Key => "sales";

        public string DisplayName => "Satış";

        public IReadOnlyList<PermissionDefinition> Permissions => [new("sales.deals.title", "Başlık")];

        public IReadOnlyList<SensitiveFields> SensitiveFields => [new("sales.deal", "sales.deals.title", ["title"])];

        public ModuleReporting Reports => new([Data], []);
    }
}
