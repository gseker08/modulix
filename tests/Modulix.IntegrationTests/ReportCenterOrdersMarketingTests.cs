using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Marketing;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;
using Orders = Modulix.Modules.Orders.OrdersModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0054 dilim 4b (son dilim): Kampanyalar ve Siparişler veri kümelerinin rapor merkezindeki departman/ana departman/ekip kırılımı.
/// Mutlu yol (kırılım toplamı kayıt sayısına eşit, tutarlar toplanır, hazır raporlar çalışır), doğrulama, tenant izolasyonu ve yetki
/// (izin, kayıt kapsamı, hassas alan). Sipariş senaryoları <see cref="OrderFulfillmentTests"/> kurulumunu paylaşır (ayrı kısmi dosya aşağıdadır).
/// </summary>
public class ReportCenterOrdersMarketingTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Reports = "/api/reports";
    private const string Campaigns = "marketing.campaigns";

    private static readonly string[] CoreRead = [CoreModule.Permissions.ReadReports];

    /// <summary>İki sorumlu: ilki "Satış" departmanında ve "Alfa" ekibinde, ikincisi "Destek" departmanında ve ekipsiz.</summary>
    private sealed record Org(Modulix.Core.Platform.Tenant Tenant, HttpClient Admin, Guid SalesUnit, Guid Team, IReadOnlyList<Guid> Owners);

    private async Task<Org> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "marketing", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var first = await factory.CreateUserAsync(tenant);
        var second = await factory.CreateUserAsync(tenant);
        var (sales, alpha) = await OrgSetup.ApplyAsync(factory, tenant, admin, first, second);
        return new Org(tenant, await LoginAsync(admin), sales, alpha, [first.Id, second.Id]);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user) => await OrgSetup.LoginAsync(factory, user);

    private async Task<HttpClient> UserAsync(Org org, IReadOnlyCollection<string> permissions, Scope scope)
    {
        var user = await factory.CreateUserAsync(org.Tenant);
        await factory.CreateRoleAsync(org.Tenant.Id, permissions, scope, user);
        return await LoginAsync(user);
    }

    /// <summary>Üç kampanya (her biri 1.000 TRY bütçeli): ilk sorumluya iki, ikinci sorumluya bir kampanya.</summary>
    private static async Task SeedCampaignsAsync(Org org)
    {
        foreach (var (owner, code) in new[] { (org.Owners[0], "k1"), (org.Owners[0], "k2"), (org.Owners[1], "k3") })
        {
            var response = await org.Admin.PostAsJsonAsync("/api/marketing/campaigns", new SaveCampaignRequest(
                Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact",
                OwnerId: owner, Budget: 1000m, CostCurrency: "TRY"));
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Campaigns_are_grouped_by_the_owners_unit_and_team_with_budgets_summed_and_ready_reports_run()
    {
        var org = await SetUpAsync();
        await SeedCampaignsAsync(org);

        var byUnit = await OrgSetup.RunAsync(org.Admin, OrgSetup.CountBy(Campaigns, "ownerUnit", org.Owners));
        Assert.Equal("ok", byUnit.Status);
        Assert.Equal(2m, OrgSetup.Cell(byUnit.Rows.Single(r => OrgSetup.Label(r)!.EndsWith("Satış", StringComparison.Ordinal)), 1));
        Assert.Equal(1m, OrgSetup.Cell(byUnit.Rows.Single(r => OrgSetup.Label(r)!.EndsWith("Destek", StringComparison.Ordinal)), 1));
        Assert.Equal(3m, byUnit.Rows.Sum(r => OrgSetup.Cell(r, 1)));

        var byTeam = await OrgSetup.RunAsync(org.Admin, OrgSetup.CountBy(Campaigns, "ownerTeam", org.Owners));
        Assert.Equal(2m, OrgSetup.Cell(byTeam.Rows.Single(r => OrgSetup.Label(r) == "Alfa"), 1));
        Assert.Equal(1m, OrgSetup.Cell(byTeam.Rows.Single(r => OrgSetup.Label(r) is null), 1));      // ekipsiz sorumlu boş kovada
        Assert.Equal(3m, byTeam.Rows.Sum(r => OrgSetup.Cell(r, 1)));

        Assert.Equal(3m, (await OrgSetup.RunAsync(org.Admin, OrgSetup.CountBy(Campaigns, "ownerTopUnit", org.Owners))).Rows.Sum(r => OrgSetup.Cell(r, 1)));

        var budget = await OrgSetup.RunAsync(org.Admin, new ReportSpecDto
        {
            Dataset = Campaigns,
            Filters = [new() { Field = "ownerId", Operator = "in", Values = [.. org.Owners.Select(o => o.ToString())] }],
            Measures = [new() { Field = "budget", Aggregation = "sum" }],
        });
        Assert.Equal(3000m, budget.Rows.Sum(r => OrgSetup.Cell(r, r.Cells.Count - 1)));

        var catalog = await OrgSetup.ReadAsync<ReportCatalogDto>(await org.Admin.GetAsync($"{Reports}/catalog"));
        var dataset = catalog.Datasets.Single(d => d.Key == Campaigns);
        Assert.Contains(dataset.Columns.Single(c => c.Field == "ownerUnit").Options!, o => o.Key == org.SalesUnit.ToString());
        foreach (var key in new[] { "marketing.campaigns.budget-by-unit", "marketing.campaigns.by-team", "marketing.campaigns.by-status" })
        {
            var run = await OrgSetup.RunAsync(org.Admin, dataset.ReadyReports.Single(r => r.Key == key).Spec);
            Assert.Equal("ok", run.Status);
            Assert.True(run.Rows.Count >= 1, key);
        }
    }

    [Fact]
    public async Task Campaign_reports_reject_unknown_columns_non_id_unit_filters_and_money_grouping()
    {
        var org = await SetUpAsync();

        Assert.Equal("invalid", (await OrgSetup.RunAsync(org.Admin, new ReportSpecDto { Dataset = Campaigns, Columns = ["nope"] })).Status);
        Assert.Equal("invalid", (await OrgSetup.RunAsync(org.Admin, new ReportSpecDto
        {
            Dataset = Campaigns, Columns = ["code"], Filters = [new() { Field = "ownerUnit", Operator = "equals", Value = "Satış" }],
        })).Status);
        Assert.Equal("invalid", (await OrgSetup.RunAsync(org.Admin, new ReportSpecDto { Dataset = Campaigns, Groups = [new() { Field = "budget" }] })).Status);
    }

    [Fact]
    public async Task Another_tenants_campaigns_units_and_teams_never_appear_in_the_campaign_breakdown()
    {
        var org = await SetUpAsync();
        await SeedCampaignsAsync(org);
        var other = await SetUpAsync();
        await SeedCampaignsAsync(other);

        Assert.Equal(3m, (await OrgSetup.RunAsync(other.Admin, OrgSetup.CountBy(Campaigns, "ownerUnit", other.Owners.Concat(org.Owners)))).Rows.Sum(r => OrgSetup.Cell(r, 1)));
        Assert.Empty((await OrgSetup.RunAsync(other.Admin, OrgSetup.CountBy(Campaigns, "ownerUnit", org.Owners))).Rows);

        var catalog = await OrgSetup.ReadAsync<ReportCatalogDto>(await other.Admin.GetAsync($"{Reports}/catalog"));
        var options = catalog.Datasets.Single(d => d.Key == Campaigns).Columns.Where(c => c.Field is "ownerUnit" or "ownerTeam").SelectMany(c => c.Options!).Select(o => o.Key).ToList();
        Assert.DoesNotContain(org.SalesUnit.ToString(), options);
        Assert.DoesNotContain(org.Team.ToString(), options);
    }

    [Fact]
    public async Task Campaign_reports_need_the_campaign_read_permission_and_follow_the_viewers_record_scope()
    {
        var org = await SetUpAsync();
        await SeedCampaignsAsync(org);

        var outsider = await UserAsync(org, [.. CoreRead, SegmentsRead], Scope.All);
        Assert.Equal("forbidden", (await OrgSetup.RunAsync(outsider, OrgSetup.CountBy(Campaigns, "ownerUnit", org.Owners))).Status);

        // Yalnız kendi kayıtlarını görebilen kullanıcı başkalarının kampanyalarını kırılımda görmez.
        var own = await UserAsync(org, [.. CoreRead, CampaignsRead], Scope.Own);
        Assert.Empty((await OrgSetup.RunAsync(own, OrgSetup.CountBy(Campaigns, "ownerUnit", org.Owners))).Rows);

        var all = await UserAsync(org, [.. CoreRead, CampaignsRead], Scope.All);
        Assert.Equal(3m, (await OrgSetup.RunAsync(all, OrgSetup.CountBy(Campaigns, "ownerTeam", org.Owners))).Rows.Sum(r => OrgSetup.Cell(r, 1)));
    }
}

/// <summary>İki veri kümesi sınıfının paylaştığı kurulum ve rapor çalıştırma yardımcıları.</summary>
internal static class OrgSetup
{
    private const string Reports = "/api/reports";

    /// <summary>Yöneticiye sistem rolü verir; birinci kullanıcıyı "Satış" departmanına ve "Alfa" ekibine, ikinciyi "Destek" departmanına (ekipsiz) koyar.</summary>
    public static async Task<(Guid SalesUnit, Guid Team)> ApplyAsync(
        ModulixApiFactory factory, Modulix.Core.Platform.Tenant tenant, ModulixUser admin, ModulixUser first, ModulixUser second)
    {
        using var scope = factory.OpenScope(tenant.Id);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
        Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));

        var units = scope.ServiceProvider.GetRequiredService<IBusinessUnitService>();
        var root = (await units.ListAsync(CancellationToken.None)).Single(u => u.ParentId is null);
        var sales = (await units.CreateAsync(root.Id, "Satış", null, BusinessUnitKinds.Other, CancellationToken.None))!.Unit.Id;
        var support = (await units.CreateAsync(root.Id, "Destek", null, BusinessUnitKinds.Other, CancellationToken.None))!.Unit.Id;
        Assert.True(await units.SetMembershipBusinessUnitAsync(await factory.GetMembershipIdAsync(first.Id, tenant.Id), sales, CancellationToken.None));
        Assert.True(await units.SetMembershipBusinessUnitAsync(await factory.GetMembershipIdAsync(second.Id, tenant.Id), support, CancellationToken.None));

        var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
        var alpha = (await teams.CreateAsync("Alfa", null, CancellationToken.None)).Id;
        Assert.NotNull(await teams.SetMembersAsync(alpha, [await factory.GetMembershipIdAsync(first.Id, tenant.Id)], CancellationToken.None));
        return (sales, alpha);
    }

    public static async Task<HttpClient> LoginAsync(ModulixApiFactory factory, ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    public static ReportSpecDto CountBy(string dataset, string group, IEnumerable<Guid> owners) => new()
    {
        Dataset = dataset,
        Filters = [new() { Field = "ownerId", Operator = "in", Values = [.. owners.Select(o => o.ToString())] }],
        Groups = [new() { Field = group }],
        Measures = [new() { Aggregation = "count" }],
    };

    public static async Task<ReportResultDto> RunAsync(HttpClient client, ReportSpecDto spec) =>
        await ReadAsync<ReportResultDto>(await client.PostAsJsonAsync($"{Reports}/run", new RunReportRequest(spec, null, 1, 50)));

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    public static string? Label(ReportResultRowDto row) => row.Cells[0].ValueKind == JsonValueKind.Null ? null : row.Cells[0].GetString();

    public static decimal Cell(ReportResultRowDto row, int index) => row.Cells[index].GetDecimal();
}

