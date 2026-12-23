using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Templates;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0066 dilim d4: kayıttan belge üretimi (mutlu yol, doğrulama, tenant izolasyonu, yetki).</summary>
public sealed class DocumentGenerationTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates/documents";

    private static readonly string[] Generator =
        [CoreModule.Permissions.ReadTemplates, CoreModule.Permissions.GenerateDocuments];

    private sealed record Setup(Guid TenantId, HttpClient Client, Guid CompanyId);

    [Fact]
    public async Task Generates_pdf_in_the_contact_language_attaches_on_request_and_audits_each_generation()
    {
        Setup setup = await SetUpAsync();
        ContactDto contact = await PostAsync<ContactDto>(setup.Client, "/api/crm/contacts",
            new SaveContactRequest("John", "Smith", CompanyId: setup.CompanyId, PreferredLanguage: "en"));
        OpportunityDto opportunity = await PostAsync<OpportunityDto>(setup.Client, "/api/crm/opportunities",
            new SaveOpportunityRequest("Depo projesi", setup.CompanyId, contact.Id, Amount: 1234.5m, Currency: "AZN"));
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request(
            "Teklif mektubu",
            Text("tr", "<p>TR {{alan.title}}</p>"),
            Text("en", "<p>EN {{alan.title}} {{alan.amount}} / {{alan.companyId}} / {{belge.hazirlayan}}</p>", "{{sirket.ad}}")));

        List<DocumentTemplateChoiceDto> choices = (await setup.Client.GetFromJsonAsync<List<DocumentTemplateChoiceDto>>(
            $"{Api}/available?entityKey={CrmModule.Entities.Opportunity}"))!;
        DocumentTemplateChoiceDto choice = Assert.Single(choices);
        Assert.Equal(template.Id, choice.Id);
        Assert.Equal(["en", "tr"], choice.Languages);

        DocumentPreviewDto preview = await PostOkAsync<DocumentPreviewDto>(
            setup.Client, $"{Api}/{template.Id}/generate/preview", new GenerateDocumentRequest(opportunity.Id));
        Assert.Equal("en", preview.Language);
        Assert.Contains("EN Depo projesi 1.234,50 AZN / Belge Firması / ", preview.BodyHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", preview.BodyHtml + preview.HeaderText, StringComparison.Ordinal);
        Assert.Equal("Depo projesi Teklif mektubu.pdf", preview.FileName);

        // Yalnız indirme: dosya kaydı oluşmaz.
        HttpResponseMessage download = await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/generate", new GenerateDocumentRequest(opportunity.Id));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/pdf", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("en", Assert.Single(download.Content.Headers.ContentLanguage));
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(await download.Content.ReadAsByteArrayAsync(), 0, 5));
        Assert.Equal(0, await FileCountAsync(setup.TenantId, opportunity.Id));

        HttpResponseMessage attached = await setup.Client.PostAsJsonAsync(
            $"{Api}/{template.Id}/generate", new GenerateDocumentRequest(opportunity.Id, Language: "tr", FileName: "Mektup", Attach: true));
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);
        Assert.Equal("tr", Assert.Single(attached.Content.Headers.ContentLanguage));
        Assert.Equal(1, await FileCountAsync(setup.TenantId, opportunity.Id));

        using IServiceScope scope = TenantScope(setup.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal("Mektup.pdf", await db.StoredFiles.Where(f => f.RecordId == opportunity.Id).Select(f => f.FileName).SingleAsync());
        List<string> audits = (await db.AuditLog.Where(a => a.RecordId == template.Id && a.EntityKey == CoreModule.AuditedEntityKeys.DocumentGeneration)
            .ToListAsync()).Select(a => a.Changes.ToString()).ToList();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.DoesNotContain("1.234", a, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Draft_wrong_type_bad_file_name_and_duplicate_language_input_are_rejected()
    {
        Setup setup = await SetUpAsync();
        QuoteDto quote = await PostAsync<QuoteDto>(setup.Client, "/api/crm/quotes", new SaveQuoteRequest("Yıllık bakım", setup.CompanyId));
        DocumentTemplateDto draft = await CreateAsync(setup.Client, Request("Taslak", Text("tr", "<p>x</p>")) with
        {
            EntityKey = CrmModule.Entities.Quote,
            Status = "Draft",
        });
        DocumentTemplateDto active = await CreateAsync(setup.Client, Request("Etkin", Text("tr", "<p>{{alan.title}} {{alan.ownerId}}</p>")) with
        {
            EntityKey = CrmModule.Entities.Quote,
        });

        async Task<HttpStatusCode> Generate(Guid templateId, GenerateDocumentRequest request) =>
            (await setup.Client.PostAsJsonAsync($"{Api}/{templateId}/generate", request)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Generate(draft.Id, new(quote.Id)));
        Assert.Equal(HttpStatusCode.BadRequest, await Generate(active.Id, new(quote.Id, CrmModule.Entities.Opportunity)));
        Assert.Equal(HttpStatusCode.BadRequest, await Generate(active.Id, new(quote.Id, Language: "de")));
        Assert.Equal(HttpStatusCode.BadRequest, await Generate(active.Id, new(quote.Id, FileName: "firma.com raporu")));
        Assert.Equal(HttpStatusCode.NotFound, await Generate(active.Id, new(Guid.NewGuid())));

        // Seçili dilde gövde yoksa dolu dile düşülür; kişi alanı kimlik değil ad olarak basılır.
        DocumentPreviewDto preview = await PostOkAsync<DocumentPreviewDto>(
            setup.Client, $"{Api}/{active.Id}/generate/preview", new GenerateDocumentRequest(quote.Id, Language: "az"));
        Assert.Equal("tr", preview.Language);
        Assert.Contains("Yıllık bakım", preview.BodyHtml, StringComparison.Ordinal);
        Assert.DoesNotContain(quote.OwnerId.ToString()!, preview.BodyHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await GenerationAuditCountAsync(setup.TenantId));
    }

    [Fact]
    public async Task Template_and_record_of_another_tenant_are_not_found_and_nothing_is_written()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        OpportunityDto ofB = await PostAsync<OpportunityDto>(b.Client, "/api/crm/opportunities", new SaveOpportunityRequest("Gizli B", b.CompanyId));
        DocumentTemplateDto ofA = await CreateAsync(a.Client, Request("A", Text("tr", "<p>{{alan.title}}</p>")));
        DocumentTemplateDto templateOfB = await CreateAsync(b.Client, Request("B", Text("tr", "<p>x</p>")));

        List<DocumentTemplateChoiceDto> choices = (await a.Client.GetFromJsonAsync<List<DocumentTemplateChoiceDto>>(
            $"{Api}/available?entityKey={CrmModule.Entities.Opportunity}"))!;
        Assert.Equal(ofA.Id, Assert.Single(choices).Id);

        foreach (string path in new[] { "generate", "generate/preview" })
        {
            Assert.Equal(HttpStatusCode.NotFound,
                (await a.Client.PostAsJsonAsync($"{Api}/{ofA.Id}/{path}", new GenerateDocumentRequest(ofB.Id, Attach: true))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await a.Client.PostAsJsonAsync($"{Api}/{templateOfB.Id}/{path}", new GenerateDocumentRequest(ofB.Id))).StatusCode);
        }

        Assert.Equal(0, await FileCountAsync(a.TenantId, ofB.Id));
        Assert.Equal(0, await GenerationAuditCountAsync(a.TenantId));
        Assert.Equal(0, await GenerationAuditCountAsync(b.TenantId));
    }

    [Fact]
    public async Task Permissions_hidden_fields_read_only_license_and_support_access_are_enforced()
    {
        Setup setup = await SetUpAsync();
        OpportunityDto opportunity = await PostAsync<OpportunityDto>(setup.Client, "/api/crm/opportunities",
            new SaveOpportunityRequest("Yetki", setup.CompanyId, Amount: 9876m));
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Yetki şablonu", Text("tr", "<p>{{alan.title}}|{{alan.amount}}|</p>")));
        GenerateDocumentRequest request = new(opportunity.Id);
        GenerateDocumentRequest attach = request with { Attach = true };
        string generate = $"{Api}/{template.Id}/generate";

        // Üretim izni ya da şablon görme izni yoksa 403; kaydı göremeyen 404.
        (HttpClient noGenerate, _) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates, CrmModule.Permissions.OpportunitiesRead]);
        (HttpClient noRead, _) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.GenerateDocuments, CrmModule.Permissions.OpportunitiesRead]);
        (HttpClient noRecord, _) = await AddMemberAsync(setup.TenantId, Generator);
        Assert.Equal(HttpStatusCode.Forbidden, (await noGenerate.PostAsJsonAsync(generate, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.PostAsJsonAsync(generate, request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await noRecord.PostAsJsonAsync(generate, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await noGenerate.GetAsync($"{Api}/available?entityKey={CrmModule.Entities.Opportunity}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noGenerate.PostAsJsonAsync($"{generate}/preview", request)).StatusCode);

        // Güncelleme ve tutar izni olmayan: tutar boş, indirir ama ekleyemez.
        (HttpClient viewer, ModulixUser viewerUser) = await AddMemberAsync(setup.TenantId, [.. Generator, CrmModule.Permissions.OpportunitiesRead]);
        DocumentPreviewDto preview = await PostOkAsync<DocumentPreviewDto>(viewer, $"{generate}/preview", request);
        Assert.Contains("Yetki||", preview.BodyHtml, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await viewer.PostAsJsonAsync(generate, request)).StatusCode);
        int audits = await GenerationAuditCountAsync(setup.TenantId);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(generate, attach)).StatusCode);
        Assert.Equal(0, await FileCountAsync(setup.TenantId, opportunity.Id));
        Assert.Equal(audits, await GenerationAuditCountAsync(setup.TenantId));

        // Destek erişimi etkin üye değildir.
        using (IServiceScope scope = TenantScope(setup.TenantId))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Memberships.Where(m => m.UserId == viewerUser.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(generate, request)).StatusCode);

        // Salt okunur lisans: indirme serbest, dosyalara ekleme reddedilir.
        await factory.SetEntitlementEndAsync(setup.TenantId, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(HttpStatusCode.OK, (await setup.Client.PostAsJsonAsync(generate, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PostAsJsonAsync(generate, attach)).StatusCode);
        Assert.Equal(0, await FileCountAsync(setup.TenantId, opportunity.Id));

        // Modül kapalıyken kayıt türü kullanılamaz.
        await factory.SetModuleAsync(setup.TenantId, CrmModule.ModuleKey, enabled: false);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync(generate, request)).StatusCode);
        Assert.Empty((await setup.Client.GetFromJsonAsync<List<DocumentTemplateChoiceDto>>($"{Api}/available?entityKey={CrmModule.Entities.Opportunity}"))!);
    }

    [Fact]
    public async Task Filled_values_are_encoded_bounded_and_choice_fields_print_their_labels()
    {
        Setup setup = await SetUpAsync();
        string title = "<b>Kalın</b> " + new string('x', 137);
        OpportunityDto opportunity = await PostAsync<OpportunityDto>(setup.Client, "/api/crm/opportunities",
            new SaveOpportunityRequest(title, setup.CompanyId));
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Sınır", Text(
            "tr", "<p>{{alan.title}}|{{alan.status}}</p>", "{{alan.title}} {{alan.title}} {{alan.title}} {{alan.title}}")));

        DocumentPreviewDto preview = await PostOkAsync<DocumentPreviewDto>(
            setup.Client, $"{Api}/{template.Id}/generate/preview", new GenerateDocumentRequest(opportunity.Id));
        Assert.DoesNotContain("<b>", preview.BodyHtml, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;", preview.BodyHtml, StringComparison.Ordinal);
        Assert.Contains("|Açık", WebUtility.HtmlDecode(preview.BodyHtml), StringComparison.Ordinal);
        Assert.Equal(500, preview.HeaderText!.Length);

        // Kısa şablon, yinelenen uzun değerle gövde sınırını aşar.
        DocumentTemplateDto huge = await CreateAsync(setup.Client, Request("Dev", Text(
            "tr", $"<p>{string.Concat(Enumerable.Repeat("{{alan.title}}", 1500))}</p>")));
        foreach (string path in new[] { "generate", "generate/preview" })
        {
            Assert.Equal(HttpStatusCode.BadRequest,
                (await setup.Client.PostAsJsonAsync($"{Api}/{huge.Id}/{path}", new GenerateDocumentRequest(opportunity.Id))).StatusCode);
        }

        Assert.Equal(0, await GenerationAuditCountAsync(setup.TenantId));
    }

    [Fact]
    public async Task Member_with_own_record_scope_cannot_generate_for_another_users_record()
    {
        Setup setup = await SetUpAsync();
        OpportunityDto opportunity = await PostAsync<OpportunityDto>(setup.Client, "/api/crm/opportunities",
            new SaveOpportunityRequest("Başkasının", setup.CompanyId));
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Kapsam", Text("tr", "<p>{{alan.title}}</p>")));
        (HttpClient own, _) = await AddMemberAsync(
            setup.TenantId, [.. Generator, CrmModule.Permissions.OpportunitiesRead, CrmModule.Permissions.OpportunitiesWrite], RecordScope.Own);

        foreach (string path in new[] { "generate", "generate/preview" })
        {
            Assert.Equal(HttpStatusCode.NotFound,
                (await own.PostAsJsonAsync($"{Api}/{template.Id}/{path}", new GenerateDocumentRequest(opportunity.Id, Attach: true))).StatusCode);
        }

        Assert.Equal(0, await FileCountAsync(setup.TenantId, opportunity.Id));
        Assert.Equal(0, await GenerationAuditCountAsync(setup.TenantId));
    }

    private static SaveDocumentTemplateRequest Request(string name, params DocumentTemplateTextDto[] texts) =>
        new(name, CrmModule.Entities.Opportunity, null, "Organization", null, "Active", texts);

    private static DocumentTemplateTextDto Text(string language, string body, string? header = null) => new(language, body, header);

    private static Task<DocumentTemplateDto> CreateAsync(HttpClient client, SaveDocumentTemplateRequest request) =>
        PostAsync<DocumentTemplateDto>(client, Api, request);

    private static async Task<T> PostAsync<T>(HttpClient client, string path, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<T> PostOkAsync<T>(HttpClient client, string path, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<int> FileCountAsync(Guid tenantId, Guid recordId)
    {
        using IServiceScope scope = TenantScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().StoredFiles.CountAsync(f => f.RecordId == recordId);
    }

    private async Task<int> GenerationAuditCountAsync(Guid tenantId)
    {
        using IServiceScope scope = TenantScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog
            .CountAsync(a => a.TenantId == tenantId && a.EntityKey == CoreModule.AuditedEntityKeys.DocumentGeneration);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        HttpClient client = await LoginAsync(admin);
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Belge Firması"));
        return new Setup(tenant.Id, client, company.Id);
    }

    private async Task<(HttpClient Client, ModulixUser User)> AddMemberAsync(
        Guid tenantId, IReadOnlyCollection<string> permissions, RecordScope scopeOfRecords = RecordScope.All)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenantId, permissions, scopeOfRecords, user);
        return (await LoginAsync(user), user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private IServiceScope TenantScope(Guid tenantId)
    {
        IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current =
            new Modulix.Core.Contracts.Tenancy.TenantContext(tenantId, Guid.Empty, Guid.Empty);
        return scope;
    }
}
