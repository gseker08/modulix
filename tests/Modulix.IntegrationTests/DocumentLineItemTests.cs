using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Templates;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0066 dilim d4: belge şablonunda yinelenen teklif kalemi satırı (mutlu yol, doğrulama, tenant izolasyonu, yetki).</summary>
public sealed class DocumentLineItemTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates/documents";

    private const string LineBody =
        "<p>{{alan.title}}</p><table><tr><th>No</th><th>Ürün</th><th>Tutar</th></tr>"
        + "<tr><td>{{satir.sira}}</td><td>{{satir.urun}}|{{satir.miktar}}|{{satir.birimFiyat}}|{{satir.kdvOrani}}</td><td>{{satir.tutar}}</td></tr></table>";

    private static readonly string[] Generator =
        [CoreModule.Permissions.ReadTemplates, CoreModule.Permissions.GenerateDocuments];

    private sealed record Setup(Guid TenantId, HttpClient Client, Guid CompanyId);

    [Fact]
    public async Task Draft_quote_lines_are_repeated_in_preview_pdf_and_sample_and_listed_in_the_catalog()
    {
        Setup setup = await SetUpAsync();
        QuoteDto quote = await QuoteAsync(setup, ("Depolama", 1234.5m), ("Elleçleme", 200m), ("Sigorta", 50m));
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Kalemli", LineBody));

        DocumentPreviewDto preview = await PreviewAsync(setup.Client, template.Id, quote.Id);
        string body = WebUtility.HtmlDecode(preview.BodyHtml);
        Assert.Equal(4, Count(body, "<tr>"));
        Assert.Contains("<td>1</td><td>Depolama|1|1.234,50 TRY|%20</td><td>1.234,50 TRY</td>", body, StringComparison.Ordinal);
        Assert.Contains("<td>2</td><td>Elleçleme|", body, StringComparison.Ordinal);
        Assert.Contains("<td>3</td><td>Sigorta|", body, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", body, StringComparison.Ordinal);

        await AssertPdfAsync(await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/generate", new GenerateDocumentRequest(quote.Id)));
        await AssertPdfAsync(await setup.Client.GetAsync($"{Api}/{template.Id}/sample-pdf"));

        DocumentTemplateCatalogDto catalog = (await setup.Client.GetFromJsonAsync<DocumentTemplateCatalogDto>($"{Api}/catalog"))!;
        Assert.Contains(catalog.LineFields![CrmModule.Entities.Quote], f => f.Name == "birimFiyat" && f.Label == "Birim fiyat");
        Assert.False(catalog.LineFields.ContainsKey(CrmModule.Entities.Opportunity));
    }

    [Fact]
    public async Task Invalid_line_placeholders_are_rejected_and_a_quote_without_lines_still_produces_a_document()
    {
        Setup setup = await SetUpAsync();
        SaveDocumentTemplateRequest[] invalid =
        [
            Request("Üst bilgi", "<p>x</p>") with { Texts = [new("tr", "<p>x</p>", "{{satir.urun}}")] },
            Request("Paragraf", "<p>{{satir.urun}}</p>"),
            Request("Sağlayıcısız", "<table><tr><td>{{satir.urun}}</td></tr></table>") with { EntityKey = CrmModule.Entities.Opportunity },
            Request("Maliyet", "<table><tr><td>{{satir.unitCost}}</td></tr></table>"),
            Request("Birleştirme", "<table><tr><td rowspan=\"2\">x</td></tr><tr><td>{{satir.urun}}</td></tr></table>"),
            Request("Alt bilgi", "<p>x</p>") with { Texts = [new("tr", "<p>x</p>", null, "{{satir.urun}}")] },
            Request("Bilinmeyen", "<table><tr><td>{{satir.yok}}</td></tr></table>"),
            Request("İç içe", "<table><tr><td>{{satir.urun}}<table><tr><td>y</td></tr></table></td></tr></table>"),
        ];
        foreach (SaveDocumentTemplateRequest request in invalid)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync(Api, request)).StatusCode);
        }

        Assert.Empty((await setup.Client.GetFromJsonAsync<List<DocumentTemplateDto>>(Api))!);

        QuoteDto empty = await QuoteAsync(setup);
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Boş", LineBody));
        DocumentPreviewDto preview = await PreviewAsync(setup.Client, template.Id, empty.Id);
        Assert.Equal(1, Count(preview.BodyHtml, "<tr>"));
        await AssertPdfAsync(await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/generate", new GenerateDocumentRequest(empty.Id)));
    }

    [Fact]
    public async Task Changing_the_record_type_revalidates_line_placeholders()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Tür", LineBody.Replace("{{alan.title}}", "x", StringComparison.Ordinal)));

        HttpResponseMessage response = await setup.Client.PutAsJsonAsync(
            $"{Api}/{template.Id}",
            Request("Tür", "<table><tr><td>{{satir.urun}}</td></tr></table>") with { EntityKey = CrmModule.Entities.Opportunity, Version = template.Version });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        DocumentTemplateDto stored = (await setup.Client.GetFromJsonAsync<DocumentTemplateDto>($"{Api}/{template.Id}"))!;
        Assert.Equal(template.Version, stored.Version);
        Assert.Equal(CrmModule.Entities.Quote, stored.EntityKey);
    }

    [Fact]
    public async Task Repeating_past_the_table_row_limit_is_rejected_instead_of_truncated()
    {
        Setup setup = await SetUpAsync();
        QuoteDto quote = await QuoteAsync(setup, ("Bir", 1m), ("İki", 2m), ("Üç", 3m));
        // 3 kalem x 200 işaretli satır = 600 satır (sınır 500).
        string body = "<table>" + string.Concat(Enumerable.Repeat("<tr><td>{{satir.urun}}</td></tr>", 200)) + "</table>";
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Sınır", body));

        foreach (string path in new[] { "generate/preview", "generate" })
        {
            HttpResponseMessage response = await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/{path}", new GenerateDocumentRequest(quote.Id));
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Lines_of_another_tenants_quote_are_never_returned()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        QuoteDto ofB = await QuoteAsync(b, ("Gizli B kalemi", 10m));
        DocumentTemplateDto ofA = await CreateAsync(a.Client, Request("A", LineBody));

        foreach (string path in new[] { "generate", "generate/preview" })
        {
            HttpResponseMessage response = await a.Client.PostAsJsonAsync($"{Api}/{ofA.Id}/{path}", new GenerateDocumentRequest(ofB.Id));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain("Gizli B", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Lines_need_the_same_permissions_as_the_quote_and_never_show_cost()
    {
        Setup setup = await SetUpAsync();
        QuoteDto quote = await QuoteAsync(setup);
        HttpResponseMessage line = await setup.Client.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 1m, 100m, UnitCost: 87.65m));
        Assert.Equal(HttpStatusCode.Created, line.StatusCode);
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Yetki", LineBody));
        GenerateDocumentRequest request = new(quote.Id);
        string preview = $"{Api}/{template.Id}/generate/preview";

        HttpClient noGenerate = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates, CrmModule.Permissions.QuotesRead]);
        HttpClient noRead = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.GenerateDocuments, CrmModule.Permissions.QuotesRead]);
        HttpClient noQuote = await AddMemberAsync(setup.TenantId, Generator);
        HttpClient own = await AddMemberAsync(
            setup.TenantId, [.. Generator, CrmModule.Permissions.QuotesRead, CrmModule.Permissions.QuotesWrite], RecordScope.Own);
        Assert.Equal(HttpStatusCode.Forbidden, (await noGenerate.PostAsJsonAsync(preview, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.PostAsJsonAsync(preview, request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await noQuote.PostAsJsonAsync(preview, request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.PostAsJsonAsync(preview, request)).StatusCode);

        // Yönetici maliyeti görebilir; belgeye yine girmez.
        DocumentPreviewDto filled = await PreviewAsync(setup.Client, template.Id, quote.Id);
        Assert.Contains("Kalem|", filled.BodyHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("87,65", filled.BodyHtml, StringComparison.Ordinal);
    }

    private static SaveDocumentTemplateRequest Request(string name, string body) =>
        new(name, CrmModule.Entities.Quote, null, "Organization", null, "Active", [new("tr", body)]);

    private static int Count(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;

    private static async Task AssertPdfAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync(), 0, 5));
    }

    private static async Task<QuoteDto> QuoteAsync(Setup setup, params (string Name, decimal Price)[] lines)
    {
        QuoteDto quote = await PostAsync<QuoteDto>(setup.Client, "/api/crm/quotes", new SaveQuoteRequest("Kalemli teklif", setup.CompanyId));
        foreach ((string name, decimal price) in lines)
        {
            await PostAsync<QuoteLineDto>(setup.Client, "/api/crm/quote-lines",
                new SaveQuoteLineRequest(quote.Id, name, "Free", null, 1m, price, TaxRatePercent: 20m));
        }

        return quote;
    }

    private static Task<DocumentTemplateDto> CreateAsync(HttpClient client, SaveDocumentTemplateRequest request) =>
        PostAsync<DocumentTemplateDto>(client, Api, request);

    private static async Task<DocumentPreviewDto> PreviewAsync(HttpClient client, Guid templateId, Guid recordId)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"{Api}/{templateId}/generate/preview", new GenerateDocumentRequest(recordId));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<DocumentPreviewDto>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string path, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        HttpClient client = await LoginAsync(admin);
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Kalem Firması"));
        return new Setup(tenant.Id, client, company.Id);
    }

    private async Task<HttpClient> AddMemberAsync(
        Guid tenantId, IReadOnlyCollection<string> permissions, RecordScope scopeOfRecords = RecordScope.All)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenantId, permissions, scopeOfRecords, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