/// <summary>Siparişler veri kümesi: sipariş kurulumu (teklif → sipariş) <see cref="OrderFulfillmentTests"/> ile paylaşılır.</summary>
public partial class OrderFulfillmentTests
{
    private const string OrdersDataset = "orders.orders";

    /// <summary>Üç onaylı sipariş: ilk ikisi satış kullanıcısının (Satış departmanı, Alfa ekibi), üçüncüsü operasyon kullanıcısının (Destek departmanı, ekipsiz) sorumluluğundadır.</summary>
    private async Task<(Setup S, Guid SalesUnit, Guid Team, Guid[] Owners, decimal NetSum)> SeedReportOrdersAsync()
    {
        var s = await SetUpAsync();
        var (salesUnit, team) = await OrgSetup.ApplyAsync(factory, s.Tenant, s.Admin, s.Sales, s.Ops);
        using var sales = await LoginAsync(s.Sales);
        Guid[] owners = [s.Sales.Id, s.Sales.Id, s.Ops.Id];
        decimal netSum = 0m;
        foreach (var owner in owners)
        {
            var order = await ApprovedOrderAsync(s, sales);
            await SqlAsync(s.Tenant.Id, "UPDATE orders.Orders SET OwnerId = {0} WHERE Id = {1} AND TenantId = {2}", owner, order.Id, s.Tenant.Id);
            netSum += order.NetTotal!.Value;
        }

        Assert.True(netSum > 0m);
        return (s, salesUnit, team, [s.Sales.Id, s.Ops.Id], netSum);
    }

