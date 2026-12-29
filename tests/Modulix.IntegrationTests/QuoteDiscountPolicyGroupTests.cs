using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Customization;
using Modulix.Shared.Records;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Müşteri grubuna göre indirim politikaları: seçim süzgeci, kendiliğinden ekleme, firma değişimi, tenant izolasyonu ve yetki.</summary>
public class QuoteDiscountPolicyGroupTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Quotes = "/api/crm/quotes";
    private const string Lines = "/api/crm/quote-lines";
    private const string Policies = "/api/crm/discount-policies";
    private const string Companies = "/api/crm/companies";
    private const string Options = "/api/crm/quotes/discount-policy-options?currency=TRY";

    [Fact]
    public async Task A_new_quote_receives_the_group_policies_once_and_keeps_them_after_definitions_change()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        DiscountPolicyDto dealer = await PolicyAsync(client, Auto("Bayi indirimi", "bayi", 10m));
        Assert.Equal(("Bayi", true), (dealer.CustomerGroup, dealer.AutoApply));
        var listed = (await client.GetFromJsonAsync<CrmPage<DiscountPolicyDto>>(Policies))!.Items.Single();
        Assert.Equal(("Bayi", true), (listed.CustomerGroup, listed.AutoApply));
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Elle", Percent: 3m, CustomerGroup: "Bayi"));
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Genel", Percent: 2m));
        await PolicyAsync(client, Auto("Distribütör", "Distributor", 12m));
        await PolicyAsync(client, Auto("Pasif", "Bayi", 5m) with { IsActive = false });
        await PolicyAsync(client, Auto("Dolmuş", "Bayi", 5m) with { ValidTo = today.AddDays(-1) });
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Avro", Amount: 5m, Currency: "EUR", CustomerGroup: "Bayi", AutoApply: true));

        QuoteDto quote = await QuoteAsync(client, s.DealerId);
        QuoteDiscountPolicyDto only = Assert.Single(quote.DiscountPolicies!);
        Assert.Equal((dealer.Id, "Bayi", true), (only.PolicyId, only.CustomerGroup, only.AutoApplied));
        await LineAsync(client, quote.Id, 1000m);
        quote = await GetAsync(client, quote.Id);
        Assert.Equal((900m, 100m), (quote.NetTotal, quote.PolicyDiscountTotal));
        Assert.Contains(await HistoryAsync(client, quote.Id), e => e.Kind == "DiscountPoliciesAutoApplied" && e.Reason == "Bayi indirimi");

        // Grup ve tanım sonradan değişse de teklif aynı kalır.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Policies}/{dealer.Id}",
            new SaveDiscountPolicyRequest("Bayi indirimi", Percent: 50m, CustomerGroup: "Distributor", Version: dealer.Version))).StatusCode);
        quote = await UpdatedAsync(client, quote, Echo(quote));
        Assert.Equal((900m, "Bayi"), (quote.NetTotal, Assert.Single(quote.DiscountPolicies!).CustomerGroup));

        // Kaldırılan politika sonraki kayıtlarda geri gelmez.
        quote = await UpdatedAsync(client, quote, Echo(quote) with { DiscountPolicyIds = [] });
        quote = await UpdatedAsync(client, quote, Echo(quote) with { Title = "Yeni başlık" });
        Assert.Null(quote.DiscountPolicies);
    }

    [Fact]
    public async Task An_explicit_selection_replaces_the_automatic_one_and_conflicting_candidates_keep_the_first_by_priority()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        await PolicyAsync(client, Auto("İkinci", "Bayi", 5m) with { Priority = 2, Stackable = false });
        DiscountPolicyDto first = await PolicyAsync(client, Auto("Birinci", "Bayi", 7m) with { Priority = 1, Stackable = false, ApprovalAbovePercent = 6m });

        QuoteDto quote = await QuoteAsync(client, s.DealerId);
        Assert.Equal(first.Id, Assert.Single(quote.DiscountPolicies!).PolicyId);
        await LineAsync(client, quote.Id, 1000m);
        var requirement = (await client.GetFromJsonAsync<QuoteApprovalRequirementDto>($"{Quotes}/{quote.Id}/approval-requirements"))!;
        Assert.True(requirement.Required);

        Assert.Null((await QuoteAsync(client, s.DealerId, [])).DiscountPolicies);
        Assert.Null((await QuoteAsync(client, s.PlainId)).DiscountPolicies);
    }

    [Fact]
    public async Task Invalid_groups_and_selections_of_another_group_are_rejected()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        await RejectedAsync(await client.PostAsJsonAsync(Policies, new SaveDiscountPolicyRequest("A", Percent: 1m, CustomerGroup: "hediye")), "customerGroup");
        await RejectedAsync(await client.PostAsJsonAsync(Policies, new SaveDiscountPolicyRequest("B", Percent: 1m, AutoApply: true)), "autoApply");

        DiscountPolicyDto corporate = await PolicyAsync(client, new SaveDiscountPolicyRequest("Kurumsal", Percent: 4m, CustomerGroup: "Kurumsal"));
        DiscountPolicyDto distributor = await PolicyAsync(client, new SaveDiscountPolicyRequest("Dağıtıcı", Percent: 4m, CustomerGroup: "Distributor"));
        DiscountPolicyDto general = await PolicyAsync(client, new SaveDiscountPolicyRequest("Genel", Percent: 2m));

        QuoteDto dealer = await QuoteAsync(client, s.DealerId);
        QuoteDto plain = await QuoteAsync(client, s.PlainId);
        foreach (QuoteDto quote in new[] { dealer, plain })
        {
            await RejectedAsync(await client.PutAsJsonAsync($"{Quotes}/{quote.Id}", Echo(quote) with { DiscountPolicyIds = [distributor.Id] }), "discountPolicyIds");
        }

        await RejectedAsync(await client.PostAsJsonAsync(Quotes,
            new SaveQuoteRequest("Teklif", s.DealerId, DiscountPolicyIds: [distributor.Id])), "discountPolicyIds");
        Assert.Equal(["Genel"], await OptionNamesAsync(client, plain.Id));
        Assert.Equal(["Genel"], (await client.GetFromJsonAsync<List<QuoteDiscountPolicyOptionDto>>(Options))!.Select(o => o.Name));

        // Kullanımdan kalkan grup: kayıtta duran korunur ve eşleşir, yeniden atanamaz.
        QuoteDto kept = await QuoteAsync(client, s.CorporateId);
        await RetireAsync(client, "Kurumsal");
        HttpResponseMessage saved = await client.PutAsJsonAsync($"{Policies}/{corporate.Id}",
            new SaveDiscountPolicyRequest("Kurumsal", Percent: 4m, CustomerGroup: "Kurumsal", Version: corporate.Version));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        await RejectedAsync(await client.PostAsJsonAsync(Policies, new SaveDiscountPolicyRequest("C", Percent: 1m, CustomerGroup: "Kurumsal")), "customerGroup");
        Assert.Equal(["Genel", "Kurumsal"], (await OptionNamesAsync(client, kept.Id)).Order());
        kept = await UpdatedAsync(client, kept, Echo(kept) with { DiscountPolicyIds = [corporate.Id, general.Id] });
        Assert.Equal(2, kept.DiscountPolicies!.Count);
    }

    [Fact]
    public async Task Changing_the_company_drops_foreign_group_policies_and_copies_follow_the_target_company()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto dealer = await PolicyAsync(client, Auto("Bayi indirimi", "Bayi", 10m));
        DiscountPolicyDto general = await PolicyAsync(client, new SaveDiscountPolicyRequest("Genel", Percent: 2m, Priority: 1));
        DiscountPolicyDto distributor = await PolicyAsync(client, Auto("Dağıtıcı", "Distributor", 12m) with { Priority = 2 });

        QuoteDto quote = await QuoteAsync(client, s.DealerId);
        quote = await UpdatedAsync(client, quote, Echo(quote) with { DiscountPolicyIds = [dealer.Id, general.Id] });
        await LineAsync(client, quote.Id, 1000m);
        quote = await GetAsync(client, quote.Id);

        // Çoğaltma firmanın güncel grubuna göre süzülür ve o grubun kendiliğinden politikaları eklenir.
        CompanyDto company = (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{s.DealerId}"))!;
        await SetGroupAsync(client, company, "Distributor");
        QuoteDto copy = await PostAsync<QuoteDto>(client, $"{Quotes}/{quote.Id}/duplicate", new { });
        Assert.Equal([general.Id, distributor.Id], (await GetAsync(client, copy.Id)).DiscountPolicies!.Select(p => p.PolicyId));
        await SetGroupAsync(client, (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{s.DealerId}"))!, "Bayi");

        // Eski listeyi geri gönderen istemci 422 almaz; yeni grubun politikası taslağa kendiliğinden eklenmez.
        quote = await UpdatedAsync(client, quote, Echo(quote) with { CompanyId = s.DistributorId, DiscountPolicyIds = [dealer.Id, general.Id] });
        Assert.Equal([general.Id], quote.DiscountPolicies!.Select(p => p.PolicyId));
        Assert.Equal(980m, quote.NetTotal);
        Assert.Contains(await HistoryAsync(client, quote.Id), e => e.Kind == "DiscountPoliciesDropped" && e.Reason == "Bayi indirimi");

        QuoteDto presented = await QuoteAsync(client, s.DealerId);
        await LineAsync(client, presented.Id, 100m);
        presented = await GetAsync(client, presented.Id);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync($"{Quotes}/{presented.Id}/present", new QuoteTransitionRequest(presented.Version))).StatusCode);
        QuoteDto revision = await PostAsync<QuoteDto>(client, $"{Quotes}/{presented.Id}/revise", new ReviseQuoteRequest("Güncelleme"));
        Assert.Equal(dealer.Id, Assert.Single((await GetAsync(client, revision.Id)).DiscountPolicies!).PolicyId);
    }

    [Fact]
    public async Task The_price_calculator_refuses_another_groups_policy_only_when_a_company_is_given()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        (Guid productId, _, _) = await LineVolumeDiscountTests.SetUpCatalogAsync(client);
        DiscountPolicyDto dealer = await PolicyAsync(client, new SaveDiscountPolicyRequest("Bayi", Percent: 10m, CustomerGroup: "Bayi"));

        foreach ((Guid? company, HttpStatusCode expected) in new (Guid?, HttpStatusCode)[]
        {
            (s.DealerId, HttpStatusCode.OK), (null, HttpStatusCode.OK),
            (s.DistributorId, HttpStatusCode.UnprocessableEntity), (s.PlainId, HttpStatusCode.UnprocessableEntity),
        })
        {
            HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/pricing/calculate",
                new PriceCalculationRequestDto(productId, 1m, "TRY", CompanyId: company, DiscountPolicyIds: [dealer.Id]));
            Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task Another_tenant_neither_receives_nor_sees_the_policies()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using HttpClient clientA = await LoginAsync(a.Admin);
        using HttpClient clientB = await LoginAsync(b.Admin);
        DiscountPolicyDto foreign = await PolicyAsync(clientA, Auto("A gizli politika", "Bayi", 10m));
        QuoteDto quoteA = await QuoteAsync(clientA, a.DealerId);

        QuoteDto quoteB = await QuoteAsync(clientB, b.DealerId);
        Assert.Null(quoteB.DiscountPolicies);
        Assert.Empty(await OptionNamesAsync(clientB, quoteB.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Options}&quoteId={quoteA.Id}")).StatusCode);
        HttpResponseMessage response = await clientB.PutAsJsonAsync($"{Quotes}/{quoteB.Id}", Echo(quoteB) with { DiscountPolicyIds = [foreign.Id] });
        Assert.DoesNotContain("A gizli politika", await response.Content.ReadAsStringAsync());
        await RejectedAsync(response, "discountPolicyIds");
    }

    [Fact]
    public async Task Automatic_policies_need_only_quote_write_and_groups_need_price_write()
    {
        var s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PolicyAsync(admin, Auto("Bayi indirimi", "Bayi", 10m) with { MaxTotalPercent = 30m, ApprovalAbovePercent = 20m });
        ModulixUser rep = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, ["crm.quotes.read", "crm.quotes.write", "crm.companies.read"], Scope.Own, rep);
        ModulixUser reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, ["crm.quotes.read", "crm.prices.read"], Scope.All, reader);
        using HttpClient repClient = await LoginAsync(rep);
        using HttpClient readerClient = await LoginAsync(reader);

        QuoteDto own = await QuoteAsync(repClient, s.DealerId);
        Assert.Single(own.DiscountPolicies!);
        HttpResponseMessage options = await repClient.GetAsync($"{Options}&quoteId={own.Id}");
        string body = await options.Content.ReadAsStringAsync();
        Assert.True(options.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains("Bayi indirimi", body);
        Assert.DoesNotContain("approvalAbovePercent", body);
        Assert.DoesNotContain("maxTotalPercent", body);

        QuoteDto others = await QuoteAsync(admin, s.DealerId);
        Assert.Equal(HttpStatusCode.NotFound, (await repClient.GetAsync($"{Options}&quoteId={others.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.GetAsync($"{Options}&quoteId={own.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Policies, Auto("Yetkisiz", "Bayi", 1m))).StatusCode);
    }

    [Fact]
    public async Task A_company_change_without_a_selection_recalculates_totals_and_invalidates_the_internal_approval()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        await PolicyAsync(client, Auto("Bayi indirimi", "Bayi", 10m) with { ApprovalAbovePercent = 5m });
        QuoteDto quote = await QuoteAsync(client, s.DealerId);
        await LineAsync(client, quote.Id, 1000m);
        quote = await GetAsync(client, quote.Id);
        HttpResponseMessage submit = await client.PostAsJsonAsync($"{Quotes}/{quote.Id}/submit-for-approval", new QuoteTransitionRequest(quote.Version));
        Assert.True(submit.StatusCode == HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        quote = await GetAsync(client, quote.Id);
        Assert.Equal(("Pending", 900m), (quote.ApprovalStatus, quote.NetTotal));

        quote = await UpdatedAsync(client, quote, Echo(quote) with { CompanyId = s.DistributorId });

        Assert.Null(quote.DiscountPolicies);
        Assert.Equal(("NotRequired", 1000m, 0m), (quote.ApprovalStatus, quote.NetTotal, quote.PolicyDiscountTotal));
        List<QuoteHistoryDto> events = await HistoryAsync(client, quote.Id);
        Assert.Contains(events, e => e.Kind == "DiscountPoliciesDropped" && e.Reason == "Bayi indirimi");
        Assert.Contains(events, e => e.Kind == "ApprovalInvalidated");
    }

    [Fact]
    public async Task A_revision_opened_for_another_company_through_the_record_endpoint_drops_foreign_group_policies()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        await PolicyAsync(client, Auto("Bayi indirimi", "Bayi", 10m));
        DiscountPolicyDto general = await PolicyAsync(client, new SaveDiscountPolicyRequest("Genel", Percent: 2m, Priority: 1));
        await PolicyAsync(client, Auto("Dağıtıcı", "Distributor", 12m));
        QuoteDto source = await QuoteAsync(client, s.DealerId);
        source = await UpdatedAsync(client, source, Echo(source) with { DiscountPolicyIds = [.. source.DiscountPolicies!.Select(p => p.PolicyId), general.Id] });
        await LineAsync(client, source.Id, 1000m);
        source = await GetAsync(client, source.Id);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync($"{Quotes}/{source.Id}/present", new QuoteTransitionRequest(source.Version))).StatusCode);

        QuoteDto revision = await RecordQuoteAsync(client, new JsonObject
        {
            ["title"] = "Revizyon", ["companyId"] = s.DistributorId.ToString(), ["revisionOfId"] = source.Id.ToString(),
        });

        Assert.Equal((2, s.DistributorId), (revision.RevisionNo, revision.CompanyId));
        Assert.Equal([general.Id], revision.DiscountPolicies!.Select(p => p.PolicyId));
        Assert.Equal(980m, revision.NetTotal);
        Assert.Contains(await HistoryAsync(client, revision.Id), e => e.Kind == "DiscountPoliciesDropped" && e.Reason == "Bayi indirimi");
        Assert.Equal(2, (await GetAsync(client, source.Id)).DiscountPolicies!.Count);
    }

    [Fact]
    public async Task A_duplicate_joins_the_source_selection_with_the_automatic_candidates_unless_a_selection_is_sent()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto dealer = await PolicyAsync(client, Auto("Bayi indirimi", "Bayi", 10m) with { Priority = 2 });
        DiscountPolicyDto general = await PolicyAsync(client, new SaveDiscountPolicyRequest("Genel", Percent: 2m, Priority: 1));
        QuoteDto source = await QuoteAsync(client, s.DealerId);
        source = await UpdatedAsync(client, source, Echo(source) with { DiscountPolicyIds = [general.Id] });

        QuoteDto copy = await PostAsync<QuoteDto>(client, $"{Quotes}/{source.Id}/duplicate", new { });
        Assert.Equal([(general.Id, false), (dealer.Id, true)],
            (await GetAsync(client, copy.Id)).DiscountPolicies!.Select(p => (p.PolicyId, p.AutoApplied)));

        QuoteDto explicitCopy = await RecordQuoteAsync(client, new JsonObject
        {
            ["title"] = "Kopya", ["companyId"] = s.DealerId.ToString(), ["duplicateOfId"] = source.Id.ToString(),
            ["discountPolicyIds"] = new JsonArray(),
        });
        Assert.Null(explicitCopy.DiscountPolicies);

        // Firmanın grubu sonradan değişse de mevcut teklif kaydedilince aynı kalır.
        CompanyDto company = (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{s.DealerId}"))!;
        await SetGroupAsync(client, company, "Distributor");
        QuoteDto saved = await UpdatedAsync(client, copy, Echo(await GetAsync(client, copy.Id)) with { Title = "Yeni başlık" });
        Assert.Equal([general.Id, dealer.Id], saved.DiscountPolicies!.Select(p => p.PolicyId));
    }

    [Fact]
    public async Task Policy_group_changes_are_audited_and_users_without_write_cannot_add_policies()
    {
        var s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        DiscountPolicyDto policy = await PolicyAsync(admin, new SaveDiscountPolicyRequest("Denetlenen", Percent: 5m));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Policies}/{policy.Id}",
            new SaveDiscountPolicyRequest("Denetlenen", Percent: 5m, CustomerGroup: "Bayi", AutoApply: true, Version: policy.Version))).StatusCode);
        string audit = await admin.GetStringAsync($"/api/records/crm.discount-policy/{policy.Id}/history");
        Assert.Contains("customerGroup", audit);
        Assert.Contains("autoApply", audit);

        ModulixUser rep = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, ["crm.quotes.read", "crm.quotes.write", "crm.companies.read"], Scope.Own, rep);
        ModulixUser reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, ["crm.quotes.read", "crm.companies.read"], Scope.All, reader);
        using HttpClient repClient = await LoginAsync(rep);
        using HttpClient readerClient = await LoginAsync(reader);

        Assert.Equal(HttpStatusCode.Forbidden, (await repClient.PostAsJsonAsync(Policies, Auto("Yetkisiz", "Bayi", 1m))).StatusCode);
        QuoteDto quote = await QuoteAsync(admin, s.PlainId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readerClient.PutAsJsonAsync($"{Quotes}/{quote.Id}", Echo(quote) with { DiscountPolicyIds = [policy.Id] })).StatusCode);
    }

    private static async Task<QuoteDto> RecordQuoteAsync(HttpClient client, JsonObject values)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/records/crm.quote", new RecordWriteRequest(values));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {body}");
        return await GetAsync(client, JsonNode.Parse(body)!["id"]!.GetValue<Guid>());
    }

    private static async Task SetGroupAsync(HttpClient client, CompanyDto company, string group)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync($"{Companies}/{company.Id}",
            new SaveCompanyRequest(company.Name, CustomerGroup: group, Version: company.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static SaveDiscountPolicyRequest Auto(string name, string group, decimal percent) =>
        new(name, Percent: percent, CustomerGroup: group, AutoApply: true);

    private static async Task RetireAsync(HttpClient client, string key)
    {
        var list = (await client.GetFromJsonAsync<List<ChoiceListDto>>("/api/customization/lists"))!.Single(l => l.Key == CrmLists.CustomerGroup);
        HttpResponseMessage saved = await client.PutAsJsonAsync($"/api/customization/lists/{CrmLists.CustomerGroup}", new SaveChoiceListRequest(
            [.. list.Values.Select(v => new SaveChoiceValue(v.Key, v.Label, v.Category, v.Key != key))]));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    private static async Task<IEnumerable<string>> OptionNamesAsync(HttpClient client, Guid quoteId) =>
        (await client.GetFromJsonAsync<List<QuoteDiscountPolicyOptionDto>>($"{Options}&quoteId={quoteId}"))!.Select(o => o.Name).ToList();

    private static async Task<List<QuoteHistoryDto>> HistoryAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<List<QuoteHistoryDto>>($"{Quotes}/{id}/history"))!;

    private static SaveQuoteRequest Echo(QuoteDto q) => new(
        q.Title, q.CompanyId, q.Description, q.ContactId, q.OpportunityId, q.PriceListId, q.OwnerId, q.IssueDate, q.ValidUntil, q.Currency,
        q.ReportingCurrency, q.ExchangeRate, q.ExchangeRateDate, q.PriceIncludesTax, q.DocumentDiscountKind, q.DocumentDiscountValue, q.PaymentTerms,
        q.DeliveryTerms, q.CommercialTerms, q.InternalNotes, q.Version);

    private static async Task RejectedAsync(HttpResponseMessage response, string field)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {body}");
        Assert.Contains(field, body);
    }

    private static async Task<QuoteDto> UpdatedAsync(HttpClient client, QuoteDto quote, SaveQuoteRequest request)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync($"{Quotes}/{quote.Id}", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await GetAsync(client, quote.Id);
    }

    private static Task<DiscountPolicyDto> PolicyAsync(HttpClient client, SaveDiscountPolicyRequest request) =>
        PostAsync<DiscountPolicyDto>(client, Policies, request);

    private static async Task<QuoteDto> QuoteAsync(HttpClient client, Guid companyId, IReadOnlyList<Guid>? policyIds = null)
    {
        QuoteDto created = await PostAsync<QuoteDto>(client, Quotes,
            new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30), DiscountPolicyIds: policyIds));
        return await GetAsync(client, created.Id);
    }

    private static Task<QuoteLineDto> LineAsync(HttpClient client, Guid quoteId, decimal price) =>
        PostAsync<QuoteLineDto>(client, Lines, new SaveQuoteLineRequest(quoteId, "Kalem", "Free", UnitPrice: price, TaxRatePercent: 0m));

    private static async Task<QuoteDto> GetAsync(HttpClient client, Guid id) => (await client.GetFromJsonAsync<QuoteDto>($"{Quotes}/{id}"))!;

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Modulix.Core.Platform.Tenant Tenant, ModulixUser Admin, Guid DealerId, Guid DistributorId, Guid CorporateId, Guid PlainId)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using HttpClient client = await LoginAsync(admin);

        async Task<Guid> CompanyAsync(string name, string? group) =>
            (await PostAsync<CompanyDto>(client, Companies, new SaveCompanyRequest(name, CustomerGroup: group))).Id;

        return (tenant, admin, await CompanyAsync("Bayi A.Ş.", "Bayi"), await CompanyAsync("Dağıtım A.Ş.", "Distributor"),
            await CompanyAsync("Holding A.Ş.", "Kurumsal"), await CompanyAsync("Grupsuz A.Ş.", null));
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
