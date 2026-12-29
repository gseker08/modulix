using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// VE/VEYA koşul grupları, göreli tarih ve liste sıralaması. Mutlu yol, doğrulama, tenant izolasyonu ve yetki.
/// </summary>
public partial class ReportCenterTests
{
    private static ReportFilterDto Condition(string field, string op, string? value = null) => new() { Field = field, Operator = op, Value = value };

    private static ReportFilterDto AnyOf(params ReportFilterDto[] items) => new() { Operator = "anyOf", Items = [.. items] };

    private static ReportFilterDto AllOf(params ReportFilterDto[] items) => new() { Operator = "allOf", Items = [.. items] };

    private static ReportSpecDto Titles(params ReportFilterDto[] filters) => new() { Dataset = Opportunities, Columns = ["title"], Filters = [.. filters] };

    /// <summary>Başlık sütunu adıyla bulunur: özet ayrıntısında (drill) sütun sırası tanımın sütun listesi değildir.</summary>
    private static string[] TitlesOf(ReportResultDto result)
    {
        int titleAt = result.Columns.ToList().FindIndex(c => c.Key == "title");
        return [.. result.Rows.Select(r => r.Cells[titleAt].GetString()!).Order()];
    }

    /// <summary>"Açık A" ve "Açık B" açık, "Kazanılan" kazanılmıştır.</summary>
    private static async Task SeedConditionsAsync(Setup s)
    {
        await OpenAsync(s.Admin, s.CompanyId, "Açık A", 100m);
        await OpenAsync(s.Admin, s.CompanyId, "Açık B", 500m);
        await WinAsync(s.Admin, await OpenAsync(s.Admin, s.CompanyId, "Kazanılan", 900m));
    }

    [Fact]
    public async Task An_or_group_on_a_store_filtered_column_returns_the_records_of_both_branches()
    {
        var s = await SetUpAsync();
        await SeedConditionsAsync(s);

        // "status" depo süzgeçli sütundur: VEYA dalları depoya itilirse bir dal kaybolur.
        var both = await RunAsync(s.Admin, Titles(AnyOf(Condition("status", "equals", "Won"), Condition("status", "equals", "Open"))));
        Assert.Equal(["Açık A", "Açık B", "Kazanılan"], TitlesOf(both));

        // A VE (B VEYA C) ve üç seviye.
        var nested = await RunAsync(s.Admin, Titles(
            Condition("amount", "greater", "200"),
            AnyOf(Condition("status", "equals", "Won"), AllOf(Condition("status", "equals", "Open"), Condition("title", "contains", "B")))));
        Assert.Equal(["Açık B", "Kazanılan"], TitlesOf(nested));
    }

    [Fact]
    public async Task A_grouped_report_is_saved_reopened_and_its_summary_detail_and_export_agree()
    {
        var s = await SetUpAsync();
        await SeedConditionsAsync(s);
        var spec = new ReportSpecDto
        {
            Dataset = Opportunities,
            Columns = ["title"],
            Filters = [AnyOf(Condition("status", "equals", "Won"), Condition("amount", "less", "200"))],
            Groups = [new() { Field = "status" }],
            Measures = [new() { Aggregation = "count" }, new() { Field = "amount", Aggregation = "sum" }],
        };

        var saved = await SaveAsync(s.Admin, "Koşul gruplu", spec);
        var reopened = await ReadAsync<ReportDetailDto>(await s.Admin.GetAsync($"{Reports}/{saved.Summary.Id}"));

        var group = Assert.Single(reopened.Spec.Filters);
        Assert.Equal(("anyOf", ""), (group.Operator, group.Field));
        Assert.Equal(["status", "amount"], group.Items!.Select(i => i.Field));
        Assert.Equal("ok", reopened.Summary.Health);

        var summary = await RunAsync(s.Admin, reopened.Spec);
        Assert.Equal(2, summary.RowsMatched);
        var won = summary.Rows.Single(r => r.Keys[0] == "Won");
        var detail = await RunAsync(s.Admin, reopened.Spec, new ReportDrillDto(won.Keys, won.Currency));
        Assert.Equal(["Kazanılan"], TitlesOf(detail));
        Assert.Equal(Cell(won, 3), Cell(detail.Totals.Single(), 3));

        var export = await ReadAsync<ReportExportDto>(
            await s.Admin.PostAsJsonAsync($"{Reports}/exports", new ExportReportRequest(Titles(spec.Filters[0]), "Gruplu")), HttpStatusCode.Created);
        Assert.Equal(2, export.RowCount);
        var csv = Encoding.UTF8.GetString(await (await s.Admin.GetAsync($"{Reports}/exports/{export.Id}/download")).Content.ReadAsByteArrayAsync());
        Assert.Contains("Açık A", csv);
        Assert.Contains("Kazanılan", csv);
        Assert.DoesNotContain("Açık B", csv);
    }

    [Fact]
    public async Task Relative_dates_are_stored_as_expressions_and_evaluated_at_run_time()
    {
        var s = await SetUpAsync();
        await OpenAsync(s.Admin, s.CompanyId, "Yirmi gün sonra", 10m);

        var saved = await SaveAsync(s.Admin, "Yaklaşanlar", Titles(Condition("expectedCloseDate", "relative", "nextDays:40")));

        var stored = Assert.Single(saved.Spec.Filters);
        Assert.Equal(("relative", "nextDays:40"), (stored.Operator, stored.Value));
        Assert.Equal(["Yirmi gün sonra"], TitlesOf(await RunAsync(s.Admin, saved.Spec)));
        Assert.Empty((await RunAsync(s.Admin, Titles(AllOf(Condition("expectedCloseDate", "relative", "lastDays:5"))))).Rows);
    }