    [Fact]
    public async Task Order_report_groups_by_the_owners_unit_and_team_sums_gross_totals_and_ready_reports_run()
    {
        var (s, salesUnit, _, owners, netSum) = await SeedReportOrdersAsync();
        using var admin = await LoginAsync(s.Admin);

        var byUnit = await OrgSetup.RunAsync(admin, OrgSetup.CountBy(OrdersDataset, "ownerUnit", owners));
        Assert.Equal("ok", byUnit.Status);
        Assert.Equal(2m, OrgSetup.Cell(byUnit.Rows.Single(r => OrgSetup.Label(r)!.EndsWith("Satış", StringComparison.Ordinal)), 1));
        Assert.Equal(1m, OrgSetup.Cell(byUnit.Rows.Single(r => OrgSetup.Label(r)!.EndsWith("Destek", StringComparison.Ordinal)), 1));
        Assert.Equal(3m, byUnit.Rows.Sum(r => OrgSetup.Cell(r, 1)));

        var byTeam = await OrgSetup.RunAsync(admin, OrgSetup.CountBy(OrdersDataset, "ownerTeam", owners));
        Assert.Equal(2m, OrgSetup.Cell(byTeam.Rows.Single(r => OrgSetup.Label(r) == "Alfa"), 1));
        Assert.Equal(1m, OrgSetup.Cell(byTeam.Rows.Single(r => OrgSetup.Label(r) is null), 1));
        Assert.Equal(3m, byTeam.Rows.Sum(r => OrgSetup.Cell(r, 1)));

        Assert.Equal(3m, (await OrgSetup.RunAsync(admin, OrgSetup.CountBy(OrdersDataset, "ownerTopUnit", owners))).Rows.Sum(r => OrgSetup.Cell(r, 1)));

        // Net toplamlar siparişlerin kendi net toplamlarının toplamıdır.
        var total = await OrgSetup.RunAsync(admin, new ReportSpecDto
        {
            Dataset = OrdersDataset,
            Filters = [new() { Field = "ownerId", Operator = "in", Values = [.. owners.Select(o => o.ToString())] }],
            Measures = [new() { Field = "netTotal", Aggregation = "sum" }],
        });
        Assert.Equal(netSum, total.Rows.Sum(r => OrgSetup.Cell(r, r.Cells.Count - 1)));

        var catalog = await OrgSetup.ReadAsync<ReportCatalogDto>(await admin.GetAsync("/api/reports/catalog"));
        var dataset = catalog.Datasets.Single(d => d.Key == OrdersDataset);
        Assert.Contains(dataset.Columns.Single(c => c.Field == "ownerUnit").Options!, o => o.Key == salesUnit.ToString());
        foreach (var key in new[] { "orders.orders.by-unit", "orders.orders.by-team", "orders.orders.accepted-monthly" })
        {
            var run = await OrgSetup.RunAsync(admin, dataset.ReadyReports.Single(r => r.Key == key).Spec);
            Assert.Equal("ok", run.Status);
            Assert.True(run.Rows.Count >= 1, key);
        }

        // Aylık rapor tüm siparişleri sayar.
        var monthly = await OrgSetup.RunAsync(admin, dataset.ReadyReports.Single(r => r.Key == "orders.orders.accepted-monthly").Spec);
        Assert.Equal(3m, monthly.Rows.Sum(r => OrgSetup.Cell(r, 1)));
    }

