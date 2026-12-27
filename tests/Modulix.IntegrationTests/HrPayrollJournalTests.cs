using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0063 dilim 3: bordro kilidinde muhasebe tahakkuk fişi. Mutlu yol (fiş 770/335/360/361, iptalde ters kayıt), atlama (otomatik fiş kapalı, muhasebe kapalı),
/// hata (eşlenen hesap yok: kilit 409 ve geri alınır), tenant izolasyonu ve yetki (bordro yönetimi izni olmayan kilitleyemez).
/// </summary>
public class HrPayrollJournalTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Employees = "/api/records/hr.employee";
    private const string People = "/api/records/core.person";
    private const string Cards = "/api/records/hr.salary-card";
    private const string Sets = "/api/records/hr.payroll-parameter-set";
    private const string Periods = "/api/records/hr.payroll-period";
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string Api = "/api/hr/payroll";
    private const string AutoPost = "accounting.journal.auto-post";
    private const string MapExpense = "accounting.journal.map.payroll-expense";

    private sealed record Setup(Guid TenantId, Guid CompanyId, ModulixUser Admin);

    [Fact]
    public async Task Locking_posts_a_balanced_accrual_entry_and_cancelling_reverses_it()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        await SetSettingAsync(admin, AutoPost, "true");
        var period = await LockablePeriodAsync(admin, s);

        var response = await LockAsync(admin, period);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var info = (await response.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["journal"]!;
        Assert.Equal("posted", info["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(info["number"]!.GetValue<string>()));

        var entries = await EntriesAsync(s, period.Id);
        var entry = Assert.Single(entries);
        Assert.Equal((JournalEntry.Sources.Payroll, JournalEntry.Statuses.Posted, s.CompanyId), (entry.Source, entry.Status, entry.CompanyId));
        Assert.Equal(entry.TotalDebit, entry.TotalCredit);
        var codes = await LedgerCodesAsync(s);
        decimal Debit(string code) => entry.Lines.Where(l => codes[l.LedgerAccountId] == code).Sum(l => l.Debit);
        decimal Credit(string code) => entry.Lines.Where(l => codes[l.LedgerAccountId] == code).Sum(l => l.Credit);
        Assert.True(Debit("770") > 33030m, "770 brüt + işveren paylarını içermeli.");
        Assert.Equal(entry.TotalDebit, Debit("770"));
        Assert.Equal(28075.50m, Credit("335"));
        Assert.True(Credit("360") >= 0m); // asgari ücrette gelir ve damga vergisi muafiyeti nedeniyle sıfır olabilir
        Assert.True(Credit("361") > 0m);
        Assert.Equal(Debit("770"), Credit("335") + Credit("360") + Credit("361"));

        // İptal: ters kayıt fişi.
        var current = await GetAsync(admin, $"{Periods}/{period.Id}");
        var cancel = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = current.Version, reason = "Hatalı giriş" });
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        Assert.Equal("posted", (await cancel.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["journal"]!["status"]!.GetValue<string>());
        var after = await EntriesAsync(s, period.Id);
        Assert.Equal(2, after.Count);
        Assert.Contains(after, e => e.ReversalOfId == entry.Id);
        Assert.Equal(JournalEntry.Statuses.Reversed, after.Single(e => e.Id == entry.Id).Status);
    }

    [Fact]
    public async Task Locking_with_auto_post_off_skips_the_entry()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        var period = await LockablePeriodAsync(admin, s);

        var response = await LockAsync(admin, period);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal("skipped", (await response.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["journal"]!["status"]!.GetValue<string>());
        Assert.Empty(await EntriesAsync(s, period.Id));
    }

    [Fact]
    public async Task Locking_with_an_unmapped_expense_account_fails_with_conflict_and_rolls_back()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        await SetSettingAsync(admin, AutoPost, "true");
        await SetSettingAsync(admin, MapExpense, "999");
        var period = await LockablePeriodAsync(admin, s);

        var response = await LockAsync(admin, period);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, body);
        Assert.Contains("999", body); // ileti eksik hesabı söyler
        Assert.DoesNotContain("{0}", body);
        Assert.NotEqual("locked", (await GetAsync(admin, $"{Periods}/{period.Id}")).Values["status"]!.GetValue<string>());
        Assert.Empty(await EntriesAsync(s, period.Id));
    }

    [Fact]
    public async Task Locking_without_the_accounting_module_succeeds_without_an_entry()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockablePeriodAsync(admin, s);

        var response = await LockAsync(admin, period);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var journal = (await response.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["journal"];
        Assert.True(journal is null || journal["status"]!.GetValue<string>() == "skipped");
        Assert.Equal("locked", (await GetAsync(admin, $"{Periods}/{period.Id}")).Values["status"]!.GetValue<string>());
        Assert.Empty(await EntriesAsync(s, period.Id));
    }

    [Fact]
    public async Task Another_tenant_cannot_see_the_payroll_entry()
    {
        var a = await SetUpAsync(accounting: true);
        var b = await SetUpAsync(accounting: true);
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await LoadTemplateAsync(adminA);
        await SetSettingAsync(adminA, AutoPost, "true");
        await LoadTemplateAsync(adminB);
        await SetSettingAsync(adminB, AutoPost, "true");
        var period = await LockablePeriodAsync(adminA, a);
        Assert.Equal(HttpStatusCode.OK, (await LockAsync(adminA, period)).StatusCode);

        var entry = Assert.Single(await EntriesAsync(a, period.Id));
        Assert.Equal(a.CompanyId, entry.CompanyId);
        var ownList = (await adminA.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={period.Id}"))!.Items;
        Assert.Single(ownList);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={period.Id}"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_user_without_payroll_manage_cannot_lock_and_no_entry_is_created()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        await SetSettingAsync(admin, AutoPost, "true");
        var period = await LockablePeriodAsync(admin, s);

        var reader = await ReaderAsync(s);
        using var readerClient = await LoginAsync(reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await LockAsync(readerClient, period)).StatusCode);
        Assert.Empty(await EntriesAsync(s, period.Id));
        Assert.NotEqual("locked", (await GetAsync(admin, $"{Periods}/{period.Id}")).Values["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cancelling_a_locked_period_with_a_stale_version_fails_and_changes_nothing()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        await SetSettingAsync(admin, AutoPost, "true");
        var period = await LockablePeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await LockAsync(admin, period)).StatusCode);
        var locked = await GetAsync(admin, $"{Periods}/{period.Id}");

        var cancel = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = locked.Version + 100, reason = "Bayat sürüm" });
        Assert.True(cancel.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed, $"{(int)cancel.StatusCode} {await cancel.Content.ReadAsStringAsync()}");
        Assert.Equal("locked", (await GetAsync(admin, $"{Periods}/{period.Id}")).Values["status"]!.GetValue<string>());
        var entry = Assert.Single(await EntriesAsync(s, period.Id));
        Assert.Equal(JournalEntry.Statuses.Posted, entry.Status);
    }

    [Fact]
    public async Task A_user_without_payroll_manage_cannot_cancel_a_locked_period()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        await SetSettingAsync(admin, AutoPost, "true");
        var period = await LockablePeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await LockAsync(admin, period)).StatusCode);
        var locked = await GetAsync(admin, $"{Periods}/{period.Id}");

        var reader = await ReaderAsync(s);
        using var readerClient = await LoginAsync(reader);
        var cancel = await readerClient.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = locked.Version, reason = "Yetkisiz" });
        Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
        Assert.Equal("locked", (await GetAsync(admin, $"{Periods}/{period.Id}")).Values["status"]!.GetValue<string>());
        var entry = Assert.Single(await EntriesAsync(s, period.Id));
        Assert.Equal(JournalEntry.Statuses.Posted, entry.Status);
    }

    [Fact]
    public async Task Locking_when_the_chart_is_loaded_only_for_another_company_skips_the_entry()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        var other = await factory.CreateCompanyAsync(s.TenantId);
        var load = await admin.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(other.Id));
        Assert.True(load.StatusCode == HttpStatusCode.OK, await load.Content.ReadAsStringAsync());
        await SetSettingAsync(admin, AutoPost, "true");
        var period = await LockablePeriodAsync(admin, s);

        var response = await LockAsync(admin, period);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal("skipped", (await response.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["journal"]!["status"]!.GetValue<string>());
        Assert.Empty(await EntriesAsync(s, period.Id));
        Assert.Equal("locked", (await GetAsync(admin, $"{Periods}/{period.Id}")).Values["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Posting_the_same_period_twice_returns_the_same_entry()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin);
        await SetSettingAsync(admin, AutoPost, "true");
        var period = await LockablePeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await LockAsync(admin, period)).StatusCode);
        var entry = Assert.Single(await EntriesAsync(s, period.Id));

        var request = new PayrollJournalRequest(s.CompanyId, period.Id, "2026/1", new DateOnly(2026, 1, 31), 33030m, 4624.20m, 330.30m, 0m, 0m, 0m, 28075.50m, 6000m, 660.60m);
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        IPayrollJournalPoster poster = scope.ServiceProvider.GetRequiredService<IPayrollJournalPoster>();
        PayrollJournalResult first = await poster.PostPayrollAsync(request, CancellationToken.None);
        PayrollJournalResult second = await poster.PostPayrollAsync(request, CancellationToken.None);
        Assert.Equal(PayrollJournalOutcome.Posted, first.Outcome);
        Assert.Equal(entry.Id, first.EntryId);
        Assert.Equal(entry.Number, first.Number);
        Assert.Equal(first.EntryId, second.EntryId);
        Assert.Equal(first.Number, second.Number);
        Assert.Single(await EntriesAsync(s, period.Id));
    }

    // --- yardımcılar ---

    private async Task<ModulixUser> ReaderAsync(Setup s)
    {
        var tenantEntity = tenants[s.TenantId];
        var reader = await factory.CreateUserAsync(tenantEntity);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(reader.Id, s.TenantId), s.CompanyId);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollView], Scope.All, reader);
        return reader;
    }

    private readonly Dictionary<Guid, Tenant> tenants = [];

    private async Task<Setup> SetUpAsync(bool accounting)
    {
        var tenant = await factory.CreateTenantAsync();
        tenants[tenant.Id] = tenant;
        await factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        if (accounting)
        {
            await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        }

        var company = await factory.CreateCompanyAsync(tenant.Id, isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, company.Id, admin);
    }

    /// <summary>Tek çalışanlı (brüt 33.030 ücret kartı), hesaplanabilir ocak 2026 dönemi.</summary>
    private async Task<RecordResponse> LockablePeriodAsync(HttpClient client, Setup s)
    {
        var preview = await client.PostAsJsonAsync($"{Api}/parameter-sets/template/preview", new { year = 2026 });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var values = (JsonObject)(await preview.Content.ReadFromJsonAsync<JsonObject>())!["values"]!.DeepClone();
        await PostAsync(client, Sets, values);

        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = "Bora", ["lastName"] = "Asgari" });
        var employee = await PostAsync(client, Employees, new JsonObject { ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01" });
        await PostAsync(client, Cards, new JsonObject
        {
            ["employeeId"] = employee.Id.ToString(), ["effectiveFrom"] = "2026-01-01", ["kind"] = "gross", ["amount"] = 33030m, ["currency"] = "TRY",
        });
        var period = await PostAsync(client, Periods, new JsonObject { ["companyId"] = s.CompanyId.ToString(), ["year"] = 2026, ["month"] = 1 });
        var fetch = await client.PostAsJsonAsync($"{Api}/periods/{period.Id}/fetch-employees", new { });
        Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
        return await GetAsync(client, $"{Periods}/{period.Id}");
    }

    private static async Task<HttpResponseMessage> LockAsync(HttpClient client, RecordResponse period) =>
        await client.PostAsJsonAsync($"{Api}/periods/{period.Id}/lock", new { version = period.Version });

    private async Task<List<JournalEntry>> EntriesAsync(Setup s, Guid periodId)
    {
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<JournalEntry>().AsNoTracking().Include(e => e.Lines).Where(e => e.SourceId == periodId || e.Source == JournalEntry.Sources.Reversal && e.ReversalOfId != null && db.Set<JournalEntry>().Any(o => o.Id == e.ReversalOfId && o.SourceId == periodId)).ToListAsync();
    }

    private async Task<Dictionary<Guid, string>> LedgerCodesAsync(Setup s)
    {
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Code);
    }

    private static async Task LoadTemplateAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
