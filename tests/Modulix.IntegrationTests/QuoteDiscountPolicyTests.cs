using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>Teklif başlığında seçilen indirim politikaları: hesap, kopyalama, doğrulama, tenant izolasyonu ve yetki.</summary>
public class QuoteDiscountPolicyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Quotes = "/api/crm/quotes";
    private const string Lines = "/api/crm/quote-lines";
    private const string Policies = "/api/crm/discount-policies";

    [Fact]
    public async Task Percent_and_amount_policies_are_applied_in_order_and_kept_until_removed()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto percent = await PolicyAsync(client, new SaveDiscountPolicyRequest("Kampanya", Percent: 10m));
        DiscountPolicyDto amount = await PolicyAsync(client, new SaveDiscountPolicyRequest("Hediye", Amount: 750m, Currency: "TRY"));
        QuoteDto quote = await NewQuoteAsync(client, s.CompanyId, new SaveQuoteRequest(
            "Teklif", s.CompanyId, DocumentDiscountKind: "Percent", DocumentDiscountValue: 10m, DiscountPolicyIds: [percent.Id, amount.Id, percent.Id]));
        await LineAsync(client, quote.Id, 6000m, tax: 20m);
        await LineAsync(client, quote.Id, 4000m, tax: 10m);

        quote = await GetAsync(client, quote.Id);
        Assert.Equal(2, quote.DiscountPolicies!.Count);
        Assert.Equal((10000m, 2575m, 7425m, 1750m), (quote.ListTotal, quote.DiscountTotal, quote.NetTotal, quote.PolicyDiscountTotal));
        Assert.False(quote.PolicyCapApplied);
        Assert.Equal(0m, quote.PolicyAmountShortfall);
        List<QuoteLineDto> lines = await LinesAsync(client, quote.Id);
        Assert.Equal([1050m, 700m], lines.Select(l => l.PolicyDiscount));
        Assert.Equal((quote.NetTotal, quote.TaxTotal), (lines.Sum(l => l.Net), lines.Sum(l => l.Tax)));

        // Tanım sonradan değişse de teklifteki kopya aynen kalır.
        HttpResponseMessage change = await client.PutAsJsonAsync($"{Policies}/{percent.Id}",
            new SaveDiscountPolicyRequest("Yeni ad", Percent: 50m, IsActive: false, Version: percent.Version));
        Assert.True(change.StatusCode == HttpStatusCode.OK, await change.Content.ReadAsStringAsync());
        // Alan gönderilmezse seçim korunur; kopyadaki pasif politika yeniden doğrulanmaz.
        quote = await UpdatedAsync(client, quote, Echo(quote));
        Assert.Equal(2, quote.DiscountPolicies!.Count);
        quote = await UpdatedAsync(client, quote, Echo(quote) with { DiscountPolicyIds = [percent.Id, amount.Id] });
        Assert.Equal((7425m, 10m), (quote.NetTotal, quote.DiscountPolicies!.Single(p => p.PolicyId == percent.Id).Percent!.Value));
        Assert.Contains(quote.DiscountPolicies!, p => p.Name == "Kampanya");

        quote = await UpdatedAsync(client, quote, Echo(quote) with { DiscountPolicyIds = [] });
        Assert.Null(quote.DiscountPolicies);
        Assert.Equal((9000m, 1000m, 0m), (quote.NetTotal, quote.DiscountTotal, quote.PolicyDiscountTotal));
        Assert.All(await LinesAsync(client, quote.Id), l => Assert.Equal(0m, l.PolicyDiscount));
    }

    [Fact]
    public async Task Volume_policy_and_manual_discounts_stack_and_the_maximum_percent_limits_only_the_policies()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        (Guid productId, _, Guid companyId) = await LineVolumeDiscountTests.SetUpCatalogAsync(client);
        DiscountPolicyDto ten = await PolicyAsync(client, new SaveDiscountPolicyRequest("On", Percent: 10m));
        QuoteDto quote = await NewQuoteAsync(client, companyId, new SaveQuoteRequest("Teklif", companyId, DiscountPolicyIds: [ten.Id]));

        // 100 adet x 10 = 1000; hacim %12 -> 880; politika %10 -> 792; elle %10 -> 712,80.
        QuoteLineDto line = await PostAsync<QuoteLineDto>(client, Lines,
            new SaveQuoteLineRequest(quote.Id, ProductId: productId, Quantity: 100m, DiscountKind: "Percent", DiscountValue: 10m));
        Assert.Equal((120m, 88m, 712.8m), (line.VolumeDiscount, line.PolicyDiscount, line.Net));

        DiscountPolicyDto capped = await PolicyAsync(client, new SaveDiscountPolicyRequest("Sınırlı", Percent: 10m, Priority: 1, MaxTotalPercent: 15m));
        quote = await UpdatedAsync(client, quote, Echo(await GetAsync(client, quote.Id)) with { DiscountPolicyIds = [ten.Id, capped.Id] });
        Assert.True(quote.PolicyCapApplied);
        Assert.Equal((132m, 673.2m), (quote.PolicyDiscountTotal, quote.NetTotal));
    }

    [Fact]
    public async Task An_amount_policy_waits_for_one_time_lines_and_surcharges_use_the_base_after_the_percent_policy()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        await PostAsync<SurchargeRuleDto>(client, "/api/crm/surcharge-rules",
            new SaveSurchargeRuleRequest("Yakıt", "Percent", "TRY", Percent: 10m, BaseKey: "quote.subtotal", TaxRatePercent: 0m));
        DiscountPolicyDto percent = await PolicyAsync(client, new SaveDiscountPolicyRequest("On", Percent: 10m));
        DiscountPolicyDto amount = await PolicyAsync(client, new SaveDiscountPolicyRequest("Elli", Amount: 50m, Currency: "TRY"));
        QuoteDto quote = await NewQuoteAsync(client, s.CompanyId,
            new SaveQuoteRequest("Teklif", s.CompanyId, DiscountPolicyIds: [percent.Id, amount.Id]));
        Assert.Equal((50m, 0m), (quote.PolicyAmountShortfall, quote.PolicyDiscountTotal));

        await LineAsync(client, quote.Id, 1000m, period: "Monthly");
        quote = await GetAsync(client, quote.Id);
        Assert.Equal(50m, quote.PolicyAmountShortfall);

        await LineAsync(client, quote.Id, 200m, kind: "Expense");
        await LineAsync(client, quote.Id, 1000m);
        quote = await GetAsync(client, quote.Id);
        Assert.Equal(0m, quote.PolicyAmountShortfall);
        List<QuoteLineDto> lines = await LinesAsync(client, quote.Id);
        // Ek ücret tabanı: 900 (aylık) + 200 (masraf) + 900; tutarlı politika tabana girmez.
        QuoteLineDto surcharge = lines.Single(l => l.SourceRuleId is not null);
        Assert.Equal((200m, 0m), (surcharge.Net, surcharge.PolicyDiscount));
        Assert.Equal(0m, lines.Single(l => l.Kind == "Expense").PolicyDiscount);
        Assert.Equal(250m, quote.PolicyDiscountTotal);
    }

    [Fact]
    public async Task Invalid_selections_are_rejected()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        DiscountPolicyDto plain = await PolicyAsync(client, new SaveDiscountPolicyRequest("Düz", Percent: 5m));
        DiscountPolicyDto exclusive = await PolicyAsync(client, new SaveDiscountPolicyRequest("Tek başına", Percent: 5m, Stackable: false));
        DiscountPolicyDto passive = await PolicyAsync(client, new SaveDiscountPolicyRequest("Pasif", Percent: 5m, IsActive: false));
        DiscountPolicyDto expired = await PolicyAsync(client, new SaveDiscountPolicyRequest("Dolmuş", Percent: 5m, ValidTo: today.AddDays(-1)));
        DiscountPolicyDto future = await PolicyAsync(client, new SaveDiscountPolicyRequest("İleri", Percent: 5m, ValidFrom: today.AddDays(2)));
        DiscountPolicyDto euro = await PolicyAsync(client, new SaveDiscountPolicyRequest("Avro", Amount: 5m, Currency: "EUR"));
        QuoteDto quote = await NewQuoteAsync(client, s.CompanyId, new SaveQuoteRequest("Teklif", s.CompanyId));

        List<Guid>[] invalid =
        [
            [plain.Id, exclusive.Id], [passive.Id], [expired.Id], [future.Id], [euro.Id], [Guid.NewGuid()],
            [.. Enumerable.Range(0, 11).Select(_ => Guid.NewGuid())],
        ];
        foreach (List<Guid> ids in invalid)
        {
            await RejectedAsync(client, quote.Id, Echo(quote) with { DiscountPolicyIds = ids }, "discountPolicyIds");
        }

        HttpResponseMessage broken = await client.PutAsJsonAsync($"{Quotes}/{quote.Id}",
            new { title = quote.Title, companyId = s.CompanyId, discountPolicyIds = new[] { "bozuk" }, version = quote.Version });
        // Bozuk kimlik tipli uçta istek gövdesi çözülürken reddedilir.
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);

        // Tutarlı politika seçiliyken para birimi değişmez; aynı istekte kaldırılırsa değişir.
        DiscountPolicyDto lira = await PolicyAsync(client, new SaveDiscountPolicyRequest("Lira", Amount: 5m, Currency: "TRY"));
        quote = await UpdatedAsync(client, quote, Echo(quote) with { DiscountPolicyIds = [lira.Id] });
        await RejectedAsync(client, quote.Id, Echo(quote) with { Currency = "EUR" }, "discountPolicyIds");
        quote = await UpdatedAsync(client, quote, Echo(quote) with { Currency = "EUR", DiscountPolicyIds = [] });
        Assert.Null(quote.DiscountPolicies);
    }

    [Fact]
    public async Task Changes_invalidate_the_approval_are_logged_and_are_locked_after_presentation()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto policy = await PolicyAsync(client,
            new SaveDiscountPolicyRequest("Denetlenen", Percent: 10m, MaxTotalPercent: 40m, ApprovalAbovePercent: 33m));
        QuoteDto quote = await NewQuoteAsync(client, s.CompanyId, new SaveQuoteRequest("Teklif", s.CompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        // Gövdedeki oran ve tutar yok sayılır.
        await LineAsync(client, quote.Id, 100m);
        quote = await GetAsync(client, quote.Id);
        HttpResponseMessage submit = await client.PostAsJsonAsync($"{Quotes}/{quote.Id}/submit-for-approval", new QuoteTransitionRequest(quote.Version));
        Assert.True(submit.StatusCode == HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        quote = await GetAsync(client, quote.Id);
        Assert.Equal("Pending", quote.ApprovalStatus);

        HttpResponseMessage forged = await client.PutAsJsonAsync($"{Quotes}/{quote.Id}", new
        {
            title = quote.Title, companyId = s.CompanyId, validUntil = quote.ValidUntil, discountPolicyIds = new[] { policy.Id },
            discountPolicies = new[] { new { policyId = policy.Id, percent = 99 } }, policyDiscountTotal = 99, version = quote.Version,
        });
        Assert.True(forged.StatusCode == HttpStatusCode.OK, await forged.Content.ReadAsStringAsync());
        string body = await forged.Content.ReadAsStringAsync();
        Assert.DoesNotContain("approvalAbovePercent", body);
        Assert.DoesNotContain("maxTotalPercent", body);
        quote = await GetAsync(client, quote.Id);
        Assert.Equal(("NotRequired", 10m, 90m), (quote.ApprovalStatus, quote.PolicyDiscountTotal, quote.NetTotal));

        var events = (await client.GetFromJsonAsync<List<QuoteHistoryDto>>($"{Quotes}/{quote.Id}/history"))!;
        Assert.Contains(events, e => e.Kind == "DiscountPoliciesChanged" && e.Reason == "Denetlenen");
        Assert.Contains(events, e => e.Kind == "ApprovalInvalidated");
        string audit = await client.GetStringAsync($"/api/records/crm.quote/{quote.Id}/history");
        Assert.Contains("discountPolicies", audit);
        Assert.DoesNotContain("approvalAbovePercent", audit);
        Assert.DoesNotContain("maxTotalPercent", audit);

        HttpResponseMessage present = await client.PostAsJsonAsync($"{Quotes}/{quote.Id}/present", new QuoteTransitionRequest(quote.Version));
        Assert.True(present.StatusCode == HttpStatusCode.OK, await present.Content.ReadAsStringAsync());
        quote = await GetAsync(client, quote.Id);
        await RejectedAsync(client, quote.Id, Echo(quote) with { DiscountPolicyIds = [] }, "status");
    }

    [Fact]
    public async Task Another_tenants_policy_is_not_found_and_its_quote_cannot_be_written()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using HttpClient clientA = await LoginAsync(a.Admin);
        using HttpClient clientB = await LoginAsync(b.Admin);
        DiscountPolicyDto foreign = await PolicyAsync(clientB, new SaveDiscountPolicyRequest("B gizli politika", Percent: 10m));
        QuoteDto quote = await NewQuoteAsync(clientA, a.CompanyId, new SaveQuoteRequest("Teklif", a.CompanyId));

        HttpResponseMessage response = await clientA.PutAsJsonAsync($"{Quotes}/{quote.Id}", Echo(quote) with { DiscountPolicyIds = [foreign.Id] });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.DoesNotContain("B gizli politika", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound,
            (await clientB.PutAsJsonAsync($"{Quotes}/{quote.Id}", Echo(quote) with { DiscountPolicyIds = [foreign.Id] })).StatusCode);
    }

    [Fact]
    public async Task Selecting_needs_only_quote_write_within_scope_and_a_writable_license()
    {
        var s = await SetUpAsync();
        ModulixUser rep = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, ["crm.quotes.read", "crm.quotes.write", "crm.companies.read"], Scope.Own, rep);
        ModulixUser reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, ["crm.quotes.read", "crm.companies.read"], Scope.All, reader);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient repClient = await LoginAsync(rep);
        using HttpClient readerClient = await LoginAsync(reader);
        DiscountPolicyDto policy = await PolicyAsync(admin, new SaveDiscountPolicyRequest("On", Percent: 10m));

        QuoteDto own = await NewQuoteAsync(repClient, s.CompanyId, new SaveQuoteRequest("Teklif", s.CompanyId, DiscountPolicyIds: [policy.Id]));
        Assert.Single(own.DiscountPolicies!);

        QuoteDto others = await NewQuoteAsync(admin, s.CompanyId, new SaveQuoteRequest("Başkasının", s.CompanyId));
        Assert.Equal(HttpStatusCode.NotFound,
            (await repClient.PutAsJsonAsync($"{Quotes}/{others.Id}", Echo(others) with { DiscountPolicyIds = [policy.Id] })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readerClient.PutAsJsonAsync($"{Quotes}/{own.Id}", Echo(own) with { DiscountPolicyIds = [] })).StatusCode);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, "crm", DateTimeOffset.UtcNow.AddDays(-200));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await admin.PutAsJsonAsync($"{Quotes}/{own.Id}", Echo(own) with { DiscountPolicyIds = [] })).StatusCode);
    }

    [Fact]
    public async Task The_policy_approval_threshold_must_be_exceeded_and_a_named_rule_takes_over()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto equal = await PolicyAsync(client, new SaveDiscountPolicyRequest("Eşit", Percent: 10m, ApprovalAbovePercent: 10m));
        DiscountPolicyDto above = await PolicyAsync(client, new SaveDiscountPolicyRequest("Aşan", Percent: 10m, ApprovalAbovePercent: 9m));

        QuoteDto exact = await QuoteWithLineAsync(client, s.CompanyId, equal.Id);
        QuoteApprovalRequirementDto requirement = await RequirementAsync(client, exact.Id);
        Assert.False(requirement.Required);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, exact.Id, "present")).StatusCode);

        QuoteDto over = await QuoteWithLineAsync(client, s.CompanyId, above.Id);
        requirement = await RequirementAsync(client, over.Id);
        Assert.True(requirement.Required);
        Assert.Contains("Aşan", requirement.ThresholdReason);
        Assert.DoesNotContain("%9", requirement.ThresholdReason);
        Assert.Empty(requirement.Matches);
        Assert.Equal(HttpStatusCode.Conflict, (await TransitionAsync(client, over.Id, "present")).StatusCode);

        // Adlı kural eşleşirse adımlar yalnız ondan gelir.
        await PostAsync<QuoteApprovalRuleDto>(client, "/api/crm/quote-approval-rules",
            new SaveQuoteApprovalRuleRequest("Müdür onayı", MinDiscountPercent: 1m, ApproverId: s.Admin.Id));
        requirement = await RequirementAsync(client, over.Id);
        Assert.Equal("Müdür onayı", Assert.Single(requirement.Matches).Name);
        Assert.Single(requirement.Steps);
    }

    [Fact]
    public async Task A_revision_keeps_the_copies_and_a_duplicate_selects_again_from_current_definitions()
    {
        var s = await SetUpAsync();
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto kept = await PolicyAsync(client, new SaveDiscountPolicyRequest("Kalıcı", Percent: 10m));
        DiscountPolicyDto closed = await PolicyAsync(client, new SaveDiscountPolicyRequest("Kapanacak", Percent: 5m, Priority: 1));
        QuoteDto source = await QuoteWithLineAsync(client, s.CompanyId, kept.Id, closed.Id);
        Assert.Equal(855m, source.NetTotal);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, source.Id, "present")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Policies}/{kept.Id}",
            new SaveDiscountPolicyRequest("Kalıcı", Percent: 20m, Version: kept.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Policies}/{closed.Id}",
            new SaveDiscountPolicyRequest("Kapanacak", Percent: 5m, Priority: 1, IsActive: false, Version: closed.Version))).StatusCode);

        QuoteDto revision = await PostAsync<QuoteDto>(client, $"{Quotes}/{source.Id}/revise", new ReviseQuoteRequest("Güncelleme"));
        revision = await GetAsync(client, revision.Id);
        Assert.Equal((855m, 145m, 2), (revision.NetTotal, revision.PolicyDiscountTotal, revision.DiscountPolicies!.Count));

        QuoteDto copy = await PostAsync<QuoteDto>(client, $"{Quotes}/{source.Id}/duplicate", new { });
        copy = await GetAsync(client, copy.Id);
        QuoteDiscountPolicyDto only = Assert.Single(copy.DiscountPolicies!);
        Assert.Equal((kept.Id, 20m, 800m), (only.PolicyId, only.Percent!.Value, copy.NetTotal));

        revision = await UpdatedAsync(client, revision, Echo(revision) with { DiscountPolicyIds = [] });
        var comparison = (await client.GetFromJsonAsync<QuoteComparisonDto>($"{Quotes}/{revision.Id}/compare?with={source.Id}"))!;
        Assert.Contains(comparison.Header, h => h.Field == "discountPolicies" && h.Before == "Kalıcı, Kapanacak" && h.After is null);
        Assert.Contains(comparison.Totals, t => t.Field == "policyDiscountTotal" && t.Before == "145,00" && t.After == "0,00");
        Assert.Contains(comparison.Lines.Single().Fields, f => f.Field == "policyDiscount" && f.After is null);
    }

    [Fact]
    public async Task The_customer_sees_only_the_amount_and_the_order_takes_the_same_totals()
    {
        var s = await SetUpAsync();
        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: true);
        using HttpClient client = await LoginAsync(s.Admin);
        DiscountPolicyDto policy = await PolicyAsync(client, new SaveDiscountPolicyRequest("GIZLI-POLITIKA", Percent: 10m));
        QuoteDto quote = await QuoteWithLineAsync(client, s.CompanyId, policy.Id);
        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, quote.Id, "present")).StatusCode);

        HttpResponseMessage link = await client.PostAsJsonAsync($"{Quotes}/{quote.Id}/share-links", new CreateQuoteShareLinkRequest());
        Assert.True(link.IsSuccessStatusCode, await link.Content.ReadAsStringAsync());
        string token = (await link.Content.ReadFromJsonAsync<QuoteShareLinkCreatedDto>())!.Token;
        using HttpClient anonymous = factory.CreateClient();
        HttpResponseMessage view = await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Tenant.Slug}/view", new PublicQuoteTokenRequest(token));
        string raw = await view.Content.ReadAsStringAsync();
        Assert.DoesNotContain("GIZLI-POLITIKA", raw);
        PublicQuoteContent content = (await view.Content.ReadFromJsonAsync<PublicQuoteView>())!.Content!;
        Assert.Equal((100m, 100m, 900m), (content.PolicyDiscount, content.DiscountTotal, content.NetTotal));

        Assert.Equal(HttpStatusCode.OK, (await TransitionAsync(client, quote.Id, "record-accepted")).StatusCode);
        var order = await PostAsync<OrderDto>(client, $"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
        Assert.Equal((900m, 900m), (order.NetTotal, order.GrossTotal));
    }

    [Fact]
    public async Task The_option_list_shows_only_selectable_policies_of_the_tenant_to_quote_writers()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using HttpClient client = await LoginAsync(a.Admin);
        using HttpClient other = await LoginAsync(b.Admin);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Yüzde", Percent: 5m, MaxTotalPercent: 30m, ApprovalAbovePercent: 20m));
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Lira", Amount: 5m, Currency: "TRY", Priority: 1));
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Avro", Amount: 5m, Currency: "EUR"));
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Pasif", Percent: 5m, IsActive: false));
        await PolicyAsync(client, new SaveDiscountPolicyRequest("Dolmuş", Percent: 5m, ValidTo: today.AddDays(-1)));
        await PolicyAsync(other, new SaveDiscountPolicyRequest("B politikası", Percent: 5m));
        ModulixUser rep = await factory.CreateUserAsync(a.Tenant);
        await factory.CreateRoleAsync(a.Tenant.Id, ["crm.quotes.read", "crm.quotes.write"], Scope.Own, rep);
        ModulixUser reader = await factory.CreateUserAsync(a.Tenant);
        await factory.CreateRoleAsync(a.Tenant.Id, ["crm.quotes.read"], Scope.All, reader);
        using HttpClient repClient = await LoginAsync(rep);
        using HttpClient readerClient = await LoginAsync(reader);
        const string url = $"{Quotes}/discount-policy-options?currency=try";

        HttpResponseMessage response = await repClient.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.DoesNotContain("approvalAbovePercent", body);
        Assert.DoesNotContain("maxTotalPercent", body);
        var options = (await response.Content.ReadFromJsonAsync<List<QuoteDiscountPolicyOptionDto>>())!;
        Assert.Equal(["Yüzde", "Lira"], options.Select(o => o.Name));
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.GetAsync(url)).StatusCode);
    }

    private static async Task<QuoteDto> QuoteWithLineAsync(HttpClient client, Guid companyId, params Guid[] policyIds)
    {
        QuoteDto quote = await NewQuoteAsync(client, companyId,
            new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30), DiscountPolicyIds: policyIds));
        await LineAsync(client, quote.Id, 1000m);
        return await GetAsync(client, quote.Id);
    }

    private static async Task<QuoteApprovalRequirementDto> RequirementAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<QuoteApprovalRequirementDto>($"{Quotes}/{id}/approval-requirements"))!;

    private static async Task<HttpResponseMessage> TransitionAsync(HttpClient client, Guid id, string action) =>
        await client.PostAsJsonAsync($"{Quotes}/{id}/{action}", new QuoteTransitionRequest((await GetAsync(client, id)).Version));

    private static SaveQuoteRequest Echo(QuoteDto q) => new(
        q.Title, q.CompanyId, q.Description, q.ContactId, q.OpportunityId, q.PriceListId, q.OwnerId, q.IssueDate, q.ValidUntil, q.Currency,
        q.ReportingCurrency, q.ExchangeRate, q.ExchangeRateDate, q.PriceIncludesTax, q.DocumentDiscountKind, q.DocumentDiscountValue, q.PaymentTerms,
        q.DeliveryTerms, q.CommercialTerms, q.InternalNotes, q.Version);

    private static async Task RejectedAsync(HttpClient client, Guid id, SaveQuoteRequest request, string field)
    {
        HttpResponseMessage response = await client.PutAsJsonAsync($"{Quotes}/{id}", request);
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

    private static Task<QuoteDto> NewQuoteAsync(HttpClient client, Guid companyId, SaveQuoteRequest request) =>
        PostAsync<QuoteDto>(client, Quotes, request with { CompanyId = companyId });

    private static Task<QuoteLineDto> LineAsync(
        HttpClient client, Guid quoteId, decimal price, decimal tax = 0m, string kind = "Free", string? period = null) =>
        PostAsync<QuoteLineDto>(client, Lines,
            new SaveQuoteLineRequest(quoteId, "Kalem", kind, UnitPrice: price, TaxRatePercent: tax, RecurringPeriod: period));

    private static async Task<QuoteDto> GetAsync(HttpClient client, Guid id) => (await client.GetFromJsonAsync<QuoteDto>($"{Quotes}/{id}"))!;

    private static async Task<List<QuoteLineDto>> LinesAsync(HttpClient client, Guid quoteId) =>
        (await client.GetFromJsonAsync<CrmPage<QuoteLineDto>>($"{Lines}?quoteId={quoteId}"))!.Items.OrderBy(l => l.Position).ToList();

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Modulix.Core.Platform.Tenant Tenant, ModulixUser Admin, Guid CompanyId)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using HttpClient client = await LoginAsync(admin);
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Politika {Guid.NewGuid():N}"[..16]));
        return (tenant, admin, company.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