    [Fact]
    public async Task A_derived_column_filters_correctly_inside_a_nested_group()
    {
        var s = await SetUpAsync();
        var org = await SeedOrgAsync(s);

        var result = await RunAsync(s.Admin, Titles(
            OwnedBy(org.Owners),
            AnyOf(Condition("title", "equals", "A1"), AllOf(Condition("ownerUnit", "equals", org.SupportUnit.ToString())))));

        Assert.Equal(["A1", "C1"], TitlesOf(result));
    }

    [Fact]
    public async Task Invalid_condition_trees_do_not_read_data_and_cannot_be_saved()
    {
        var s = await SetUpAsync();
        await SeedConditionsAsync(s);
        var leaf = Condition("title", "contains", "A");
        ReportFilterDto[] broken =
        [
            AnyOf(),
            AllOf(AllOf(AllOf(leaf))),
            AnyOf([.. Enumerable.Range(0, 21).Select(_ => leaf)]),
            Condition("expectedCloseDate", "relative", "nextDays:0"),
            Condition("title", "relative", "today"),
        ];

        foreach (var filter in broken)
        {
            var result = await RunAsync(s.Admin, Titles(filter));
            Assert.Equal("invalid", result.Status);
            Assert.Empty(result.Rows);
            Assert.Equal(0, result.RowsRead);
        }

        var save = await s.Admin.PostAsJsonAsync(Reports, new SaveReportRequest("Boş grup", null, Titles(AnyOf())));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, save.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Admin.GetAsync($"{Reports}?sort=owner")).StatusCode);
    }

    [Fact]
    public async Task An_unreadable_stored_definition_never_runs_without_its_conditions()
    {
        var s = await SetUpAsync();
        await SeedConditionsAsync(s);
        var saved = await SaveAsync(s.Admin, "Bozulacak", Titles(Condition("status", "equals", "Won")));
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Reports.Where(r => r.Id == saved.Summary.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.SpecJson, "bozuk"));
        }

        var detail = await ReadAsync<ReportDetailDto>(await s.Admin.GetAsync($"{Reports}/{saved.Summary.Id}"));

        var result = await RunAsync(s.Admin, detail.Spec);
        Assert.Equal("invalid", result.Status);
        Assert.Empty(result.Rows);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsync($"{Reports}/{saved.Summary.Id}/exports", null)).StatusCode);
    }

    [Fact]
    public async Task A_hidden_column_inside_a_nested_group_forbids_run_drill_and_export()
    {
        var s = await SetUpAsync();
        await SeedConditionsAsync(s);
        var viewer = await UserAsync(s, [.. DataRead, .. CoreRead, CoreModule.Permissions.ExportReports], Scope.All);
        var spec = Titles(AnyOf(Condition("title", "contains", "A"), AllOf(Condition("amount", "greater", "1"))));

        var result = await RunAsync(viewer, spec);
        Assert.Equal("forbidden", result.Status);
        Assert.Empty(result.Rows);

        spec.Groups = [new() { Field = "status" }];
        Assert.Equal("forbidden", (await RunAsync(viewer, spec, new ReportDrillDto(["Open"], null))).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PostAsJsonAsync($"{Reports}/exports", new ExportReportRequest(spec, "Gizli"))).StatusCode);
    }

    [Fact]
    public async Task Condition_groups_never_widen_access_beyond_the_tenant_or_record_scope()
    {
        var s = await SetUpAsync();
        await SeedConditionsAsync(s);
        var spec = Titles(AnyOf(Condition("status", "equals", "Won"), Condition("status", "equals", "Open")));
        var saved = await SaveAsync(s.Admin, "Bizim", spec);

        var other = await SetUpAsync();
        Assert.Empty((await RunAsync(other.Admin, spec)).Rows);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.Admin.PostAsJsonAsync($"{Reports}/{saved.Summary.Id}/run", new RunReportRequest(null, null))).StatusCode);

        var own = await UserAsync(s, [.. DataRead, .. CoreRead], Scope.Own);
        Assert.Empty((await RunAsync(own, spec)).Rows);
    }

    [Fact]
    public async Task The_saved_report_list_can_be_sorted_by_name_and_update_time()
    {
        var s = await SetUpAsync();
        foreach (var name in new[] { "Beta", "Alfa", "Gama" })
        {
            await SaveAsync(s.Admin, name, Titles());
        }

        async Task<string[]> NamesAsync(string query) =>
            [.. (await ReadAsync<ReportPageDto>(await s.Admin.GetAsync($"{Reports}{query}"))).Items.Select(i => i.Name)];

        Assert.Equal(["Alfa", "Beta", "Gama"], await NamesAsync("?sort=name"));
        Assert.Equal(["Gama", "Beta", "Alfa"], await NamesAsync("?sort=name_desc"));
        Assert.Equal(["Beta", "Alfa", "Gama"], await NamesAsync("?sort=updated"));
        Assert.Equal(["Gama", "Alfa", "Beta"], await NamesAsync(""));

        var outsider = await UserAsync(s, DataRead, Scope.All);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{Reports}?sort=name")).StatusCode);
    }
}
