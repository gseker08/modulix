using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kampanyanın hedef ürünleri, satış belgesi bağları ve fiyat listesi: mutlu yol, hata/doğrulama, tenant izolasyonu, yetki ve
/// tenant dışa aktarma/silme kapsamı.
/// </summary>
public class CampaignProductTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Products = "/api/marketing/campaign-products";
    private const string Documents = "/api/marketing/campaign-documents";
    private const string Campaigns = "/api/marketing/campaigns";

    private static readonly string[] CrmPermissions =
    [
        CrmModule.Permissions.ProductsRead, CrmModule.Permissions.ProductsWrite, CrmModule.Permissions.ProductCostsRead,
        CrmModule.Permissions.SalesDocumentsRead, CrmModule.Permissions.SalesDocumentsWrite,
        CrmModule.Permissions.PricesRead, CrmModule.Permissions.PricesWrite,
    ];

    private static readonly string[] MarketingPermissions = [CampaignsRead, CampaignsWrite, CampaignsAudience];

    [Fact]
    public async Task Links_are_added_listed_resolved_and_removed()
    {
        var (client, _) = await ManagerAsync();
        var world = await WorldAsync(client);
        var campaign = await CampaignAsync(client, "urunler");

        var product = await CreatedAsync<CampaignProductDto>(client, Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id));
        await CreatedAsync<CampaignDocumentDto>(client, Documents, new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: world.Document.Id));

        var references = await ReferencesAsync(client, campaign.Id);
        var linked = Assert.Single(references.Products);
        Assert.Equal((product.Id, world.Product.Id, "Ürün P-1", "P-1", "Selectable"), (linked.LinkId!.Value, linked.Id, linked.Label, linked.Code, linked.State));
        Assert.Equal((world.Document.Id, "Broşür", "Selectable"), (references.Documents[0].Id, references.Documents[0].Label, references.Documents[0].State));
        Assert.Null(references.PriceList);

        // Bağ güncellenmez, yalnız kaldırılır.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Products}/{product.Id}",
            new SaveCampaignProductRequest(product.Version, campaign.Id, world.Product.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Products}/{product.Id}?version={product.Version}")).StatusCode);
        Assert.Empty((await ReferencesAsync(client, campaign.Id)).Products);
    }

    [Fact]
    public async Task Price_list_is_selected_changed_kept_and_cleared()
    {
        var (client, _) = await ManagerAsync();
        var world = await WorldAsync(client);
        var other = await PublishedListAsync(client, world.Product.Id, "İkinci liste", null);
        var campaign = await CampaignAsync(client, "fiyat");

        campaign = await SavedAsync(client, campaign, world.PriceList.Id);
        Assert.Equal(world.PriceList.Id, campaign.PriceListId);
        campaign = await SavedAsync(client, campaign, other.Id);
        Assert.Equal("İkinci liste", (await ReferencesAsync(client, campaign.Id)).PriceList!.Label);

        // Sonradan arşivlenen liste değiştirilmedikçe kaydı kilitlemez.
        await OkAsync(await client.PutAsJsonAsync($"/api/crm/price-lists/{other.Id}",
            new SavePriceListRequest(other.Name, other.Currency, other.Scope, ValidFrom: other.ValidFrom, ValidTo: other.ValidTo, Status: "Archived", TierMethod: other.TierMethod, Version: other.Version)));
        campaign = await SavedAsync(client, campaign, other.Id);
        Assert.Equal("Inactive", (await ReferencesAsync(client, campaign.Id)).PriceList!.State);

        campaign = await SavedAsync(client, campaign, null);
        Assert.Null(campaign.PriceListId);
    }

    [Fact]
    public async Task Duplicates_inactive_targets_and_archived_campaigns_are_rejected()
    {
        var (client, _) = await ManagerAsync();
        var world = await WorldAsync(client);
        var campaign = await CampaignAsync(client, "ret");
        var product = await CreatedAsync<CampaignProductDto>(client, Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id));

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id))).StatusCode);

        var draft = await CreatedAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("P-2", "Taslak ürün", world.UnitId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: draft.Id))).StatusCode);

        var archivedDocument = await CreatedAsync<SalesDocumentDto>(client, "/api/crm/sales-documents", new SaveSalesDocumentRequest("Eski broşür"));
        await OkAsync(await client.PutAsJsonAsync($"/api/crm/sales-documents/{archivedDocument.Id}",
            new SaveSalesDocumentRequest("Eski broşür", Status: "Archived", Version: archivedDocument.Version)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Documents, new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: archivedDocument.Id))).StatusCode);

        var unpublished = await CreatedAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Taslak liste"));
        var expired = await PublishedListAsync(client, world.Product.Id, "Eski liste", DateTimeOffset.UtcNow.AddDays(-1));
        foreach (var list in new[] { unpublished.Id, expired.Id, Guid.NewGuid() })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(client, campaign, list)).StatusCode);
        }

        campaign = (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!;
        await OkAsync(await client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/archive", new SegmentActionRequest(campaign.Version)));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Documents, new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: world.Document.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Products}/{product.Id}?version={product.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(client, campaign, world.PriceList.Id)).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_reach_the_campaign_or_link_foreign_records()
    {
        var (a, _) = await ManagerAsync();
        var (b, _) = await ManagerAsync();
        var worldA = await WorldAsync(a);
        var worldB = await WorldAsync(b);
        var campaignA = await CampaignAsync(a, "a-kampanya");
        var campaignB = await CampaignAsync(b, "b-kampanya");

        Assert.False((await a.PostAsJsonAsync(Products, new SaveCampaignProductRequest(CampaignId: campaignB.Id, ProductId: worldA.Product.Id))).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"{Campaigns}/{campaignB.Id}/references")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.PostAsJsonAsync(Products, new SaveCampaignProductRequest(CampaignId: campaignA.Id, ProductId: worldB.Product.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.PostAsJsonAsync(Documents, new SaveCampaignDocumentRequest(CampaignId: campaignA.Id, SalesDocumentId: worldB.Document.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(a, campaignA, worldB.PriceList.Id)).StatusCode);
        Assert.Empty((await ReferencesAsync(b, campaignB.Id)).Products);
    }

    [Fact]
    public async Task Write_permission_and_crm_read_permissions_are_enforced()
    {
        var (manager, tenant) = await ManagerAsync();
        var world = await WorldAsync(manager);
        var campaign = await CampaignAsync(manager, "yetki");
        var link = await CreatedAsync<CampaignProductDto>(manager, Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id));
        await CreatedAsync<CampaignDocumentDto>(manager, Documents, new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: world.Document.Id));
        campaign = await SavedAsync(manager, campaign, world.PriceList.Id);

        var reader = await UserClientAsync(tenant, [CampaignsRead, .. CrmPermissions]);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Products}/{link.Id}?version={link.Version}")).StatusCode);

        var noCrm = await UserClientAsync(tenant, MarketingPermissions);
        var references = await ReferencesAsync(noCrm, campaign.Id);
        foreach (var reference in new[] { references.Products[0], references.Documents[0], references.PriceList! })
        {
            Assert.Equal(("Unavailable", null, null), (reference.State, reference.Label, reference.Code));
        }

        var second = await CampaignAsync(noCrm, "yetkisiz");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await noCrm.PostAsJsonAsync(Products, new SaveCampaignProductRequest(CampaignId: second.Id, ProductId: world.Product.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await noCrm.PostAsJsonAsync(Documents, new SaveCampaignDocumentRequest(CampaignId: second.Id, SalesDocumentId: world.Document.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutAsync(noCrm, second, world.PriceList.Id)).StatusCode);
    }

    [Fact]
    public async Task Deleting_the_campaign_removes_its_links()
    {
        var (client, tenant) = await ManagerAsync();
        var world = await WorldAsync(client);
        var campaign = await CampaignAsync(client, "silinecek");
        await CreatedAsync<CampaignProductDto>(client, Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id));
        await CreatedAsync<CampaignDocumentDto>(client, Documents, new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: world.Document.Id));
        Assert.Equal((1, 1), await CountsAsync(tenant.Id));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Campaigns}/{campaign.Id}?version={campaign.Version}")).StatusCode);

        Assert.Equal((0, 0), await CountsAsync(tenant.Id));
    }

    [Fact]
    public async Task Tenant_export_and_delete_cover_the_link_tables()
    {
        var (client, tenant) = await ManagerAsync();
        var world = await WorldAsync(client);
        var campaign = await CampaignAsync(client, "aktarim");
        await CreatedAsync<CampaignProductDto>(client, Products, new SaveCampaignProductRequest(CampaignId: campaign.Id, ProductId: world.Product.Id));
        await CreatedAsync<CampaignDocumentDto>(client, Documents, new SaveCampaignDocumentRequest(CampaignId: campaign.Id, SalesDocumentId: world.Document.Id));
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

            var exported = await transfer.ExportAsync(tenant.Id, directory, CancellationToken.None);
            Assert.Contains(exported.Tables, t => t is { Schema: "marketing", Table: "CampaignProducts", Rows: 1 });
            Assert.Contains(exported.Tables, t => t is { Schema: "marketing", Table: "CampaignDocuments", Rows: 1 });

            var deleted = await transfer.DeleteAsync(tenant.Id, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t is { Schema: "marketing", Table: "CampaignProducts", Rows: 1 });
            Assert.Contains(deleted.Tables, t => t is { Schema: "marketing", Table: "CampaignDocuments", Rows: 1 });
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // ---- Yardımcılar ----

    private sealed record World(ProductDto Product, Guid UnitId, SalesDocumentDto Document, PriceListDto PriceList);

    private static async Task<World> WorldAsync(HttpClient client)
    {
        var unit = await CreatedAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        var product = await CreatedAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("P-1", "Ürün P-1", unit.Id, Status: "Active"));
        var document = await CreatedAsync<SalesDocumentDto>(client, "/api/crm/sales-documents", new SaveSalesDocumentRequest("Broşür"));
        return new World(product, unit.Id, document, await PublishedListAsync(client, product.Id, "Liste", null));
    }

    private static async Task<PriceListDto> PublishedListAsync(HttpClient client, Guid productId, string name, DateTimeOffset? validTo)
    {
        DateTimeOffset? validFrom = validTo?.AddDays(-30);
        var list = await CreatedAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest(name, ValidFrom: validFrom, ValidTo: validTo));
        await OkAsync(await client.PostAsJsonAsync("/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, productId, 1m, 100m)));
        list = (await client.GetFromJsonAsync<PriceListDto>($"/api/crm/price-lists/{list.Id}"))!;
        var response = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, ValidFrom: list.ValidFrom, ValidTo: list.ValidTo, Status: "Published", TierMethod: list.TierMethod, Version: list.Version));
        await OkAsync(response);
        return (await response.Content.ReadFromJsonAsync<PriceListDto>())!;
    }

    private static Task<CampaignDto> CampaignAsync(HttpClient client, string code) =>
        CreatedAsync<CampaignDto>(client, Campaigns,
            new SaveCampaignRequest(Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, CampaignDto c, Guid? priceListId) =>
        client.PutAsJsonAsync($"{Campaigns}/{c.Id}", new SaveCampaignRequest(
            c.Version, c.Code, c.Name, c.Description, c.Target, c.Channel, c.RecipientRule, c.RecipientRole, c.MaxPerTarget, c.StartsOn, c.EndsOn, c.OwnerId,
            PriceListId: priceListId));

    private static async Task<CampaignDto> SavedAsync(HttpClient client, CampaignDto campaign, Guid? priceListId)
    {
        var response = await PutAsync(client, campaign, priceListId);
        await OkAsync(response);
        return (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
    }

    private static async Task<CampaignReferencesDto> ReferencesAsync(HttpClient client, Guid campaignId)
    {
        var response = await client.GetAsync($"{Campaigns}/{campaignId}/references");
        await OkAsync(response);
        return (await response.Content.ReadFromJsonAsync<CampaignReferencesDto>())!;
    }

    private static async Task OkAsync(HttpResponseMessage response) =>
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.RequestUri}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");

    private static async Task<T> CreatedAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(int Products, int Documents)> CountsAsync(Guid tenantId) =>
        (await factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM [marketing].[CampaignProducts] WHERE [TenantId] = @t", ("@t", tenantId)),
            await factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM [marketing].[CampaignDocuments] WHERE [TenantId] = @t", ("@t", tenantId)));

    private async Task<(HttpClient Client, Modulix.Core.Platform.Tenant Tenant)> ManagerAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        return (await UserClientAsync(tenant, [.. MarketingPermissions, .. CrmPermissions]), tenant);
    }

    private async Task<HttpClient> UserClientAsync(Modulix.Core.Platform.Tenant tenant, string[] permissions)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, RecordScope.All, user);
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
