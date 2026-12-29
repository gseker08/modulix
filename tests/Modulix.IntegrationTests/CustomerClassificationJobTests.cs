using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Segmentation;
using Modulix.Shared.Customization;
using Modulix.Shared.Access;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Otomatik müşteri sınıfı işi (<c>crm.customer-classification</c>): zamanlayıcı testlerde kapalıdır, iş <see cref="ModuleJobRunner"/> ile çağrılır.</summary>
public class CustomerClassificationJobTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string JobKey = "crm.customer-classification";
    private const string Url = "/api/crm/segmentation";
    private const string Companies = "/api/crm/companies";
    private const string Opportunities = "/api/crm/opportunities";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    [Fact]
    public async Task Share_of_converted_won_revenue_in_the_period_decides_the_class()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var big = await CompanyAsync(admin, "Büyük");
        var middle = await CompanyAsync(admin, "Orta");
        var small = await CompanyAsync(admin, "Küçük");
        var old = await CompanyAsync(admin, "Eski satışlı");
        var open = await CompanyAsync(admin, "Açık fırsatlı");
        var noRate = await CompanyAsync(admin, "Kursuz");
        await RateAsync(admin, "USD", 40m);

        await WonAsync(admin, big.Id, 2000m, "USD"); // 80 000 TRY
        await WonAsync(admin, middle.Id, 15_000m);
        await WonAsync(admin, small.Id, 5_000m);
        var outside = await WonAsync(admin, old.Id, 1_000_000m);
        await CloseDateAsync(s.TenantId, outside, Today.AddMonths(-13));
        await PostAsync<OpportunityDto>(admin, Opportunities, new SaveOpportunityRequest("Açık", open.Id, Amount: 1_000_000m));
        await WonAsync(admin, noRate.Id, 500m, "CHF");

        var setting = await SaveAsync(admin, SegmentationMethods.TurnoverShare, Shares());
        var run = await RunAsync(s.TenantId);

        Assert.Equal((3, 0, 1), (run!.Updated, run.Failed, run.Skipped));
        var (a, b, c) = Keys(setting);
        Assert.Equal<IEnumerable<string?>>([a, b, c, null, null, null], await ClassesAsync(admin, big, middle, small, old, open, noRate));
        var after = await SettingAsync(admin);
        Assert.NotNull(after.LastRunAt);
        Assert.Equal(1, after.LastRunSkippedCount);
    }

    [Fact]
    public async Task Second_run_writes_nothing_and_saving_the_rule_recalculates()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var company = await CompanyAsync(admin, "Tek");
        await WonAsync(admin, company.Id, 900m);
        var setting = await SaveAsync(admin, SegmentationMethods.FixedAmount, Amounts(1000m, 500m));
        await RunAsync(s.TenantId);
        var classified = await CardAsync(admin, company.Id);
        Assert.Equal(setting.Classes[1].Key, classified.CustomerClass);
        var audits = await AuditCountAsync(admin);

        Assert.Null(await RunAsync(s.TenantId));
        Assert.Equal((classified.Version, audits), ((await CardAsync(admin, company.Id)).Version, await AuditCountAsync(admin)));

        // Ertesi gün iş yeniden hesaplar; sınıf değişmediyse firmaya yazmaz.
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE [crm].[SegmentationPolicies] SET [LastRunAt] = {DateTimeOffset.UtcNow.AddDays(-1)} WHERE [TenantId] = {s.TenantId}"));
        }

        Assert.Equal(0, (await RunAsync(s.TenantId))!.Updated);
        Assert.Equal((classified.Version, audits), ((await CardAsync(admin, company.Id)).Version, await AuditCountAsync(admin)));

        // Ayar kaydedilince son hesap boşalır; eşiğe eşit ciro o sınıfa girer.
        var current = await SettingAsync(admin);
        var saved = await SaveAsync(admin, SegmentationMethods.FixedAmount,
            [current.Classes[0] with { MinAmount = 900m }, current.Classes[1], current.Classes[2]], current.Version);
        Assert.Null(saved.LastRunAt);
        Assert.Equal(1, (await RunAsync(s.TenantId))!.Updated);
        Assert.Equal(setting.Classes[0].Key, (await CardAsync(admin, company.Id)).CustomerClass);
    }

    [Theory]
    [InlineData(SegmentationUnclassified.None)]
    [InlineData(SegmentationUnclassified.Lowest)]
    public async Task Company_without_sales_follows_the_setting_even_without_an_owner(string mode)
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var company = await CompanyAsync(admin, "Satışsız");
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [crm].[Companies] SET [OwnerId] = NULL WHERE [Id] = {company.Id}"));
        }

        var setting = await SaveAsync(admin, SegmentationMethods.TurnoverShare, Shares(), unclassified: mode);
        await RunAsync(s.TenantId);

        var expected = mode == SegmentationUnclassified.Lowest ? setting.Classes[2].Key : null;
        Assert.Equal(expected, (await CardAsync(admin, company.Id)).CustomerClass);
    }

    [Fact]
    public async Task Automatic_class_cannot_be_changed_by_users_and_merge_keeps_the_target()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var target = await CompanyAsync(admin, "Hedef");
        var source = await CompanyAsync(admin, "Kaynak");
        await WonAsync(admin, source.Id, 2000m);
        await WonAsync(admin, target.Id, 10m);
        var setting = await SaveAsync(admin, SegmentationMethods.FixedAmount, Amounts(1000m, 500m));
        await RunAsync(s.TenantId);
        var (a, _, c) = Keys(setting);
        target = await CardAsync(admin, target.Id);
        source = await CardAsync(admin, source.Id);
        Assert.Equal((c, a), (target.CustomerClass, source.CustomerClass));

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PutAsJsonAsync($"{Companies}/{target.Id}", new SaveCompanyRequest("Hedef", CustomerClass: a, Version: target.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsJsonAsync(Companies, new SaveCompanyRequest("Yeni", CustomerClass: a))).StatusCode);

        // Boş ve aynı değer hata değildir; saklanan sınıf korunur.
        foreach (var value in new[] { null, "", c })
        {
            var kept = await admin.PutAsJsonAsync($"{Companies}/{target.Id}", new SaveCompanyRequest("Hedef", CustomerClass: value, Version: target.Version));
            Assert.True(kept.StatusCode == HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
            target = (await kept.Content.ReadFromJsonAsync<CompanyDto>())!;
            Assert.Equal(c, target.CustomerClass);
        }

        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version, new() { ["customerClass"] = "source" });
        var merged = await admin.PostAsJsonAsync($"{Companies}/{target.Id}/merge", request);
        Assert.True(merged.StatusCode == HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        Assert.Equal(c, (await CardAsync(admin, target.Id)).CustomerClass);
    }

    [Fact]
    public async Task Each_tenant_is_classified_only_from_its_own_data()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var companyA = await CompanyAsync(adminA, "A firması");
        var companyB = await CompanyAsync(adminB, "B firması");
        await WonAsync(adminA, companyA.Id, 100m);
        await WonAsync(adminB, companyB.Id, 100m);
        var settingA = await SaveAsync(adminA, SegmentationMethods.TurnoverShare, Shares());
        await SaveAsync(adminB, SegmentationMethods.TurnoverShare, Shares());

        Assert.Equal(1, (await RunAsync(a.TenantId))!.Updated);

        Assert.Equal(settingA.Classes[0].Key, (await CardAsync(adminA, companyA.Id)).CustomerClass);
        Assert.Null((await CardAsync(adminB, companyB.Id)).CustomerClass);
        Assert.Null((await SettingAsync(adminB)).LastRunAt);
    }

    [Fact]
    public async Task Manual_method_leaves_the_picked_class_alone()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var setting = await SaveAsync(admin, SegmentationMethods.Manual, Shares());
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Elle", CustomerClass: setting.Classes[1].Key));
        await WonAsync(admin, company.Id, 100m);

        Assert.Null(await RunAsync(s.TenantId));

        Assert.Equal(setting.Classes[1].Key, (await CardAsync(admin, company.Id)).CustomerClass);
        Assert.Null((await SettingAsync(admin)).LastRunAt);
    }

    [Fact]
    public async Task Closed_opportunities_feature_stops_the_job()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var company = await CompanyAsync(admin, "Kapalı bölüm");
        await WonAsync(admin, company.Id, 100m);
        await SaveAsync(admin, SegmentationMethods.TurnoverShare, Shares());
        var feature = (await admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "crm.features.disabled");
        var closed = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [feature.Key] = new("crm.opportunities", feature.Version) }));
        Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());

        Assert.Null(await RunAsync(s.TenantId));

        Assert.Null((await CardAsync(admin, company.Id)).CustomerClass);
        Assert.Null((await SettingAsync(admin)).LastRunAt);
    }

    [Fact]
    public async Task Read_only_licence_skips_the_job()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var company = await CompanyAsync(admin, "Lisans");
        await WonAsync(admin, company.Id, 100m);
        await SaveAsync(admin, SegmentationMethods.TurnoverShare, Shares());
        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(-365));

        var run = await factory.Services.GetRequiredService<ModuleJobRunner>()
            .RunTenantAsync(JobKey, s.TenantId, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.ModuleNotAllowed, run.Status);
        Assert.Null((await CardAsync(admin, company.Id)).CustomerClass);
    }

    [Fact]
    public async Task Invalid_rules_are_rejected_and_only_settings_permission_changes_the_method()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        (string Method, CustomerClassDto[] Classes, int? Period)[] invalid =
        [
            (SegmentationMethods.TurnoverShare, [new(null, "A", SharePercent: 80m), new(null, "B", SharePercent: 90m)], null),
            (SegmentationMethods.TurnoverShare, [new(null, "A", SharePercent: 100m), new(null, "B", SharePercent: 80m)], null),
            (SegmentationMethods.FixedAmount, [new(null, "A", MinAmount: 100m), new(null, "B", MinAmount: 10m)], null),
            (SegmentationMethods.TurnoverShare, Shares(), 0),
            ("Yok", Shares(), null),
        ];
        foreach (var (method, classes, period) in invalid)
        {
            var response = await admin.PutAsJsonAsync(Url, new SaveSegmentationRequest(
                SegmentationFields.CustomerGroup, classes, ClassMethod: method, PeriodMonths: period));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }

        var writer = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [CompaniesRead, CompaniesWrite], Scope.All, writer);
        using var client = await LoginAsync(writer);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Url, new SaveSegmentationRequest(
            SegmentationFields.CustomerGroup, Shares(), ClassMethod: SegmentationMethods.TurnoverShare))).StatusCode);
        // Genel kayıt ucundan da yazılamaz.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/records/crm.segmentation-policy",
            new RecordWriteRequest(new JsonObject { ["classMethod"] = SegmentationMethods.TurnoverShare }))).StatusCode);
    }

    [Fact]
    public async Task Company_with_an_unrated_win_keeps_its_class()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var setting = await SaveAsync(admin, SegmentationMethods.Manual, Amounts(1000m, 500m));
        var company = await PostAsync<CompanyDto>(admin, Companies, new SaveCompanyRequest("Kursuz", CustomerClass: setting.Classes[0].Key));
        await WonAsync(admin, company.Id, 5000m, "CHF");
        await SaveAsync(admin, SegmentationMethods.FixedAmount, setting.Classes, setting.Version);

        var run = await RunAsync(s.TenantId);

        Assert.Equal((0, 1, 1), (run!.Updated, run.Skipped, run.Kept));
        Assert.Equal(setting.Classes[0].Key, (await CardAsync(admin, company.Id)).CustomerClass);
    }

    [Fact]
    public async Task Class_required_by_the_form_layout_does_not_block_the_automatic_method()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var setting = await SaveAsync(admin, SegmentationMethods.FixedAmount, Amounts(1000m, 500m));
        var layout = (await admin.GetFromJsonAsync<List<FormLayoutDto>>("/api/form-layouts"))!.Single(l => l.EntityKey == "crm.company");
        var required = await admin.PutAsJsonAsync("/api/customization/form-layouts/crm.company", new SaveFormLayoutRequest(
            layout.Tabs, layout.Sections,
            [.. layout.Fields.Select(f => new SaveFormFieldRequest(f.Key, f.Section, f.Span, f.Required || f.Key == "customerClass", f.Visible))],
            layout.Version));
        Assert.True(required.IsSuccessStatusCode, await required.Content.ReadAsStringAsync());

        var company = await CompanyAsync(admin, "Zorunlu sınıf");
        var updated = await admin.PutAsJsonAsync($"{Companies}/{company.Id}", new SaveCompanyRequest("Yeni ad", Version: company.Version));
        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        var sale = await WonAsync(admin, company.Id, 100m);
        var written = (await RunAsync(s.TenantId))!;
        Assert.Equal((1, 0), (written.Updated, written.Failed));
        Assert.Equal(setting.Classes[2].Key, (await CardAsync(admin, company.Id)).CustomerClass);

        // Satış dönemden çıkınca iş sınıfı boş yazar.
        await CloseDateAsync(s.TenantId, sale, Today.AddMonths(-13));
        var current = await SettingAsync(admin);
        await SaveAsync(admin, SegmentationMethods.FixedAmount, current.Classes, current.Version);
        var cleared = (await RunAsync(s.TenantId))!;
        Assert.Equal((1, 0), (cleared.Updated, cleared.Failed));
        Assert.Null((await CardAsync(admin, company.Id)).CustomerClass);
    }

    [Fact]
    public async Task Batch_limit_leaves_the_rest_to_the_next_turn_and_writes_are_audited()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var first = await CompanyAsync(admin, "Birinci");
        var second = await CompanyAsync(admin, "İkinci");
        await WonAsync(admin, first.Id, 100m);
        await WonAsync(admin, second.Id, 100m);
        await SaveAsync(admin, SegmentationMethods.TurnoverShare, Shares());
        var audits = await AuditCountAsync(admin);
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting($"Jobs:{JobKey}:BatchSize", "1"));
        var runner = host.Services.GetRequiredService<ModuleJobRunner>();

        var turn = (await runner.RunTenantAsync(JobKey, s.TenantId, CancellationToken.None)).Result!;
        Assert.True(turn.HasMoreWork);
        Assert.Null((await SettingAsync(admin)).LastRunAt);
        turn = (await runner.RunTenantAsync(JobKey, s.TenantId, CancellationToken.None)).Result!;
        Assert.False(turn.HasMoreWork);
        Assert.NotNull((await SettingAsync(admin)).LastRunAt);

        Assert.Equal(audits + 2, await AuditCountAsync(admin));
        var log = (await admin.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=crm.company"))!;
        Assert.Contains(log.Items.First().Changes, c => c.Field == "customerClass");
    }

    [Fact]
    public async Task Only_wins_inside_the_selected_period_count()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var firstDay = await CompanyAsync(admin, "Dönemin ilk günü");
        var dayBefore = await CompanyAsync(admin, "Dönemden bir gün önce");
        var lost = await CompanyAsync(admin, "Kaybedilen");
        await CloseDateAsync(s.TenantId, await WonAsync(admin, firstDay.Id, 100m), Today.AddMonths(-3).AddDays(1));
        await CloseDateAsync(s.TenantId, await WonAsync(admin, dayBefore.Id, 100m), Today.AddMonths(-3));
        var opportunity = await PostAsync<OpportunityDto>(admin, Opportunities,
            new SaveOpportunityRequest("Kayıp", lost.Id, Amount: 1_000_000m));
        var closed = await admin.PostAsJsonAsync($"{Opportunities}/{opportunity.Id}/lose", new LoseOpportunityRequestDto(opportunity.Version, "Price"));
        Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
        var setting = await SaveAsync(admin, SegmentationMethods.FixedAmount, Amounts(1000m, 50m), period: 3);

        Assert.Equal(1, (await RunAsync(s.TenantId))!.Updated);

        Assert.Equal<IEnumerable<string?>>([setting.Classes[1].Key, null, null], await ClassesAsync(admin, firstDay, dayBefore, lost));
    }

    [Fact]
    public async Task Revenue_is_converted_to_the_company_currency()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var currency = (await admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "core.regional.currency");
        var changed = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [currency.Key] = new("USD", currency.Version) }));
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());
        await RateAsync(admin, "USD", 40m);
        var company = await CompanyAsync(admin, "Liralı satış");
        await WonAsync(admin, company.Id, 4000m); // 100 USD
        var setting = await SaveAsync(admin, SegmentationMethods.FixedAmount, Amounts(1000m, 100m));

        var run = await RunAsync(s.TenantId);

        Assert.Equal((1, 0), (run!.Updated, run.Skipped));
        Assert.Equal(setting.Classes[1].Key, (await CardAsync(admin, company.Id)).CustomerClass);
    }

    private static CustomerClassDto[] Shares() =>
        [new(null, "A", SharePercent: 80m), new(null, "B", SharePercent: 95m), new(null, "C", SharePercent: 100m)];

    private static CustomerClassDto[] Amounts(decimal first, decimal second) =>
        [new(null, "A", MinAmount: first), new(null, "B", MinAmount: second), new(null, "C", MinAmount: 0m)];

    private static (string A, string B, string C) Keys(SegmentationSettingsDto setting) =>
        (setting.Classes[0].Key!, setting.Classes[1].Key!, setting.Classes[2].Key!);

    private async Task<CustomerClassificationJobRun?> RunAsync(Guid tenantId)
    {
        var run = await factory.Services.GetRequiredService<ModuleJobRunner>()
            .RunTenantAsync(JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return run.Result?.Details as CustomerClassificationJobRun;
    }

    private static async Task<SegmentationSettingsDto> SaveAsync(
        HttpClient client, string method, IReadOnlyList<CustomerClassDto> classes, long? version = null, string? unclassified = null, int period = 12)
    {
        var response = await client.PutAsJsonAsync(Url, new SaveSegmentationRequest(
            SegmentationFields.CustomerGroup, classes, version, method, period, unclassified));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SegmentationSettingsDto>())!;
    }

    private static async Task<SegmentationSettingsDto> SettingAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SegmentationSettingsDto>(Url))!;

    private static Task<CompanyDto> CompanyAsync(HttpClient client, string name) =>
        PostAsync<CompanyDto>(client, Companies, new SaveCompanyRequest(name));

    private static async Task<CompanyDto> CardAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{id}"))!;

    private static async Task<string?[]> ClassesAsync(HttpClient client, params CompanyDto[] companies)
    {
        var result = new string?[companies.Length];
        for (var i = 0; i < companies.Length; i++)
        {
            result[i] = (await CardAsync(client, companies[i].Id)).CustomerClass;
        }

        return result;
    }

    private static async Task<int> AuditCountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=crm.company"))!.TotalCount;

    private static async Task<Guid> WonAsync(HttpClient client, Guid companyId, decimal amount, string currency = "TRY")
    {
        var opportunity = await PostAsync<OpportunityDto>(client, Opportunities,
            new SaveOpportunityRequest("Satış", companyId, Amount: amount, Currency: currency));
        var response = await client.PostAsJsonAsync($"{Opportunities}/{opportunity.Id}/win", new WinOpportunityRequestDto(opportunity.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return opportunity.Id;
    }

    private async Task CloseDateAsync(Guid tenantId, Guid opportunityId, DateOnly date)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [crm].[Opportunities] SET [ActualCloseDate] = {date} WHERE [Id] = {opportunityId}"));
    }

    private static async Task RateAsync(HttpClient client, string from, decimal rate)
    {
        var response = await client.PostAsJsonAsync("/api/records/core.exchange-rate", new RecordWriteRequest(new JsonObject
        {
            ["fromCurrency"] = from,
            ["toCurrency"] = "TRY",
            ["rate"] = rate,
            ["validOn"] = Today.AddYears(-2).ToString("yyyy-MM-dd"),
            ["source"] = ExchangeRateSources.Manual,
        }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    private async Task<(Tenant Tenant, Guid TenantId, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        return (tenant, tenant.Id, admin);
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
