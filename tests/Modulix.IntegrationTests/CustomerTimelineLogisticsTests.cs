using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Müşteri zaman çizelgesinin lojistik kaynakları (ADR-0053, dilim 2f): müşterinin taşıma talepleri ve sevkiyatları CRM kayıtlarıyla aynı akışta
/// görünür. Mutlu yol (satır, sıralama, kaynak süzgeci, sayfalama, açık iş sayısı), başka müşterinin kaydı gelmez ve geçersiz kaynak reddedilir,
/// tenant izolasyonu, izin ve modül kapalıyken kaynak yok.
/// </summary>
public class CustomerTimelineLogisticsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string RequestSource = "logistics.transport-requests";
    private const string ShipmentSource = "logistics.shipments";
    private const string Requests = "/api/records/" + LogisticsAccess.TransportRequestEntityKey;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Timeline_includes_the_customers_requests_and_shipments_newest_first_with_open_counts_and_source_filter()
    {
        var (_, admin, _) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Taşıtan A.Ş.");

        var approvedRequest = await PostRequestAsync(client, company.PartyId!.Value, "İstanbul", "Ankara");
        var approved = await ApproveAsync(client, approvedRequest);
        var shipmentId = Guid.Parse(approved.Values["shipmentId"]!.GetValue<string>());
        var pending = await PostRequestAsync(client, company.PartyId!.Value, "İzmir", "Bursa");

        // Başka müşterinin talebi çizelgeye girmez.
        var other = await CreateCompanyAsync(client, "Başka Ltd.");
        await PostRequestAsync(client, other.PartyId!.Value, "Adana", "Mersin");

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(RequestSource, timeline.Sources);
        Assert.Contains(ShipmentSource, timeline.Sources);
        Assert.Equal([LogisticsAccess.TransportRequestEntityKey, LogisticsAccess.ShipmentEntityKey, LogisticsAccess.TransportRequestEntityKey],
            timeline.Items.Select(i => i.EntityKey));
        Assert.Equal([pending.Id, shipmentId, approvedRequest.Id], timeline.Items.Select(i => i.RecordId));
        Assert.Equal("İzmir → Bursa", timeline.Items[0].Title);
        Assert.Equal("new", timeline.Items[0].Status);
        Assert.Equal("İstanbul → Ankara", timeline.Items[1].Title);
        Assert.Equal("pending", timeline.Items[1].Status);
        Assert.Equal("approved", timeline.Items[2].Status);

        // Açık iş: karar bekleyen talep ve teslime ulaşmamış sevkiyat.
        var summary = (await client.GetFromJsonAsync<CustomerTimelineSummaryDto>($"/api/crm/companies/{company.Id}/timeline/summary"))!;
        Assert.Equal(1, Assert.Single(summary.Open, o => o.Source == RequestSource).Count);
        Assert.Equal(1, Assert.Single(summary.Open, o => o.Source == ShipmentSource).Count);

        // Kaynak süzgeci ve imleçli sayfalama.
        var onlyShipments = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?sources={ShipmentSource}"))!;
        Assert.Equal(shipmentId, Assert.Single(onlyShipments.Items).RecordId);
        var first = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=1"))!;
        var before = Uri.EscapeDataString(first.NextBefore!.Value.ToString("O", CultureInfo.InvariantCulture));
        var second = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=1&before={before}"))!;
        Assert.Equal(shipmentId, Assert.Single(second.Items).RecordId);
    }

    [Fact]
    public async Task Timeline_is_empty_for_a_customer_without_transport_and_rejects_invalid_filters()
    {
        var (_, admin, _) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Taşımasız A.Ş.");

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(RequestSource, timeline.Sources);
        Assert.Contains(ShipmentSource, timeline.Sources);
        Assert.Empty(timeline.Items);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/crm/companies/{company.Id}/timeline?sources=logistics.nope")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync($"{Requests}?createdBefore=not-a-time")).StatusCode);
    }

    [Fact]
    public async Task Timeline_never_shows_another_tenants_transport()
    {
        var (_, adminA, _) = await TenantWithAdminAsync();
        var (_, adminB, _) = await TenantWithAdminAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var companyA = await CreateCompanyAsync(clientA, "A Tenant A.Ş.");
        await PostRequestAsync(clientA, companyA.PartyId!.Value, "İstanbul", "Ankara");
        var companyB = await CreateCompanyAsync(clientB, "B Tenant A.Ş.");

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/companies/{companyA.Id}/timeline")).StatusCode);
        var own = (await clientB.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{companyB.Id}/timeline"))!;
        Assert.Contains(RequestSource, own.Sources);
        Assert.Empty(own.Items);

        // Depo süzgeci de başka tenant'ın müşterisine uzanmaz.
        Assert.Empty((await clientB.GetFromJsonAsync<RecordPageResponse>($"{Requests}?customerPartyId={companyA.PartyId}"))!.Items);
    }

    [Fact]
    public async Task Timeline_logistics_sources_follow_permission_and_closed_module()
    {
        var (tenant, admin, operatingId) = await TenantWithAdminAsync();
        using var adminClient = await LoginAsync(admin);
        var company = await CreateCompanyAsync(adminClient, "Yetki A.Ş.");
        var request = await PostRequestAsync(adminClient, company.PartyId!.Value, "İstanbul", "Ankara");
        var shipmentId = Guid.Parse((await ApproveAsync(adminClient, request)).Values["shipmentId"]!.GetValue<string>());

        // Lojistik izni yok: kaynak da satır da yok.
        var crmOnly = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(crmOnly.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead], Scope.All, crmOnly);
        using var crmOnlyClient = await LoginAsync(crmOnly);
        var without = (await crmOnlyClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(without.Sources, s => s.StartsWith("logistics.", StringComparison.Ordinal));
        Assert.Empty(without.Items);

        // Yalnız sevkiyat okuma izni: yalnız o kaynak.
        var reader = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(reader.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ShipmentsRead], Scope.All, reader);
        using var readerClient = await LoginAsync(reader);
        var visible = (await readerClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Equal([ShipmentSource], visible.Sources.Where(s => s.StartsWith("logistics.", StringComparison.Ordinal)));
        Assert.Equal([shipmentId], visible.Items.Select(i => i.RecordId));

        // Yalnız taşıma talebi okuma izni: yalnız talep kaynağı.
        var requester = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(requester.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, LogisticsAccess.RequestsRead], Scope.All, requester);
        using var requesterClient = await LoginAsync(requester);
        var requestsOnly = (await requesterClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Equal([RequestSource], requestsOnly.Sources.Where(s => s.StartsWith("logistics.", StringComparison.Ordinal)));
        Assert.Equal([request.Id], requestsOnly.Items.Select(i => i.RecordId));

        // Modül kapalıyken kaynaklar ve satırlar kaybolur.
        await factory.SetModuleAsync(tenant.Id, LogisticsAccess.ModuleKey, enabled: false);
        var closed = (await adminClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(closed.Sources, s => s.StartsWith("logistics.", StringComparison.Ordinal));
        Assert.DoesNotContain(closed.Items, i => i.EntityKey.StartsWith("logistics.", StringComparison.Ordinal));
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin, Guid OperatingCompanyId)> TenantWithAdminAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, LogisticsAccess.ModuleKey, enabled: true);
        var operating = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (tenant, admin, operating.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.NotNull(company.PartyId);
        return company;
    }

    private static async Task<RecordResponse> PostRequestAsync(HttpClient client, Guid customer, string from, string to)
    {
        var response = await client.PostAsJsonAsync(Requests, new RecordWriteRequest(new JsonObject
        {
            ["customerPartyId"] = customer.ToString(),
            ["pickupCity"] = from,
            ["deliveryCity"] = to,
            ["pickupDate"] = Iso(Today.AddDays(1)),
            ["cargoDescription"] = "Palet",
        }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> ApproveAsync(HttpClient client, RecordResponse request)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
