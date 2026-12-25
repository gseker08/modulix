using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Files;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Satış belgesi (Dynamics "Sales literature"): CRUD, arşivleme, ürün/rakip bağı, süzgeç ve sıralama, doğrulama, arşivli belge kuralları (409),
/// tenant izolasyonu, yetki, bağlı rakip/ürün silme (409), dosya erişimi ve salt okunur lisans.
/// </summary>
public class SalesDocumentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Documents = "/api/crm/sales-documents";
    private const string Links = "/api/crm/sales-document-links";
    private const string Files = "/api/files";
    private const string Entity = "crm.sales-document";

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n");

    private static readonly string[] AdminPermissions =
    [
        SalesDocumentsRead, SalesDocumentsWrite, CompetitorsRead, CompetitorsWrite, CompetitorsDelete, ProductsRead, ProductsWrite, ProductCostsRead, PricesRead,
    ];

    [Fact]
    public async Task Documents_are_created_updated_archived_unarchived_and_links_are_added_and_removed()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        var doc = await PostAsync<SalesDocumentDto>(client, Documents,
            new SaveSalesDocumentRequest("  Fiyat föyü 2027 ", "PriceSheet", "Fiyat", "Açıklama", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)));
        Assert.Equal(("Fiyat föyü 2027", "PriceSheet", "Active"), (doc.Name, doc.DocumentType, doc.Status));

        var updated = await client.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Fiyat föyü 2027 v2", "PriceSheet", Version: doc.Version));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var v2 = (await updated.Content.ReadFromJsonAsync<SalesDocumentDto>())!;
        Assert.Equal("Fiyat föyü 2027 v2", v2.Name);

        var competitor = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Rakip X"));
        var product = await ProductAsync(client);
        var competitorLink = await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id));
        var productLink = await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Product", product.Id));
        Assert.Equal(2, (await client.GetFromJsonAsync<CrmPage<SalesDocumentLinkDto>>($"{Links}?salesDocumentId={doc.Id}"))!.Items.Count);
        Assert.Single((await client.GetFromJsonAsync<CrmPage<SalesDocumentDto>>($"{Documents}?competitorId={competitor.Id}"))!.Items);
        Assert.Single((await client.GetFromJsonAsync<CrmPage<SalesDocumentDto>>($"{Documents}?productId={product.Id}"))!.Items);

        // Bağ silinir.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Links}/{productLink.Id}?version={productLink.Version}")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<CrmPage<SalesDocumentDto>>($"{Documents}?productId={product.Id}"))!.Items);

        // Arşivle (PUT status) ve arşivden çıkar.
        var archived = await client.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest(v2.Name, "PriceSheet", Status: "Archived", Version: v2.Version));
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        var arch = (await archived.Content.ReadFromJsonAsync<SalesDocumentDto>())!;
        Assert.Equal("Archived", arch.Status);
        var restored = await client.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest(arch.Name, "PriceSheet", Status: "Active", Version: arch.Version));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal("Active", (await restored.Content.ReadFromJsonAsync<SalesDocumentDto>())!.Status);
        Assert.NotEqual(Guid.Empty, competitorLink.Id);
    }

    [Fact]
    public async Task Competitor_links_are_rejected_while_opportunities_are_closed_but_product_links_work()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var doc = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Bölüm belgesi"));
        var linked = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Eski rakip"));
        var fresh = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Yeni rakip"));
        var product = await ProductAsync(client);
        var oldLink = await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", linked.Id));

        await CloseFeaturesAsync(tenant, "crm.opportunities");

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", fresh.Id))).StatusCode);
        await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Product", product.Id));
        // Güncelleme bağı başka hedefe çeviremez (alanlar yalnız oluşturma anında yazılır): kapalı bölüm denetimi güncellemeyle aşılamaz.
        await client.PutAsJsonAsync($"{Links}/{oldLink.Id}", new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", fresh.Id, oldLink.Version));
        oldLink = (await client.GetFromJsonAsync<SalesDocumentLinkDto>($"{Links}/{oldLink.Id}"))!;
        Assert.Equal(linked.Id, oldLink.TargetId);
        // Mevcut rakip bağı silinebilir.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Links}/{oldLink.Id}?version={oldLink.Version}")).StatusCode);
    }

    [Fact]
    public async Task List_returns_link_counts_of_the_own_tenant_only()
    {
        var (_, admin) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        using var b = await LoginAsync(adminB);
        var linked = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Bağlı"));
        var empty = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Boş"));
        var competitor = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Sayaç rakibi"));
        var product = await ProductAsync(client);
        await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(linked.Id, "Competitor", competitor.Id));
        await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(linked.Id, "Product", product.Id));
        var other = await PostAsync<SalesDocumentDto>(b, Documents, new SaveSalesDocumentRequest("B belgesi"));

        var page = (await client.GetFromJsonAsync<CrmPage<SalesDocumentDto>>(Documents))!;
        Assert.Equal(2, page.Items.Single(d => d.Id == linked.Id).LinkCount);
        Assert.Equal(0, page.Items.Single(d => d.Id == empty.Id).LinkCount);
        Assert.Equal(2, (await client.GetFromJsonAsync<SalesDocumentDto>($"{Documents}/{linked.Id}"))!.LinkCount);
        var foreign = Assert.Single((await b.GetFromJsonAsync<CrmPage<SalesDocumentDto>>(Documents))!.Items);
        Assert.Equal((other.Id, 0), (foreign.Id, foreign.LinkCount));
    }

    [Fact]
    public async Task List_filters_search_and_sorting_work()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        var brochure = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Broşür B", "Brochure", "Genel", ValidTo: today.AddDays(10)));
        var sheet = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Föy A", "PriceSheet", "Özel konu", ValidTo: today.AddDays(200)));
        var old = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Eski C", "Brochure", ValidTo: today.AddDays(5)));
        await client.PutAsJsonAsync($"{Documents}/{old.Id}", new SaveSalesDocumentRequest("Eski C", "Brochure", ValidTo: today.AddDays(5), Status: "Archived", Version: old.Version));

        Assert.Equal(["Broşür B"], await NamesAsync(client, "type=Brochure&status=active"));
        Assert.Equal(["Eski C"], await NamesAsync(client, "status=archived"));
        Assert.Equal(3, (await NamesAsync(client, "status=all")).Count);
        Assert.Equal(["Broşür B"], await NamesAsync(client, "expiring=true"));
        Assert.Equal(["Föy A"], await NamesAsync(client, "search=özel"));
        Assert.Equal(["Broşür B", "Föy A"], await NamesAsync(client, "status=active&sort=name"));
        Assert.Equal(["Föy A", "Broşür B"], await NamesAsync(client, "status=active&sort=-name"));
        Assert.Equal(["Broşür B", "Föy A"], await NamesAsync(client, "status=active&sort=validTo"));
        Assert.NotEqual(sheet.Id, brochure.Id);
    }

    [Fact]
    public async Task Invalid_documents_and_links_are_rejected_and_archived_documents_are_locked()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Documents, new SaveSalesDocumentRequest("  "))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync(Documents, new SaveSalesDocumentRequest("Tarih", ValidFrom: new DateOnly(2027, 5, 1), ValidTo: new DateOnly(2027, 4, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Documents, new SaveSalesDocumentRequest("Tür", "Video"))).StatusCode);

        var doc = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Belge"));
        var competitor = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Rakip Y"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Other", competitor.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Product", competitor.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(Guid.NewGuid(), "Competitor", competitor.Id))).StatusCode);

        var link = await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id))).StatusCode);

        var archived = await client.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Belge", Status: "Archived", Version: doc.Version));
        var arch = (await archived.Content.ReadFromJsonAsync<SalesDocumentDto>())!;
        var other = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Rakip Z"));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", other.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Links}/{link.Id}?version={link.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Değişti", Status: "Archived", Version: arch.Version))).StatusCode);
    }

    [Fact]
    public async Task Documents_cannot_be_deleted_and_linked_competitors_and_products_cannot_be_deleted()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var doc = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Silinmez"));
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Documents}/{doc.Id}?version={doc.Version}")).StatusCode);

        var competitor = await PostAsync<CompetitorDto>(client, "/api/crm/competitors", new SaveCompetitorRequest("Bağlı rakip"));
        var product = await ProductAsync(client);
        var cl = await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id));
        var pl = await PostAsync<SalesDocumentLinkDto>(client, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Product", product.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/crm/competitors/{competitor.Id}?version={competitor.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/crm/products/{product.Id}?version={product.Version}")).StatusCode);

        // Bağ kalkınca rakip silinebilir.
        await client.DeleteAsync($"{Links}/{cl.Id}?version={cl.Version}");
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/crm/competitors/{competitor.Id}?version={competitor.Version}")).StatusCode);
        Assert.NotEqual(Guid.Empty, pl.Id);
    }

    [Fact]
    public async Task Another_tenant_cannot_reach_documents_links_files_or_link_to_foreign_targets()
    {
        var (tenantA, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var a = await LoginAsync(adminA);
        using var b = await LoginAsync(adminB);
        var doc = await PostAsync<SalesDocumentDto>(a, Documents, new SaveSalesDocumentRequest("Yalnızca A"));
        var competitorA = await PostAsync<CompetitorDto>(a, "/api/crm/competitors", new SaveCompetitorRequest("A rakibi"));
        var productA = await ProductAsync(a);
        var link = await PostAsync<SalesDocumentLinkDto>(a, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitorA.Id));
        var file = await UploadAsync(a, doc.Id, "a.pdf");

        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Documents}/{doc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Ele", Version: doc.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Links}/{link.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.DeleteAsync($"{Links}/{link.Id}?version={link.Version}")).StatusCode);
        Assert.DoesNotContain((await b.GetFromJsonAsync<CrmPage<SalesDocumentDto>>(Documents))!.Items, d => d.Id == doc.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Files}?entityKey={Entity}&recordId={doc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"{Files}/{file.Id}/content")).StatusCode);

        // B'nin belgesi A'nın rakibine/ürününe bağlanamaz; A'nın belgesine B bağ ekleyemez.
        var docB = await PostAsync<SalesDocumentDto>(b, Documents, new SaveSalesDocumentRequest("B belgesi"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await b.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(docB.Id, "Competitor", competitorA.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await b.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(docB.Id, "Product", productA.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await b.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitorA.Id))).StatusCode);

        const string count = "SELECT COUNT(*) FROM [crm].[SalesDocuments] WHERE [Name] = N'Yalnızca A'";
        Assert.Equal(1, await factory.ScalarAsync<int>(tenantA.Id, count));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, count));
    }

    [Fact]
    public async Task Document_and_link_endpoints_need_the_document_permissions()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var doc = await PostAsync<SalesDocumentDto>(adminClient, Documents, new SaveSalesDocumentRequest("Yetkili belge"));
        var competitor = await PostAsync<CompetitorDto>(adminClient, "/api/crm/competitors", new SaveCompetitorRequest("Yetki rakibi"));
        var link = await PostAsync<SalesDocumentLinkDto>(adminClient, Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id));

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [SalesDocumentsRead], Scope.All, reader);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompetitorsRead], Scope.All, outsider);
        using var readerClient = await LoginAsync(reader);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync(Documents)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Links}?salesDocumentId={doc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readerClient.PutAsJsonAsync($"{Links}/{link.Id}", new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id, link.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Documents, new SaveSalesDocumentRequest("Yasak"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Yasak", Version: doc.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Links, new SaveSalesDocumentLinkRequest(doc.Id, "Competitor", competitor.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.DeleteAsync($"{Links}/{link.Id}?version={link.Version}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Documents)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"{Documents}/{doc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync(Links)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.PostAsJsonAsync(Documents, new SaveSalesDocumentRequest("Yasak"))).StatusCode);
    }

    [Fact]
    public async Task Files_follow_the_document_read_permission_and_archived_documents_reject_new_files()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var doc = await PostAsync<SalesDocumentDto>(adminClient, Documents, new SaveSalesDocumentRequest("Dosyalı belge"));
        var file = await UploadAsync(adminClient, doc.Id, "brosur.pdf");

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [SalesDocumentsRead], Scope.All, reader);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompetitorsRead], Scope.All, outsider);
        using var readerClient = await LoginAsync(reader);
        using var outsiderClient = await LoginAsync(outsider);

        Assert.Single((await readerClient.GetFromJsonAsync<List<StoredFileDto>>($"{Files}?entityKey={Entity}&recordId={doc.Id}"))!);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Files}/{file.Id}/content")).StatusCode);
        using (var form = Form(doc.Id, "yasak.pdf", 1))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsync(Files, form)).StatusCode);
        }

        Assert.NotEqual(HttpStatusCode.OK, (await outsiderClient.GetAsync($"{Files}?entityKey={Entity}&recordId={doc.Id}")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await outsiderClient.GetAsync($"{Files}/{file.Id}/content")).StatusCode);
        using (var form = Form(doc.Id, "yasak2.pdf", 2))
        {
            Assert.NotEqual(HttpStatusCode.Created, (await outsiderClient.PostAsync(Files, form)).StatusCode);
        }

        // Arşivli belgeye dosya eklenemez.
        await adminClient.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Dosyalı belge", Status: "Archived", Version: doc.Version));
        using var late = Form(doc.Id, "gec.pdf", 3);
        var response = await adminClient.PostAsync(Files, late);
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict, $"{(int)response.StatusCode}");
    }

    [Fact]
    public async Task Read_only_license_blocks_document_writes()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var doc = await PostAsync<SalesDocumentDto>(client, Documents, new SaveSalesDocumentRequest("Lisans belgesi"));
        await factory.SetEntitlementEndAsync(tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Documents}/{doc.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Documents, new SaveSalesDocumentRequest("Yeni"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"{Documents}/{doc.Id}", new SaveSalesDocumentRequest("Değişti", Version: doc.Version))).StatusCode);
    }

    private static MultipartFormDataContent Form(Guid recordId, string fileName, int seed)
    {
        var file = new ByteArrayContent([.. Pdf, .. Encoding.ASCII.GetBytes($"icerik-{seed}-{Guid.NewGuid():N}")]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { new StringContent(Entity), "entityKey" },
            { new StringContent(recordId.ToString()), "recordId" },
            { file, "file", fileName },
        };
    }

    private static async Task<StoredFileDto> UploadAsync(HttpClient client, Guid recordId, string fileName)
    {
        using var form = Form(recordId, fileName, 0);
        var response = await client.PostAsync(Files, form);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<StoredFileDto>())!;
    }

    private static async Task<IReadOnlyList<string>> NamesAsync(HttpClient client, string query) =>
        [.. (await client.GetFromJsonAsync<CrmPage<SalesDocumentDto>>($"{Documents}?{query}"))!.Items.Select(d => d.Name)];

    private static async Task<ProductDto> ProductAsync(HttpClient client)
    {
        var unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        return await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest($"P-{Guid.NewGuid():N}"[..10], "Ürün", unit.Id, Status: "Active"));
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, Scope.All, admin);
        return (tenant, admin);
    }

    private async Task CloseFeaturesAsync(Core.Platform.Tenant tenant, string closed)
    {
        const string key = "crm.features.disabled";
        var owner = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, owner);
        using var client = await LoginAsync(owner);
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(s => s.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(closed, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
