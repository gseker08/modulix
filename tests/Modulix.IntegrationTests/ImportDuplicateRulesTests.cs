using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Contracts.Duplicates;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Imports;
using Modulix.Shared.Settings;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// İçe aktarmanın yayınlı mükerrer kurallarına bağlanması (veri-d1-prc): kural varken kural uyarısı, ayar kapalıyken ve kural yokken eski sabit denetim,
/// dosya içi kesin tekrarın hâlâ hata olması, kuru çalışma ile uygulamanın aynı sonucu vermesi, tenant izolasyonu ve kapsam dışı kaydın sezdirilmemesi.
/// </summary>
public class ImportDuplicateRulesTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private const string SettingKey = "crm.duplicate-detection.on-import";

    private static readonly string[] AdminPermissions =
    [
        RunImports, CompaniesRead, CompaniesWrite, DuplicateRulesRead, DuplicateRulesManage, "core.settings.manage",
    ];

    [Fact]
    public async Task A_published_rule_warns_with_its_name_and_the_row_is_still_imported()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, "Beta Nakliyat");
        await PublishNamePrefixRuleAsync(s.Admin, "Ad ilk 4");

        ImportRunDetailDto result = await RunAsync(s.Admin, "Firma adı\r\nBetamax Ltd\r\nTamamen Farklı\r\n");

        Assert.Equal((2, 0), (result.Run.CreatedCount, result.Run.FailedCount));
        ImportIssueDto issue = Assert.Single(result.Issues.Items);
        Assert.Equal((2, "duplicate-possible", "Warning"), (issue.RowNo, issue.Code, issue.Severity));
        Assert.Contains("Ad ilk 4", issue.Message);
        Assert.Contains("Beta Nakliyat", issue.Message);
    }

    [Fact]
    public async Task Dry_run_and_apply_report_the_same_rule_warnings()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, "Beta Nakliyat");
        await PublishNamePrefixRuleAsync(s.Admin, "Ad ilk 4");
        const string csv = "Firma adı\r\nBetamax Ltd\r\n";

        ImportRunDetailDto preview = await RunAsync(s.Admin, csv, preview: true);
        ImportRunDetailDto applied = await RunAsync(s.Admin, csv);

        Assert.Equal(preview.Issues.Items.Select(i => (i.RowNo, i.Code, i.Message)), applied.Issues.Items.Select(i => (i.RowNo, i.Code, i.Message)));
        Assert.Contains("Ad ilk 4", Assert.Single(applied.Issues.Items).Message);
    }

    [Fact]
    public async Task Without_a_published_rule_or_with_the_setting_off_the_fixed_check_applies()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, "Acme");

        // Yayınlı kural yok: eski sabit denetim (aynı ad), kural uyarısı yok.
        ImportRunDetailDto fixedCheck = await RunAsync(s.Admin, "Firma adı\r\nAcme\r\n");
        ImportIssueDto fixedIssue = Assert.Single(fixedCheck.Issues.Items);
        Assert.Equal("duplicate-possible", fixedIssue.Code);
        Assert.DoesNotContain("Mükerrer kural", fixedIssue.Message);

        // Kural yayınlı ama ayar kapalı: kural motoru çalışmaz, eski uyarı döner.
        await CompanyAsync(s.Admin, "Beta Nakliyat");
        await PublishNamePrefixRuleAsync(s.Admin, "Ad ilk 4");
        await SetOnImportAsync(s.Admin, "false");

        ImportRunDetailDto off = await RunAsync(s.Admin, "Firma adı\r\nBetamax Ltd\r\nAcme\r\n");
        ImportIssueDto offIssue = Assert.Single(off.Issues.Items);
        Assert.Equal(3, offIssue.RowNo);
        Assert.DoesNotContain("Mükerrer kural", offIssue.Message);
    }

    [Fact]
    public async Task An_exact_duplicate_inside_the_file_is_still_a_row_error_with_rules_on()
    {
        Setup s = await SetUpAsync();
        await PublishNamePrefixRuleAsync(s.Admin, "Ad ilk 4");

        ImportRunDetailDto result = await RunAsync(s.Admin, "Firma adı;Vergi numarası\r\nBir;1111111111\r\nİki;1111111111\r\n");

        Assert.Equal((1, 1), (result.Run.CreatedCount, result.Run.FailedCount));
        ImportIssueDto issue = Assert.Single(result.Issues.Items);
        Assert.Equal((3, "duplicate-exact", "Error"), (issue.RowNo, issue.Code, issue.Severity));
    }

    [Fact]
    public async Task Another_tenants_rules_and_records_do_not_affect_the_import()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        await CompanyAsync(a.Admin, "Beta Nakliyat");
        await PublishNamePrefixRuleAsync(a.Admin, "Ad ilk 4");

        ImportRunDetailDto result = await RunAsync(b.Admin, "Firma adı\r\nBetamax Ltd\r\n");

        Assert.Equal(1, result.Run.CreatedCount);
        Assert.Empty(result.Issues.Items);
    }

    [Fact]
    public async Task A_record_outside_the_users_scope_is_not_revealed_by_the_rule_warning()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, "Beta Nakliyat");
        await PublishNamePrefixRuleAsync(s.Admin, "Ad ilk 4");

        ModulixUser limited = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [RunImports, CompaniesRead, CompaniesWrite], RecordScope.Own, limited);
        using HttpClient client = await LoginAsync(limited.Email!);

        ImportRunDetailDto result = await RunAsync(client, "Firma adı\r\nBetamax Ltd\r\n");

        Assert.Equal(1, result.Run.CreatedCount);
        Assert.DoesNotContain(result.Issues.Items, i => i.Message.Contains("Beta Nakliyat") || i.Message.Contains("Ad ilk 4"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failing_rule_check_falls_back_to_the_fixed_check_and_does_not_stop_the_import(bool throws)
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, "Acme");
        var check = new FailingDuplicateCheck(throws);
        using var broken = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICrmDuplicateCheck>();
            services.AddSingleton<ICrmDuplicateCheck>(check);
        }));
        using HttpClient client = broken.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(s.AdminEmail, ModulixApiFactory.Password))).StatusCode);

        ImportRunDetailDto result = await RunAsync(client, "Firma adı\r\nAcme\r\nTamamen Farklı\r\n");

        Assert.Equal(2, check.RowCalls);
        Assert.Equal((2, 0), (result.Run.CreatedCount, result.Run.FailedCount));
        ImportIssueDto issue = Assert.Single(result.Issues.Items);
        Assert.Equal((2, "duplicate-possible", "Warning"), (issue.RowNo, issue.Code, issue.Severity));
        Assert.DoesNotContain("Mükerrer kural", issue.Message);
    }

    [Fact]
    public async Task Rule_warnings_are_written_in_the_language_of_the_member_who_started_the_import()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, "Beta Nakliyat");
        await PublishNamePrefixRuleAsync(s.Admin, "Ad ilk 4");
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Users.Where(u => u.Email == s.AdminEmail)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.PreferredLanguage, "en"));
        }

        ImportRunDetailDto result = await RunAsync(s.Admin, "Firma adı\r\nBetamax Ltd\r\n");

        Assert.Equal(
            "Duplicate rule: Ad ilk 4 (matching record: Beta Nakliyat); the row is still imported.",
            Assert.Single(result.Issues.Items).Message);
    }

    private sealed class FailingDuplicateCheck(bool throws) : ICrmDuplicateCheck
    {
        private int rowCalls;

        public int RowCalls => rowCalls;

        public Task<bool> IsApplicableAsync(string entityKey, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<CrmDuplicateCheckResult> CheckImportRowAsync(CrmDuplicateQuery query, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref rowCalls);
            return throws
                ? throw new InvalidOperationException("Sınama: mükerrer denetimi hata verdi.")
                : Task.FromResult(new CrmDuplicateCheckResult(true, [], "Sınama hatası."));
        }
    }

    private sealed record Setup(Core.Platform.Tenant Tenant, HttpClient Admin, string AdminEmail);

    private async Task<Setup> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, admin);
        return new Setup(tenant, await LoginAsync(admin.Email!), admin.Email!);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task CompanyAsync(HttpClient client, string name)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task PublishNamePrefixRuleAsync(HttpClient client, string name)
    {
        HttpResponseMessage created = await client.PostAsJsonAsync("/api/crm/duplicate-rules", new SaveDuplicateRuleRequest(name, "company"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        DuplicateRuleDto rule = (await created.Content.ReadFromJsonAsync<DuplicateRuleDto>())!;
        HttpResponseMessage condition = await client.PostAsJsonAsync("/api/crm/duplicate-rule-conditions", new SaveDuplicateRuleConditionRequest(rule.Id, "name", "FirstN", 4));
        Assert.Equal(HttpStatusCode.Created, condition.StatusCode);
        HttpResponseMessage published = await client.PostAsJsonAsync($"/api/crm/duplicate-rules/{rule.Id}/publish", new DuplicateRuleActionRequest(rule.Version));
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
    }

    private static async Task SetOnImportAsync(HttpClient client, string value)
    {
        SettingsResponse all = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!;
        SettingDto current = all.Settings.First(x => x.Key == SettingKey);
        HttpResponseMessage saved = await client.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [current.Key] = new(value, current.Version) }));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    private static async Task<ImportRunDetailDto> RunAsync(HttpClient client, string csv, bool preview = false)
    {
        ByteArrayContent content = new(Encoding.UTF8.GetBytes(csv));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        HttpResponseMessage response = await client.PostAsync($"{(preview ? "/api/imports/preview" : "/api/imports")}?entityKey={Company}&fileName=liste.csv", content);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        ImportRunDetailDto detail = (await response.Content.ReadFromJsonAsync<ImportRunDetailDto>())!;
        for (int attempt = 0; detail.Run.Status is "Pending" or "Running"; attempt++)
        {
            Assert.True(attempt < 1200, "İçe aktarma bitmedi.");
            await Task.Delay(100);
            detail = (await client.GetFromJsonAsync<ImportRunDetailDto>($"/api/imports/{detail.Run.Id}?pageSize=200"))!;
        }

        return (await client.GetFromJsonAsync<ImportRunDetailDto>($"/api/imports/{detail.Run.Id}?pageSize=200"))!;
    }
}
