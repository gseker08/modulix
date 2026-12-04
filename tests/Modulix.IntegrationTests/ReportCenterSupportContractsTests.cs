using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Reporting;
using Modulix.Shared.Support;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0054 dilim 4b: Destek talepleri ve Sözleşmeler veri kümelerinin rapor merkezindeki departman/ana departman/ekip kırılımı. Mutlu yol (kırılım
/// toplamı kayıt sayısına eşit, hazır raporlar çalışır), doğrulama, tenant izolasyonu ve yetki (izin, kayıt kapsamı, hassas alan).
/// </summary>
public class ReportCenterSupportContractsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Reports = "/api/reports";
    private const string Tickets = "support.tickets";
    private const string Contracts = "contracts.contracts";

    private static readonly string[] CoreRead = [CoreModule.Permissions.ReadReports];

    /// <summary>İki sorumlu: ilki "Satış" departmanında ve "Alfa" ekibinde, ikincisi "Destek" departmanında ve ekipsiz.</summary>
    private sealed record Org(Tenant Tenant, HttpClient Admin, Guid SalesUnit, Guid SupportUnit, Guid Team, Guid PartyId, IReadOnlyList<Guid> Owners);

    private async Task<Org> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "contracts", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var first = await factory.CreateUserAsync(tenant);
        var second = await factory.CreateUserAsync(tenant);
        Guid sales;
        Guid support;
        Guid alpha;
        Guid partyId;
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));

            var units = scope.ServiceProvider.GetRequiredService<IBusinessUnitService>();
            var root = (await units.ListAsync(CancellationToken.None)).Single(u => u.ParentId is null);
            sales = (await units.CreateAsync(root.Id, "Satış", null, BusinessUnitKinds.Other, CancellationToken.None))!.Unit.Id;
            support = (await units.CreateAsync(root.Id, "Destek", null, BusinessUnitKinds.Other, CancellationToken.None))!.Unit.Id;
            Assert.True(await units.SetMembershipBusinessUnitAsync(await factory.GetMembershipIdAsync(first.Id, tenant.Id), sales, CancellationToken.None));
            Assert.True(await units.SetMembershipBusinessUnitAsync(await factory.GetMembershipIdAsync(second.Id, tenant.Id), support, CancellationToken.None));

            var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
            alpha = (await teams.CreateAsync("Alfa", null, CancellationToken.None)).Id;
            Assert.NotNull(await teams.SetMembersAsync(alpha, [await factory.GetMembershipIdAsync(first.Id, tenant.Id)], CancellationToken.None));

            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var party = new Party { Name = "Acme Lojistik A.Ş.", Email = "musteri@acme.example.test" };
            db.Set<Party>().Add(party);
            await db.SaveChangesAsync();
            partyId = party.Id;
        }

        var client = await LoginAsync(admin);
        return new Org(tenant, client, sales, support, alpha, partyId, [first.Id, second.Id]);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private async Task<HttpClient> UserAsync(Org org, IReadOnlyCollection<string> permissions, Scope scope)
    {
        var user = await factory.CreateUserAsync(org.Tenant);
        await factory.CreateRoleAsync(org.Tenant.Id, permissions, scope, user);
        return await LoginAsync(user);
    }

    /// <summary>Üç talep: ilk sorumluya iki, ikinci sorumluya bir talep atanır.</summary>
    private static async Task SeedTicketsAsync(Org org)
    {
        foreach (var (owner, subject) in new[] { (org.Owners[0], "T1"), (org.Owners[0], "T2"), (org.Owners[1], "T3") })
        {
            var created = await org.Admin.PostAsJsonAsync("/api/support/tickets", new SaveTicketRequest(Subject: subject, PartyId: org.PartyId));
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var ticket = (await created.Content.ReadFromJsonAsync<TicketDto>())!;
            var assigned = await org.Admin.PostAsJsonAsync($"/api/support/tickets/{ticket.Id}/assign", new TicketActionRequest(ticket.Version, OwnerId: owner));
            Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        }
    }

    /// <summary>Üç sözleşme: ilk sorumluya iki, ikinci sorumluya bir sözleşme (hepsi 1.000 TRY).</summary>
    private static async Task SeedContractsAsync(Org org)
    {
        foreach (var (owner, title) in new[] { (org.Owners[0], "S1"), (org.Owners[0], "S2"), (org.Owners[1], "S3") })
        {
            var response = await org.Admin.PostAsJsonAsync("/api/contracts/contracts", new SaveContractRequest(
                title, org.PartyId, OwnerId: owner, StartDate: new DateOnly(2026, 1, 1), EndDate: new DateOnly(2026, 12, 31), ContractValue: 1000m));
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        }
    }

    private static ReportSpecDto CountBy(string dataset, string group, IEnumerable<Guid> owners) => new()
    {
        Dataset = dataset,
        Filters = [new() { Field = "ownerId", Operator = "in", Values = [.. owners.Select(o => o.ToString())] }],
        Groups = [new() { Field = group }],
        Measures = [new() { Aggregation = "count" }],
    };

    private static async Task<ReportResultDto> RunAsync(HttpClient client, ReportSpecDto spec) =>
        await ReadAsync<ReportResultDto>(await client.PostAsJsonAsync($"{Reports}/run", new RunReportRequest(spec, null, 1, 50)));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static string? Label(ReportResultRowDto row) => row.Cells[0].ValueKind == JsonValueKind.Null ? null : row.Cells[0].GetString();

    private static decimal Cell(ReportResultRowDto row, int index) => row.Cells[index].GetDecimal();

    // ---- Destek talepleri

    [Fact]
    public async Task Tickets_are_grouped_by_the_owners_unit_and_team_and_the_totals_equal_the_ticket_count_and_ready_reports_run()
    {
        var org = await SetUpAsync();
        await SeedTicketsAsync(org);

        var byUnit = await RunAsync(org.Admin, CountBy(Tickets, "ownerUnit", org.Owners));
        Assert.Equal("ok", byUnit.Status);
        Assert.Equal(2m, Cell(byUnit.Rows.Single(r => Label(r)!.EndsWith("Satış", StringComparison.Ordinal)), 1));
        Assert.Equal(1m, Cell(byUnit.Rows.Single(r => Label(r)!.EndsWith("Destek", StringComparison.Ordinal)), 1));
        Assert.Equal(3m, byUnit.Rows.Sum(r => Cell(r, 1)));

        var byTeam = await RunAsync(org.Admin, CountBy(Tickets, "ownerTeam", org.Owners));
        Assert.Equal(2m, Cell(byTeam.Rows.Single(r => Label(r) == "Alfa"), 1));
        Assert.Equal(1m, Cell(byTeam.Rows.Single(r => Label(r) is null), 1));      // ekipsiz sorumlu boş kovada
        Assert.Equal(3m, byTeam.Rows.Sum(r => Cell(r, 1)));

        var byTopUnit = await RunAsync(org.Admin, CountBy(Tickets, "ownerTopUnit", org.Owners));
        Assert.Equal(3m, byTopUnit.Rows.Sum(r => Cell(r, 1)));

        var catalog = await ReadAsync<ReportCatalogDto>(await org.Admin.GetAsync($"{Reports}/catalog"));
        var dataset = catalog.Datasets.Single(d => d.Key == Tickets);
        Assert.Contains(dataset.Columns.Single(c => c.Field == "ownerUnit").Options!, o => o.Key == org.SalesUnit.ToString());
        foreach (var key in new[] { "support.tickets.open-by-unit", "support.tickets.resolved-by-team", "support.tickets.open-by-priority" })
        {
            var ready = dataset.ReadyReports.Single(r => r.Key == key);
            Assert.Equal("ok", (await RunAsync(org.Admin, ready.Spec)).Status);
        }

        // Açık talepler raporu atanmış (açık) talepleri sayar.
        var open = await RunAsync(org.Admin, dataset.ReadyReports.Single(r => r.Key == "support.tickets.open-by-unit").Spec);
        Assert.Equal(3m, open.Rows.Sum(r => Cell(r, 1)));
    }

    [Fact]
    public async Task Ticket_reports_reject_unknown_columns_and_non_id_unit_filters()
    {
        var org = await SetUpAsync();

        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Tickets, Columns = ["nope"] })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto
        {
            Dataset = Tickets, Columns = ["number"], Filters = [new() { Field = "ownerUnit", Operator = "equals", Value = "Satış" }],
        })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Tickets, Measures = [new() { Field = "ownerTeam", Aggregation = "sum" }] })).Status);
    }

    [Fact]
    public async Task Another_tenants_tickets_units_and_teams_never_appear_in_the_ticket_breakdown()
    {
        var org = await SetUpAsync();
        await SeedTicketsAsync(org);
        var other = await SetUpAsync();
        await SeedTicketsAsync(other);

        var theirs = await RunAsync(other.Admin, CountBy(Tickets, "ownerUnit", other.Owners.Concat(org.Owners)));
        Assert.Equal(3m, theirs.Rows.Sum(r => Cell(r, 1)));                  // yalnız kendi üç talepleri
        Assert.Empty((await RunAsync(other.Admin, CountBy(Tickets, "ownerUnit", org.Owners))).Rows);

        var foreign = await RunAsync(other.Admin, new ReportSpecDto
        {
            Dataset = Tickets, Columns = ["number"], Filters = [new() { Field = "ownerUnit", Operator = "equals", Value = org.SalesUnit.ToString() }],
        });
        Assert.Empty(foreign.Rows);

        var catalog = await ReadAsync<ReportCatalogDto>(await other.Admin.GetAsync($"{Reports}/catalog"));
        var options = catalog.Datasets.Single(d => d.Key == Tickets).Columns.Where(c => c.Field is "ownerUnit" or "ownerTeam").SelectMany(c => c.Options!).Select(o => o.Key).ToList();
        Assert.DoesNotContain(org.SalesUnit.ToString(), options);
        Assert.DoesNotContain(org.Team.ToString(), options);
    }

    [Fact]
    public async Task Ticket_reports_need_the_ticket_read_permission_and_follow_the_viewers_record_scope()
    {
        var org = await SetUpAsync();
        await SeedTicketsAsync(org);

        // Talep okuma izni olmayan kullanıcı için veri kümesi kapalıdır.
        var noTickets = await UserAsync(org, [.. CoreRead, Modulix.Modules.Support.SupportModule.Permissions.ReportsRead], Scope.All);
        Assert.Equal("forbidden", (await RunAsync(noTickets, CountBy(Tickets, "ownerUnit", org.Owners))).Status);

        // Yalnız kendi kayıtlarını görebilen kullanıcı başkalarının taleplerini kırılımda görmez.
        var own = await UserAsync(org, [.. CoreRead, Modulix.Modules.Support.SupportModule.Permissions.TicketsRead], Scope.Own);
        Assert.Empty((await RunAsync(own, CountBy(Tickets, "ownerUnit", org.Owners))).Rows);

        var all = await UserAsync(org, [.. CoreRead, Modulix.Modules.Support.SupportModule.Permissions.TicketsRead], Scope.All);
        Assert.Equal(3m, (await RunAsync(all, CountBy(Tickets, "ownerTeam", org.Owners))).Rows.Sum(r => Cell(r, 1)));
    }

    // ---- Sözleşmeler

    [Fact]
    public async Task Contracts_are_grouped_by_the_owners_unit_and_team_with_values_summed_and_ready_reports_run()
    {
        var org = await SetUpAsync();
        await SeedContractsAsync(org);

        var byUnit = await RunAsync(org.Admin, CountBy(Contracts, "ownerUnit", org.Owners));
        Assert.Equal("ok", byUnit.Status);
        Assert.Equal(2m, Cell(byUnit.Rows.Single(r => Label(r)!.EndsWith("Satış", StringComparison.Ordinal)), 1));
        Assert.Equal(3m, byUnit.Rows.Sum(r => Cell(r, 1)));

        var byTeam = await RunAsync(org.Admin, CountBy(Contracts, "ownerTeam", org.Owners));
        Assert.Equal(2m, Cell(byTeam.Rows.Single(r => Label(r) == "Alfa"), 1));
        Assert.Equal(3m, byTeam.Rows.Sum(r => Cell(r, 1)));

        var value = await RunAsync(org.Admin, new ReportSpecDto
        {
            Dataset = Contracts,
            Filters = [new() { Field = "ownerId", Operator = "in", Values = [.. org.Owners.Select(o => o.ToString())] }],
            Measures = [new() { Field = "contractValue", Aggregation = "sum" }],
        });
        Assert.Equal(3000m, value.Rows.Sum(r => Cell(r, r.Cells.Count - 1)));

        var catalog = await ReadAsync<ReportCatalogDto>(await org.Admin.GetAsync($"{Reports}/catalog"));
        var dataset = catalog.Datasets.Single(d => d.Key == Contracts);
        foreach (var key in new[] { "contracts.contracts.active-by-unit", "contracts.contracts.active-by-team", "contracts.contracts.ending-by-month" })
        {
            Assert.Equal("ok", (await RunAsync(org.Admin, dataset.ReadyReports.Single(r => r.Key == key).Spec)).Status);
        }
    }

    [Fact]
    public async Task Contract_reports_reject_unknown_columns_and_money_grouping()
    {
        var org = await SetUpAsync();

        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Contracts, Columns = ["nope"] })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto
        {
            Dataset = Contracts, Columns = ["number"], Filters = [new() { Field = "ownerTeam", Operator = "equals", Value = "Alfa" }],
        })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Contracts, Groups = [new() { Field = "contractValue" }] })).Status);
    }

    [Fact]
    public async Task Another_tenants_contracts_units_and_teams_never_appear_in_the_contract_breakdown()
    {
        var org = await SetUpAsync();
        await SeedContractsAsync(org);
        var other = await SetUpAsync();
        await SeedContractsAsync(other);

        Assert.Equal(3m, (await RunAsync(other.Admin, CountBy(Contracts, "ownerTeam", other.Owners.Concat(org.Owners)))).Rows.Sum(r => Cell(r, 1)));
        Assert.Empty((await RunAsync(other.Admin, CountBy(Contracts, "ownerTeam", org.Owners))).Rows);

        var catalog = await ReadAsync<ReportCatalogDto>(await other.Admin.GetAsync($"{Reports}/catalog"));
        var options = catalog.Datasets.Single(d => d.Key == Contracts).Columns.Where(c => c.Field is "ownerUnit" or "ownerTeam").SelectMany(c => c.Options!).Select(o => o.Key).ToList();
        Assert.DoesNotContain(org.SalesUnit.ToString(), options);
        Assert.DoesNotContain(org.Team.ToString(), options);
    }

    [Fact]
    public async Task Contract_reports_need_the_contract_read_permission_hide_values_without_financial_permission_and_follow_the_record_scope()
    {
        var org = await SetUpAsync();
        await SeedContractsAsync(org);
        var permissions = Modulix.Modules.Contracts.ContractsModule.Permissions.ContractsRead;

        var outsider = await UserAsync(org, [.. CoreRead], Scope.All);
        Assert.Equal("forbidden", (await RunAsync(outsider, CountBy(Contracts, "ownerUnit", org.Owners))).Status);

        // Bedel ve toplam sütunları finansal izni olmayan için görünmez ve toplanamaz.
        var reader = await UserAsync(org, [.. CoreRead, permissions], Scope.All);
        var catalog = await ReadAsync<ReportCatalogDto>(await reader.GetAsync($"{Reports}/catalog"));
        Assert.DoesNotContain(catalog.Datasets.Single(d => d.Key == Contracts).Columns, c => c.Field is "contractValue" or "grossTotal");
        Assert.Equal("forbidden", (await RunAsync(reader, new ReportSpecDto { Dataset = Contracts, Measures = [new() { Field = "contractValue", Aggregation = "sum" }] })).Status);
        Assert.Equal(3m, (await RunAsync(reader, CountBy(Contracts, "ownerTeam", org.Owners))).Rows.Sum(r => Cell(r, 1)));

        var own = await UserAsync(org, [.. CoreRead, permissions], Scope.Own);
        Assert.Empty((await RunAsync(own, CountBy(Contracts, "ownerUnit", org.Owners))).Rows);
    }
}
