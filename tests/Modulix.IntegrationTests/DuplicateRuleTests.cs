using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Mükerrer algılama kuralları (ADR-0013 eki): kural ve koşul tanımı, doğrulama, yayın sınırı, yayınlı kuralın salt okunurluğu,
/// firma önerisinde kuralın devreye girmesi, kural yokken eski davranış, ayar, tenant izolasyonu ve yetki.
/// </summary>
public class DuplicateRuleTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Rules = "/api/crm/duplicate-rules";
    private const string Conditions = "/api/crm/duplicate-rule-conditions";

    private static readonly string[] AdminPermissions =
    [
        DuplicateRulesRead, DuplicateRulesManage, CompaniesRead, CompaniesWrite, ContactsRead, "core.settings.manage",
    ];

    [Fact]
    public async Task A_published_rule_drives_the_company_suggestions_and_unpublishing_restores_the_fixed_behaviour()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, new SaveCompanyRequest("Beta Nakliyat", TaxNumber: "1234567890"));

        // Yayınlı kural yok: eski sabit davranış (Betamax, Beta Nakliyat'a benzer sayılmaz).
        Assert.Empty(await SuggestAsync(s.Admin, "name=Betamax%20Ltd"));

        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Ad ilk 4", "company");
        DuplicateRuleConditionDto condition = await ConditionAsync(s.Admin, rule.Id, "name", "FirstN", 4);
        Assert.Equal(4, condition.Length);
        DuplicateRuleDto published = await ActionAsync(s.Admin, rule, "publish");
        Assert.Equal("Published", published.Status);

        List<DuplicateCandidateDto> hits = await SuggestAsync(s.Admin, "name=Betamax%20Ltd");
        Assert.Contains(hits, h => h.Name == "Beta Nakliyat");
        Assert.Contains(hits.SelectMany(h => h.Reasons), r => r.Contains("Ad ilk 4"));

        // Vergi numarası eşleşmesi kural varken de sabit olarak gelir.
        List<DuplicateCandidateDto> byTax = await SuggestAsync(s.Admin, "taxNumber=1234567890");
        Assert.Contains(byTax, h => h.Name == "Beta Nakliyat");

        // Yayından kaldırınca eski davranış döner.
        DuplicateRuleDto draft = await ActionAsync(s.Admin, published, "unpublish");
        Assert.Equal("Draft", draft.Status);
        Assert.Empty(await SuggestAsync(s.Admin, "name=Betamax%20Ltd"));
    }

    [Fact]
    public async Task Without_a_published_rule_the_fixed_name_similarity_still_applies()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, new SaveCompanyRequest("Acme Lojistik"));
        Assert.Contains(await SuggestAsync(s.Admin, "name=Acme"), h => h.Name == "Acme Lojistik");
    }

    [Fact]
    public async Task Conditions_combine_with_and_inside_a_rule()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, new SaveCompanyRequest("Gama Depo", City: "Izmir"));
        await CompanyAsync(s.Admin, new SaveCompanyRequest("Gama Yapı", City: "Bursa"));
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Ad ve şehir", "company");
        await ConditionAsync(s.Admin, rule.Id, "name", "FirstN", 4);
        await ConditionAsync(s.Admin, rule.Id, "city", "Exact", null);
        await ActionAsync(s.Admin, rule, "publish");

        List<DuplicateCandidateDto> hits = await SuggestAsync(s.Admin, "name=Gamaz%20Test&city=Izmir");
        Assert.Contains(hits, h => h.Name == "Gama Depo");
        Assert.DoesNotContain(hits, h => h.Name == "Gama Yapı");
    }

    [Fact]
    public async Task The_on_save_setting_turns_the_suggestions_off()
    {
        Setup s = await SetUpAsync();
        await CompanyAsync(s.Admin, new SaveCompanyRequest("Acme Lojistik"));
        Assert.NotEmpty(await SuggestAsync(s.Admin, "name=Acme"));

        SettingsResponse all = (await s.Admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!;
        SettingDto current = all.Settings.First(x => x.Key == "crm.duplicate-detection.on-save");
        HttpResponseMessage saved = await s.Admin.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [current.Key] = new("false", current.Version) }));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        Assert.Empty(await SuggestAsync(s.Admin, "name=Acme"));
    }

    [Fact]
    public async Task Condition_validation_rejects_a_fourth_condition_unknown_fields_bad_similar_and_bad_lengths()
    {
        Setup s = await SetUpAsync();
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Doğrulama", "company");
        await ConditionAsync(s.Admin, rule.Id, "name", "Exact", null);
        await ConditionAsync(s.Admin, rule.Id, "city", "Exact", null);
        await ConditionAsync(s.Admin, rule.Id, "email", "Exact", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, rule.Id, "phone", "Exact", null)).StatusCode);

        DuplicateRuleDto other = await RuleAsync(s.Admin, "Diğer", "company");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, other.Id, "salary", "Exact", null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, other.Id, "firstName", "Exact", null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, other.Id, "city", "Similar", null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, other.Id, "name", "FirstN", 0)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, other.Id, "name", "FirstN", 51)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, other.Id, "name", "LastN", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostConditionAsync(s.Admin, other.Id, "name", "Similar", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostConditionAsync(s.Admin, other.Id, "name", "LastN", 50)).StatusCode);

        // Kişide benzerlik yalnız ad ve soyadda.
        DuplicateRuleDto contact = await RuleAsync(s.Admin, "Kişi", "contact");
        Assert.Equal(HttpStatusCode.Created, (await PostConditionAsync(s.Admin, contact.Id, "firstName", "Similar", null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, contact.Id, "email", "Similar", null)).StatusCode);
    }

    [Fact]
    public async Task A_rule_without_conditions_cannot_be_published_and_the_sixth_published_rule_per_type_is_rejected()
    {
        Setup s = await SetUpAsync();
        DuplicateRuleDto empty = await RuleAsync(s.Admin, "Koşulsuz", "lead");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PublishRawAsync(s.Admin, empty)).StatusCode);

        DuplicateRuleDto[] rules = new DuplicateRuleDto[6];
        for (int i = 0; i < 6; i++)
        {
            rules[i] = await RuleAsync(s.Admin, $"Kural {i}", "company");
            await ConditionAsync(s.Admin, rules[i].Id, "email", "Exact", null);
        }

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await PublishRawAsync(s.Admin, rules[i])).StatusCode);
        }

        Assert.Equal("Published", (await s.Admin.GetFromJsonAsync<DuplicateRuleDto>($"{Rules}/{rules[0].Id}"))!.Status);
        Assert.Equal(5, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[DuplicateRules] WHERE [EntityType] = 'company' AND [Status] = 'Published'"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PublishRawAsync(s.Admin, rules[5])).StatusCode);

        // Sınır tür başınadır: başka türde yayın sürer.
        DuplicateRuleDto contact = await RuleAsync(s.Admin, "Kişi kuralı", "contact");
        await ConditionAsync(s.Admin, contact.Id, "email", "Exact", null);
        Assert.Equal(HttpStatusCode.OK, (await PublishRawAsync(s.Admin, contact)).StatusCode);
    }

    [Fact]
    public async Task A_published_rule_and_its_conditions_are_read_only()
    {
        Setup s = await SetUpAsync();
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Kilitli", "company");
        DuplicateRuleConditionDto condition = await ConditionAsync(s.Admin, rule.Id, "email", "Exact", null);
        DuplicateRuleDto published = await ActionAsync(s.Admin, rule, "publish");

        Assert.Equal(HttpStatusCode.Conflict,
            (await s.Admin.PutAsJsonAsync($"{Rules}/{rule.Id}", new SaveDuplicateRuleRequest("Yeni ad", "company", true, published.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.DeleteAsync($"{Rules}/{rule.Id}?version={published.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await s.Admin.PutAsJsonAsync($"{Conditions}/{condition.Id}",
                new SaveDuplicateRuleConditionRequest(rule.Id, "phone", "Exact", null, 1, condition.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.DeleteAsync($"{Conditions}/{condition.Id}?version={condition.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostConditionAsync(s.Admin, rule.Id, "phone", "Exact", null)).StatusCode);

        // Yayından kaldırınca taslak düzenlenebilir.
        DuplicateRuleDto draft = await ActionAsync(s.Admin, published, "unpublish");
        Assert.Equal(HttpStatusCode.OK,
            (await s.Admin.PutAsJsonAsync($"{Rules}/{rule.Id}", new SaveDuplicateRuleRequest("Yeni ad", "company", true, draft.Version))).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_publish_the_rule()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        DuplicateRuleDto rule = await RuleAsync(a.Admin, "Yalnız A", "company");
        await ConditionAsync(a.Admin, rule.Id, "email", "Exact", null);

        IReadOnlyList<DuplicateRuleDto> seen = (await b.Admin.GetFromJsonAsync<CrmPage<DuplicateRuleDto>>(Rules))!.Items;
        Assert.DoesNotContain(seen, r => r.Id == rule.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Rules}/{rule.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PublishRawAsync(b.Admin, rule)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(b.Admin, rule.Id, "phone", "Exact", null)).StatusCode);
        Assert.Equal("Draft", (await a.Admin.GetFromJsonAsync<DuplicateRuleDto>($"{Rules}/{rule.Id}"))!.Status);
    }

    [Fact]
    public async Task Users_without_the_permissions_cannot_read_or_write_rules()
    {
        Setup s = await SetUpAsync();
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Korumalı", "company");
        await ConditionAsync(s.Admin, rule.Id, "email", "Exact", null);

        ModulixUser reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [DuplicateRulesRead], reader);
        HttpClient readerClient = await LoginAsync(reader.Email!);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Rules)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Conditions)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Rules, new SaveDuplicateRuleRequest("Yeni", "company"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostConditionAsync(readerClient, rule.Id, "phone", "Exact", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PublishRawAsync(readerClient, rule)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.DeleteAsync($"{Rules}/{rule.Id}")).StatusCode);

        ModulixUser nobody = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [CompaniesRead], nobody);
        HttpClient nobodyClient = await LoginAsync(nobody.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobodyClient.GetAsync(Rules)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobodyClient.GetAsync(Conditions)).StatusCode);
    }

    [Fact]
    public async Task The_generic_update_ignores_the_status_and_the_rule_stays_a_draft()
    {
        Setup s = await SetUpAsync();
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Durum denemesi", "company");
        await ConditionAsync(s.Admin, rule.Id, "taxNumber", "Exact", null);

        HttpResponseMessage response = await s.Admin.PutAsJsonAsync($"{Rules}/{rule.Id}",
            new { name = rule.Name, entityType = "company", ignoreEmpty = true, status = "Published", version = rule.Version });
        // Genel kaydetme isteğinde durum alanı yoktur: gönderilen değer yok sayılır (depo ayrıca kapı kapalıyken durum değişikliğini reddeder).
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        DuplicateRuleDto current = (await s.Admin.GetFromJsonAsync<DuplicateRuleDto>($"{Rules}/{rule.Id}"))!;
        Assert.Equal("Draft", current.Status);
    }

    [Fact]
    public async Task Company_contact_rules_accept_only_one_exact_email_or_phone_condition_and_names_are_unique_per_type()
    {
        Setup s = await SetUpAsync();
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Iletisim", "company");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, rule.Id, "email", "FirstN", 4)).StatusCode);
        await ConditionAsync(s.Admin, rule.Id, "email", "Exact", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostConditionAsync(s.Admin, rule.Id, "phone", "Exact", null)).StatusCode);

        // Müşteri adayında e-posta kayıt alanıdır: kısıt uygulanmaz.
        DuplicateRuleDto lead = await RuleAsync(s.Admin, "Aday", "lead");
        await ConditionAsync(s.Admin, lead.Id, "email", "FirstN", 4);

        HttpResponseMessage same = await s.Admin.PostAsJsonAsync(Rules, new SaveDuplicateRuleRequest("Iletisim", "company"));
        Assert.True(same.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict, same.StatusCode.ToString());
    }

    [Fact]
    public async Task An_email_and_name_rule_matches_companies_by_the_contact_value_and_the_name_condition()
    {
        Setup s = await SetUpAsync();
        // E-posta firmanın iletişim noktasıdır (paylaşılmayan nokta eşleşir); aynı adres iki firmada da var, ad koşulu ayırır.
        foreach (string name in new[] { "Sigma Depo", "Omega Yapi" })
        {
            HttpResponseMessage created = await s.Admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
            CompanyDto company = (await created.Content.ReadFromJsonAsync<CompanyDto>())!;
            HttpResponseMessage point = await s.Admin.PostAsJsonAsync("/api/crm/contact-points", new SaveContactPointRequest(company.Id, "satis@sigma.test", "Email"));
            Assert.True(point.StatusCode == HttpStatusCode.Created, $"{point.StatusCode}: {await point.Content.ReadAsStringAsync()}");
        }
        DuplicateRuleDto rule = await RuleAsync(s.Admin, "Ad ve eposta", "company");
        await ConditionAsync(s.Admin, rule.Id, "name", "FirstN", 5);
        await ConditionAsync(s.Admin, rule.Id, "email", "Exact", null);
        await ActionAsync(s.Admin, rule, "publish");

        List<DuplicateCandidateDto> hits = await SuggestAsync(s.Admin, "name=Sigma%20Yeni&email=satis@sigma.test");
        Assert.Contains(hits, h => h.Name == "Sigma Depo");
        Assert.DoesNotContain(hits, h => h.Name == "Omega Yapi");
        Assert.Empty(await SuggestAsync(s.Admin, "name=Delta%20Yeni&email=satis@sigma.test"));
    }

    private sealed record Setup(Core.Platform.Tenant Tenant, HttpClient Admin);

    private async Task<Setup> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, admin);
        return new Setup(tenant, await LoginAsync(admin.Email!));
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task<DuplicateRuleDto> RuleAsync(HttpClient client, string name, string entityType)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Rules, new SaveDuplicateRuleRequest(name, entityType));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DuplicateRuleDto>())!;
    }

    private static Task<HttpResponseMessage> PostConditionAsync(HttpClient client, Guid ruleId, string field, string mode, int? length) =>
        client.PostAsJsonAsync(Conditions, new SaveDuplicateRuleConditionRequest(ruleId, field, mode, length));

    private static async Task<DuplicateRuleConditionDto> ConditionAsync(HttpClient client, Guid ruleId, string field, string mode, int? length)
    {
        HttpResponseMessage response = await PostConditionAsync(client, ruleId, field, mode, length);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DuplicateRuleConditionDto>())!;
    }

    private static Task<HttpResponseMessage> PublishRawAsync(HttpClient client, DuplicateRuleDto rule) =>
        client.PostAsJsonAsync($"{Rules}/{rule.Id}/publish", new DuplicateRuleActionRequest(null));

    private static async Task<DuplicateRuleDto> ActionAsync(HttpClient client, DuplicateRuleDto rule, string action)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Rules}/{rule.Id}/{action}", new DuplicateRuleActionRequest(rule.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DuplicateRuleDto>())!;
    }

    private static async Task CompanyAsync(HttpClient client, SaveCompanyRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/companies", request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<List<DuplicateCandidateDto>> SuggestAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"/api/crm/companies/duplicates?{query}"))!;
}
