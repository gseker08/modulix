using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0054 dilim 4b: İzin talepleri ve Masraf beyanları veri kümelerinin rapor merkezindeki departman/ana departman/ekip kırılımı. Departman
/// çalışan kartındandır: hesabı OLMAYAN çalışanın izni kart departmanında sayılır (asıl ölçüt). Mutlu yol, doğrulama, tenant izolasyonu ve yetki.
/// </summary>
public class ReportCenterHrTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Reports = "/api/reports";
    private const string Leaves = "hr.leave-requests";
    private const string Expenses = "hr.expense-claims";

    private static readonly string[] CoreRead = [Modulix.Core.Modules.CoreModule.Permissions.ReadReports];

    /// <summary>A çalışanı hesapsız ve kartı "Satış" departmanında; B çalışanı hesaplı, hesabı "Destek" departmanında ve "Alfa" ekibinde.</summary>
    private sealed record Org(Tenant Tenant, HttpClient Admin, ModulixUser StaffUser, Guid SalesUnit, Guid SupportUnit, Guid Team, Guid EmployeeA, Guid EmployeeB);

    private async Task<Org> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        var adminUser = await factory.CreateUserAsync(tenant);
        var staffUser = await factory.CreateUserAsync(tenant);
        Guid sales;
        Guid support;
        Guid alpha;
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(adminUser.Id, tenant.Id), [system.Id], CancellationToken.None));

            var units = scope.ServiceProvider.GetRequiredService<IBusinessUnitService>();
            var root = (await units.ListAsync(CancellationToken.None)).Single(u => u.ParentId is null);
            sales = (await units.CreateAsync(root.Id, "Satış", null, BusinessUnitKinds.Other, CancellationToken.None))!.Unit.Id;
            support = (await units.CreateAsync(root.Id, "Destek", null, BusinessUnitKinds.Other, CancellationToken.None))!.Unit.Id;
            Assert.True(await units.SetMembershipBusinessUnitAsync(await factory.GetMembershipIdAsync(staffUser.Id, tenant.Id), support, CancellationToken.None));

            var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
            alpha = (await teams.CreateAsync("Alfa", null, CancellationToken.None)).Id;
            Assert.NotNull(await teams.SetMembersAsync(alpha, [await factory.GetMembershipIdAsync(staffUser.Id, tenant.Id)], CancellationToken.None));
        }

        var admin = await LoginAsync(adminUser);
        var a = await EmployeeAsync(admin, "Hesapsız", "Çalışan", userId: null, unitId: sales);
        var b = await EmployeeAsync(admin, "Hesaplı", "Çalışan", userId: staffUser.Id, unitId: null);
        return new Org(tenant, admin, staffUser, sales, support, alpha, a, b);
    }

    private static async Task<Guid> EmployeeAsync(HttpClient client, string first, string last, Guid? userId, Guid? unitId)
    {
        var person = await PostAsync(client, "/api/records/core.person", new JsonObject { ["firstName"] = first, ["lastName"] = last });
        return (await PostAsync(client, "/api/records/hr.employee", new JsonObject
        {
            ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01", ["userId"] = userId?.ToString(), ["businessUnitId"] = unitId?.ToString(),
        })).Id;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private async Task<HttpClient> UserAsync(Org org, IReadOnlyCollection<string> permissions, Scope scope, ModulixUser? existing = null)
    {
        var user = existing ?? await factory.CreateUserAsync(org.Tenant);
        await factory.CreateRoleAsync(org.Tenant.Id, permissions, scope, user);
        return await LoginAsync(user);
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    /// <summary>Üç izin: A çalışanına iki (1 ve 2 Mart 2027), B çalışanına bir (3 Mart; yıllık olmayan tür, bakiye gerekmez).</summary>
    private static async Task SeedLeavesAsync(Org org)
    {
        foreach (var (employee, day) in new[] { (org.EmployeeA, "2027-03-01"), (org.EmployeeA, "2027-03-02"), (org.EmployeeB, "2027-03-03") })
        {
            await PostAsync(org.Admin, "/api/records/hr.leave-request", new JsonObject
            {
                ["employeeId"] = employee.ToString(), ["leaveTypeKey"] = "Excuse", ["startDate"] = day, ["endDate"] = day,
            });
        }
    }

    private static async Task SeedExpensesAsync(Org org)
    {
        foreach (var (employee, title) in new[] { (org.EmployeeA, "M1"), (org.EmployeeA, "M2"), (org.EmployeeB, "M3") })
        {
            await PostAsync(org.Admin, "/api/records/hr.expense-claim", new JsonObject { ["employeeId"] = employee.ToString(), ["title"] = title });
        }
    }

    private static ReportSpecDto CountBy(string dataset, string group, Org org) => new()
    {
        Dataset = dataset,
        Filters = [new() { Field = "employeeId", Operator = "in", Values = [org.EmployeeA.ToString(), org.EmployeeB.ToString()] }],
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

    [Fact]
    public async Task Leaves_of_an_employee_without_an_account_count_in_the_card_unit_and_the_buckets_sum_to_the_request_count()
    {
        var org = await SetUpAsync();
        await SeedLeavesAsync(org);

        var byUnit = await RunAsync(org.Admin, CountBy(Leaves, "employeeUnitId", org));
        Assert.Equal("ok", byUnit.Status);
        Assert.Equal(2m, Cell(byUnit.Rows.Single(r => Label(r)!.EndsWith("Satış", StringComparison.Ordinal)), 1));    // hesapsız çalışan
        Assert.Equal(1m, Cell(byUnit.Rows.Single(r => Label(r)!.EndsWith("Destek", StringComparison.Ordinal)), 1));   // hesaplı çalışan: hesabın departmanı
        Assert.Equal(3m, byUnit.Rows.Sum(r => Cell(r, 1)));

        // Ekip kullanıcıdan türer: hesapsız çalışanın izinleri boş kovadadır.
        var byTeam = await RunAsync(org.Admin, CountBy(Leaves, "employeeTeam", org));
        Assert.Equal(1m, Cell(byTeam.Rows.Single(r => Label(r) == "Alfa"), 1));
        Assert.Equal(2m, Cell(byTeam.Rows.Single(r => Label(r) is null), 1));
        Assert.Equal(3m, byTeam.Rows.Sum(r => Cell(r, 1)));

        // Alt birim toplamı: ana departman kovaları da toplamı korur (her talep tek kovada).
        Assert.Equal(3m, (await RunAsync(org.Admin, CountBy(Leaves, "employeeTopUnit", org))).Rows.Sum(r => Cell(r, 1)));

        var catalog = await ReadAsync<ReportCatalogDto>(await org.Admin.GetAsync($"{Reports}/catalog"));
        var dataset = catalog.Datasets.Single(d => d.Key == Leaves);
        Assert.Contains(dataset.Columns.Single(c => c.Field == "employeeUnitId").Options!, o => o.Key == org.SalesUnit.ToString());
        foreach (var ready in dataset.ReadyReports)
        {
            Assert.Equal("ok", (await RunAsync(org.Admin, ready.Spec)).Status);
        }
    }

    [Fact]
    public async Task Expense_claims_are_grouped_by_the_card_unit_and_ready_report_runs()
    {
        var org = await SetUpAsync();
        await SeedExpensesAsync(org);

        var byUnit = await RunAsync(org.Admin, CountBy(Expenses, "employeeUnitId", org));
        Assert.Equal(2m, Cell(byUnit.Rows.Single(r => Label(r)!.EndsWith("Satış", StringComparison.Ordinal)), 1));
        Assert.Equal(3m, byUnit.Rows.Sum(r => Cell(r, 1)));

        var catalog = await ReadAsync<ReportCatalogDto>(await org.Admin.GetAsync($"{Reports}/catalog"));
        var ready = catalog.Datasets.Single(d => d.Key == Expenses).ReadyReports.Single(r => r.Key == "hr.expense-claims.amount-by-unit");
        Assert.Equal("ok", (await RunAsync(org.Admin, ready.Spec)).Status);
    }

    [Fact]
    public async Task Hr_reports_reject_unknown_columns_and_non_id_unit_filters()
    {
        var org = await SetUpAsync();

        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Leaves, Columns = ["nope"] })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto
        {
            Dataset = Leaves, Columns = ["startDate"], Filters = [new() { Field = "employeeUnitId", Operator = "equals", Value = "Satış" }],
        })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Leaves, Measures = [new() { Field = "employeeUnitId", Aggregation = "sum" }] })).Status);
        Assert.Equal("invalid", (await RunAsync(org.Admin, new ReportSpecDto { Dataset = Expenses, Groups = [new() { Field = "totalAmount" }] })).Status);
    }

    [Fact]
    public async Task Another_tenants_leaves_units_and_teams_never_appear_in_the_hr_breakdown()
    {
        var org = await SetUpAsync();
        await SeedLeavesAsync(org);
        var other = await SetUpAsync();
        await SeedLeavesAsync(other);

        var spec = CountBy(Leaves, "employeeUnitId", other);
        spec.Filters = [new() { Field = "employeeId", Operator = "in", Values = [other.EmployeeA.ToString(), other.EmployeeB.ToString(), org.EmployeeA.ToString(), org.EmployeeB.ToString()] }];
        Assert.Equal(3m, (await RunAsync(other.Admin, spec)).Rows.Sum(r => Cell(r, 1)));                              // yalnız kendi üç izni

        var foreign = await RunAsync(other.Admin, new ReportSpecDto
        {
            Dataset = Leaves, Columns = ["startDate"], Filters = [new() { Field = "employeeUnitId", Operator = "equals", Value = org.SalesUnit.ToString() }],
        });
        Assert.Empty(foreign.Rows);

        var catalog = await ReadAsync<ReportCatalogDto>(await other.Admin.GetAsync($"{Reports}/catalog"));
        var options = catalog.Datasets.Single(d => d.Key == Leaves).Columns.Where(c => c.Field is "employeeUnitId" or "employeeTeam").SelectMany(c => c.Options!).Select(o => o.Key).ToList();
        Assert.DoesNotContain(org.SalesUnit.ToString(), options);
        Assert.DoesNotContain(org.Team.ToString(), options);
    }

    [Fact]
    public async Task Hr_reports_need_the_leave_read_permission_and_own_scope_counts_only_the_employees_own_leaves()
    {
        var org = await SetUpAsync();
        await SeedLeavesAsync(org);

        var noLeaves = await UserAsync(org, [.. CoreRead], Scope.All);
        Assert.Equal("forbidden", (await RunAsync(noLeaves, CountBy(Leaves, "employeeUnitId", org))).Status);

        // "Kendi" kapsamındaki çalışan (B) yalnız kendi izinini sayar; hesapsız A çalışanının izinleri görünmez.
        var own = await UserAsync(org, [.. CoreRead, LeavesRead], Scope.Own, org.StaffUser);
        var result = await RunAsync(own, CountBy(Leaves, "employeeUnitId", org));
        Assert.Equal(1m, result.Rows.Sum(r => Cell(r, 1)));

        var all = await UserAsync(org, [.. CoreRead, LeavesRead], Scope.All);
        Assert.Equal(3m, (await RunAsync(all, CountBy(Leaves, "employeeUnitId", org))).Rows.Sum(r => Cell(r, 1)));
    }
}
