using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Templates;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0066 dilim d2: teklif e-postasını şablonla gönderme. Mailpit gerekmez: kuyruk satırı veritabanından okunur.</summary>
public sealed partial class EmailTemplateUseTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates";

    private sealed record Setup(Guid TenantId, Guid CompanyId, string Slug, HttpClient Admin);

    [Fact]
    public async Task A_filled_and_edited_template_is_sent_with_the_chosen_signature_and_a_working_link()
    {
        Setup s = await SetUpAsync();
        await ReadAsync<SignatureDto>(await s.Admin.PutAsJsonAsync($"{Api}/signatures/organization",
            new SaveSignatureRequest(null, "<p>IMZA-ISARETI</p>")), HttpStatusCode.OK);
        SignatureDto organization = (await s.Admin.GetFromJsonAsync<SignatureDto>($"{Api}/signatures/organization"))!;
        TemplateDto template = await CreateTemplateAsync(s.Admin, "Teklif", CrmModule.Entities.Quote,
            "Teklif {{alan.quoteNumber}}", "<p>Sayın {{alan.customerNameSnapshot}}, son gün {{alan.validUntil}}.</p>");
        QuoteDto quote = await PresentedQuoteAsync(s);

        FilledTemplateDto filled = await ReadAsync<FilledTemplateDto>(await s.Admin.PostAsJsonAsync(
            $"{Api}/{template.Id}/preview", new FillTemplateRequest("tr", quote.Id, organization.Id)), HttpStatusCode.OK);
        Assert.Equal($"Teklif {quote.QuoteNumber}", filled.Subject);
        Assert.Contains("Anka Ltd.", filled.BodyText);
        Assert.Contains(quote.ValidUntil!.Value.ToUniversalTime().ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), filled.BodyText);
        Assert.Contains("IMZA-ISARETI", filled.BodyHtml);
        Assert.DoesNotContain("#t=", filled.BodyHtml);

        FilledTemplateDto unsigned = await ReadAsync<FilledTemplateDto>(await s.Admin.PostAsJsonAsync(
            $"{Api}/{template.Id}/preview", new FillTemplateRequest("tr", quote.Id, WithoutSignature: true)), HttpStatusCode.OK);
        Assert.DoesNotContain("IMZA-ISARETI", unsigned.BodyHtml);

        string address = NewAddress();
        QuoteShareLinkCreatedDto created = await ReadAsync<QuoteShareLinkCreatedDto>(await SendAsync(
            s.Admin, quote.Id, address, template.Id, "Duzenlenmis konu", filled.BodyHtml + "<p>EK-NOT</p>"), HttpStatusCode.Created);

        QueuedEmail queued = await QueuedAsync(address);
        Assert.Equal("Duzenlenmis konu", queued.Subject);
        Assert.Equal("tr", queued.Language);
        Assert.Contains("EK-NOT", queued.HtmlBody);
        Assert.Equal(2, queued.HtmlBody.Split("IMZA-ISARETI").Length);
        Assert.Contains("#t=" + created.Token, queued.HtmlBody);
        Assert.Contains($"/{created.Path}", queued.TextBody);
        Assert.Contains("EK-NOT", queued.TextBody);

        using HttpClient anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Slug}/view", new PublicQuoteTokenRequest(created.Token))).StatusCode);

        // Tarihçe şablon kimliğini ve dili taşır; konu, gövde ve belirteç taşımaz.
        List<QuoteHistoryDto> history = (await s.Admin.GetFromJsonAsync<List<QuoteHistoryDto>>($"/api/crm/quotes/{quote.Id}/history"))!;
        QuoteHistoryDto entry = Assert.Single(history, h => h.Kind == "ShareLinkCreated");
        Assert.Contains(template.Id.ToString(), entry.Reason);
        Assert.Contains("dil: tr", entry.Reason);
        Assert.DoesNotContain("Duzenlenmis", entry.Reason);
        Assert.DoesNotContain("EK-NOT", entry.Reason);
        Assert.DoesNotContain(created.Token, entry.Reason);
    }

    [Fact]
    public async Task Script_is_removed_and_the_default_language_is_the_customers()
    {
        Setup s = await SetUpAsync();
        TemplateDto template = await CreateTemplateAsync(s.Admin, "Genel", null, "Konu", "<p>x</p>");
        QuoteDto quote = await PresentedQuoteAsync(s);
        QuoteEmailLanguageDto language = (await s.Admin.GetFromJsonAsync<QuoteEmailLanguageDto>($"/api/crm/quotes/{quote.Id}/share-links/email-language"))!;
        Assert.Equal("tr", language.Language);

        string address = NewAddress();
        await ReadAsync<QuoteShareLinkCreatedDto>(await SendAsync(s.Admin, quote.Id, address, template.Id, "Konu",
            "<p onclick=\"x()\">iyi</p><script>alert(1)</script><a href=\"javascript:alert(1)\">k</a>"), HttpStatusCode.Created);

        QueuedEmail queued = await QueuedAsync(address);
        Assert.Contains("<p>iyi</p>", queued.HtmlBody);
        Assert.DoesNotContain("<script", queued.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", queued.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", queued.HtmlBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unusable_templates_and_invalid_content_are_rejected_without_creating_a_link()
    {
        Setup s = await SetUpAsync();
        TemplateDto good = await CreateTemplateAsync(s.Admin, "İyi", null, "Konu", "<p>x</p>");
        TemplateDto draft = await CreateTemplateAsync(s.Admin, "Taslak", null, "Konu", "<p>x</p>", status: "Draft");
        TemplateDto lead = await CreateTemplateAsync(s.Admin, "Aday", CrmModule.Entities.Lead, "Konu", "<p>x</p>");
        QuoteDto quote = await PresentedQuoteAsync(s);
        string to = NewAddress();

        (Guid Template, string? Subject, string? Body, HttpStatusCode Expected)[] cases =
        [
            (draft.Id, "Konu", "<p>x</p>", HttpStatusCode.UnprocessableEntity),
            (lead.Id, "Konu", "<p>x</p>", HttpStatusCode.UnprocessableEntity),
            (Guid.NewGuid(), "Konu", "<p>x</p>", HttpStatusCode.NotFound),
            (good.Id, "", "<p>x</p>", HttpStatusCode.UnprocessableEntity),
            (good.Id, "a\r\nBcc: x@evil.test", "<p>x</p>", HttpStatusCode.UnprocessableEntity),
            (good.Id, new string('a', 301), "<p>x</p>", HttpStatusCode.UnprocessableEntity),
            (good.Id, "Konu", "<p><br></p><script>x</script>", HttpStatusCode.UnprocessableEntity),
            (good.Id, "Konu", new string('a', 100_001), HttpStatusCode.UnprocessableEntity),
            (good.Id, "Konu {{alan.title}}", "<p>x</p>", HttpStatusCode.UnprocessableEntity),
            (good.Id, "Konu", "<p>{{alan.title}}</p>", HttpStatusCode.UnprocessableEntity),
        ];
        foreach ((Guid template, string? subject, string? body, HttpStatusCode expected) in cases)
        {
            HttpResponseMessage response = await SendAsync(s.Admin, quote.Id, to, template, subject, body);
            Assert.True(expected == response.StatusCode, $"{subject} / {body?.Length}: {(int)response.StatusCode}");
        }

        // Şablonsuz istekte içerik, e-postasız istekte şablon verilemez.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(s.Admin, quote.Id, to, null, "Konu", "<p>x</p>")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links",
            new CreateQuoteShareLinkRequest(TemplateId: good.Id, Subject: "Konu", BodyHtml: "<p>x</p>"))).StatusCode);

        Assert.Empty((await s.Admin.GetFromJsonAsync<List<QuoteShareLinkDto>>($"/api/crm/quotes/{quote.Id}/share-links"))!);
    }

    [Fact]
    public async Task Another_tenants_template_signature_and_quote_are_not_found()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        TemplateDto mine = await CreateTemplateAsync(a.Admin, "A", null, "Konu", "<p>x</p>");
        TemplateDto theirs = await CreateTemplateAsync(b.Admin, "B", null, "Konu", "<p>x</p>");
        SignatureDto theirSignature = await ReadAsync<SignatureDto>(await b.Admin.PutAsJsonAsync($"{Api}/signatures/organization",
            new SaveSignatureRequest(null, "<p>B</p>")), HttpStatusCode.OK);
        QuoteDto quote = await PresentedQuoteAsync(a);
        QuoteDto theirQuote = await PresentedQuoteAsync(b);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(a.Admin, quote.Id, NewAddress(), theirs.Id, "Konu", "<p>x</p>")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await a.Admin.PostAsJsonAsync($"{Api}/{mine.Id}/preview", new FillTemplateRequest("tr", SignatureId: theirSignature.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(a.Admin, theirQuote.Id, NewAddress(), mine.Id, "Konu", "<p>x</p>")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Admin.GetAsync($"/api/crm/quotes/{theirQuote.Id}/share-links/email-language")).StatusCode);
    }

    [Fact]
    public async Task Sharing_and_template_permissions_are_both_required_and_personal_items_stay_private()
    {
        Setup s = await SetUpAsync();
        TemplateDto organization = await CreateTemplateAsync(s.Admin, "Kurum", null, "Konu", "<p>x</p>");
        TemplateDto personal = await CreateTemplateAsync(s.Admin, "Kişisel", null, "Konu", "<p>x</p>", scope: "Personal");
        SignatureDto signature = await ReadAsync<SignatureDto>(await s.Admin.PostAsJsonAsync($"{Api}/signatures/mine",
            new SaveSignatureRequest("Benim", "<p>A</p>")), HttpStatusCode.Created);
        QuoteDto quote = await PresentedQuoteAsync(s);

        using HttpClient noShare = await MemberAsync(s.TenantId, [QuotesRead, CompaniesRead, CoreModule.Permissions.ReadTemplates]);
        using HttpClient noTemplates = await MemberAsync(s.TenantId, [QuotesRead, QuotesShare, CompaniesRead]);
        using HttpClient sharer = await MemberAsync(s.TenantId, [QuotesRead, QuotesShare, CompaniesRead, CoreModule.Permissions.ReadTemplates]);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(noShare, quote.Id, NewAddress(), organization.Id, "Konu", "<p>x</p>")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(noTemplates, quote.Id, NewAddress(), organization.Id, "Konu", "<p>x</p>")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(sharer, quote.Id, NewAddress(), personal.Id, "Konu", "<p>x</p>")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await sharer.PostAsJsonAsync($"{Api}/{organization.Id}/preview", new FillTemplateRequest("tr", SignatureId: signature.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(sharer, quote.Id, NewAddress(), organization.Id, "Konu", "<p>x</p>")).StatusCode);
    }

    // ---- yardımcılar

    private static string NewAddress() => $"musteri-{Guid.NewGuid():N}@test.modulix";

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid quoteId, string to, Guid? templateId, string? subject, string? body) =>
        client.PostAsJsonAsync($"/api/crm/quotes/{quoteId}/share-links",
            new CreateQuoteShareLinkRequest(RecipientEmail: to, SendEmail: true, TemplateId: templateId, Subject: subject, BodyHtml: body));

    private static async Task<TemplateDto> CreateTemplateAsync(
        HttpClient client, string name, string? entityKey, string subject, string body, string status = "Active", string scope = "Organization") =>
        await ReadAsync<TemplateDto>(await client.PostAsJsonAsync(Api,
            new SaveTemplateRequest(name, entityKey, null, scope, null, status, [new TemplateTextDto("tr", subject, body)])), HttpStatusCode.Created);

    private static async Task<QuoteDto> PresentedQuoteAsync(Setup s)
    {
        QuoteDto quote = await ReadAsync<QuoteDto>(await s.Admin.PostAsJsonAsync("/api/crm/quotes",
            new SaveQuoteRequest("Teklif", s.CompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30))), HttpStatusCode.Created);
        await ReadAsync<QuoteLineDto>(await s.Admin.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 1m, 1000m, null, "None", 0m, 20m, null, "Standard")), HttpStatusCode.Created);
        QuoteDto current = (await s.Admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
        return await ReadAsync<QuoteDto>(
            await s.Admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/present", new QuoteTransitionRequest(current.Version)), HttpStatusCode.OK);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        HttpClient client = await LoginAsync(admin);
        CompanyDto company = await ReadAsync<CompanyDto>(
            await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd.")), HttpStatusCode.Created);
        return new Setup(tenant.Id, company.Id, tenant.Slug, client);
    }

    private async Task<HttpClient> MemberAsync(Guid tenantId, IReadOnlyCollection<string> permissions)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenantId, permissions, Scope.All, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private async Task<QueuedEmail> QueuedAsync(string address)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().SingleAsync(e => e.ToAddress == address);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