    [Fact]
    public async Task Order_report_rejects_unknown_columns_non_id_unit_filters_and_money_grouping()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        Assert.Equal("invalid", (await OrgSetup.RunAsync(admin, new ReportSpecDto { Dataset = OrdersDataset, Columns = ["nope"] })).Status);
        Assert.Equal("invalid", (await OrgSetup.RunAsync(admin, new ReportSpecDto
        {
            Dataset = OrdersDataset, Columns = ["number"], Filters = [new() { Field = "ownerTeam", Operator = "equals", Value = "Alfa" }],
        })).Status);
        Assert.Equal("invalid", (await OrgSetup.RunAsync(admin, new ReportSpecDto { Dataset = OrdersDataset, Groups = [new() { Field = "grossTotal" }] })).Status);
    }

    [Fact]
    public async Task Order_report_never_shows_another_tenants_orders_units_or_teams()
    {
        var (s, salesUnit, team, owners, _) = await SeedReportOrdersAsync();
        var (other, _, _, otherOwners, _) = await SeedReportOrdersAsync();
        using var theirs = await LoginAsync(other.Admin);

        Assert.Equal(3m, (await OrgSetup.RunAsync(theirs, OrgSetup.CountBy(OrdersDataset, "ownerUnit", otherOwners.Concat(owners)))).Rows.Sum(r => OrgSetup.Cell(r, 1)));
        Assert.Empty((await OrgSetup.RunAsync(theirs, OrgSetup.CountBy(OrdersDataset, "ownerUnit", owners))).Rows);

        var catalog = await OrgSetup.ReadAsync<ReportCatalogDto>(await theirs.GetAsync("/api/reports/catalog"));
        var options = catalog.Datasets.Single(d => d.Key == OrdersDataset).Columns.Where(c => c.Field is "ownerUnit" or "ownerTeam").SelectMany(c => c.Options!).Select(o => o.Key).ToList();
        Assert.DoesNotContain(salesUnit.ToString(), options);
        Assert.DoesNotContain(team.ToString(), options);
        Assert.NotNull(s);
    }

    [Fact]
    public async Task Order_report_needs_the_order_read_permission_hides_totals_without_financial_permission_and_follows_the_record_scope()
    {
        var (s, _, _, owners, _) = await SeedReportOrdersAsync();
        string[] coreRead = [CoreModule.Permissions.ReadReports];

        // Sipariş okuma izni olmayan kullanıcı için veri kümesi kapalıdır.
        await factory.CreateRoleAsync(s.Tenant.Id, coreRead, Scope.All, s.NoAccess);
        using var noAccess = await LoginAsync(s.NoAccess);
        Assert.Equal("forbidden", (await OrgSetup.RunAsync(noAccess, OrgSetup.CountBy(OrdersDataset, "ownerUnit", owners))).Status);

        // Sipariş tutarları iznine sahip olmayan okuyucu tutar sütunlarını göremez ve toplayamaz; sayım çalışır.
        await factory.CreateRoleAsync(s.Tenant.Id, [.. coreRead, Orders.OrdersRead], Scope.All, s.Reader);
        using var reader = await LoginAsync(s.Reader);
        var catalog = await OrgSetup.ReadAsync<ReportCatalogDto>(await reader.GetAsync("/api/reports/catalog"));
        Assert.DoesNotContain(catalog.Datasets.Single(d => d.Key == OrdersDataset).Columns, c => c.Field is "netTotal" or "grossTotal");
        Assert.Equal("forbidden", (await OrgSetup.RunAsync(reader, new ReportSpecDto { Dataset = OrdersDataset, Measures = [new() { Field = "grossTotal", Aggregation = "sum" }] })).Status);
        Assert.Equal(3m, (await OrgSetup.RunAsync(reader, OrgSetup.CountBy(OrdersDataset, "ownerTeam", owners))).Rows.Sum(r => OrgSetup.Cell(r, 1)));

        // Yalnız kendi siparişlerini görebilen kullanıcı başkalarının siparişlerini kırılımda görmez.
        await factory.CreateRoleAsync(s.Tenant.Id, [.. coreRead, Orders.OrdersRead], Scope.Own, s.Own);
        using var own = await LoginAsync(s.Own);
        Assert.Empty((await OrgSetup.RunAsync(own, OrgSetup.CountBy(OrdersDataset, "ownerUnit", owners))).Rows);
    }
}
