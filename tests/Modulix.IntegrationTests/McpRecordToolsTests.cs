using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Orders;
using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Support;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using Modulix.Shared.Support;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// MCP kayıt araçları (ADR-0047 Ek A): list_record_types, search_records, get_record. Mutlu yol (CRM, Lojistik), modül/izin/kapsam/hassas alan
/// süzgeci, tenant izolasyonu, argüman doğrulaması, bağlam izolasyonu (paralel çağrılar), denetim kaydı ve salt okunur tenant bayrağı.
/// </summary>
public sealed class McpRecordToolsTests : IClassFixture<ModulixApiFactory>
{
    private const string Keys = "/api/account/access-keys";
    private const string Mcp = "/api/mcp";
    private const string SettingKey = "core.ai-connector.enabled";
    private const int AiToolCalled = 22;

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public McpRecordToolsTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("public-url", builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    // ---- 1. CRM mutlu yol ----

    [Fact]
    public async Task Crm_company_is_found_by_search_and_returned_by_get_with_values()
    {
        var s = await StartAsync();
        string name = $"Arama Firma {Guid.NewGuid():N}"[..28];
        CompanyDto company = await CreateCompanyAsync(s.Admin, name);

        var search = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "crm.company", ["search"] = name });
        Assert.False(search.IsError, search.Text);
        JsonNode found = Assert.Single(Records(search.Json!));
        Assert.Equal(company.Id.ToString(), Prop(found, "id")!.GetValue<string>());
        Assert.Equal(name, Prop(Prop(found, "values")!, "name")!.GetValue<string>());

        var get = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = "crm.company", ["id"] = company.Id.ToString() });
        Assert.False(get.IsError, get.Text);
        Assert.Equal(name, Prop(Prop(get.Json!, "values")!, "name")!.GetValue<string>());
        Assert.Equal("crm.company", Prop(get.Json!, "type")!.GetValue<string>());
    }

    // ADR-0075: açık türde get_record "Görüntüledi" satırını AI kaynağıyla yazar; arama yazmaz.
    [Fact]
    public async Task Get_record_is_audited_as_an_ai_view_when_the_type_is_open()
    {
        var s = await StartAsync();
        CompanyDto company = await CreateCompanyAsync(s.Admin, $"Okuma {Guid.NewGuid():N}"[..20]);
        var saved = await s.Admin.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { ["crm.audit.viewed"] = new("crm.company", 0) }));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "crm.company" });
        var get = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = "crm.company", ["id"] = company.Id.ToString() });
        Assert.False(get.IsError, get.Text);

        using var scope = factory.OpenScope(s.Tenant.Id);
        var view = Assert.Single(await scope.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Persistence.ModulixDbContext>()
            .AuditLog.Where(a => a.RecordId == company.Id && a.Action == Modulix.Core.Records.AuditAction.Viewed).ToListAsync());
        Assert.Equal(ExecutionSource.AiTool, view.Source);
    }

    // ---- 2. Lojistik mutlu yol ----

    [Fact]
    public async Task Logistics_transport_request_is_found_by_search_when_module_is_enabled()
    {
        var s = await StartAsync(modules: ["crm", "logistics", "fleet"]);
        var customer = await PostRecordAsync(s.Admin, "/api/records/core.party",
            new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        var request = await PostRecordAsync(s.Admin, "/api/records/logistics.transport-request", new JsonObject
        {
            ["customerPartyId"] = customer.Id.ToString(),
            ["pickupCity"] = "Ankara",
            ["deliveryCity"] = "İzmir",
            ["pickupDate"] = DateTime.UtcNow.Date.AddDays(2).ToString("yyyy-MM-dd"),
            ["cargoDescription"] = "24 palet gıda",
            ["weightKg"] = 12_000,
        });

        var search = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "logistics.transport-request" });
        Assert.False(search.IsError, search.Text);
        Assert.Contains(Records(search.Json!), r => Prop(r, "id")!.GetValue<string>() == request.Id.ToString());
    }

    // ---- 2b. Genişletilen türler (ADR-0047 dilim 6) ----

    private static readonly string[] AllModules = ["crm", "logistics", "fleet", "support", "orders", "warehouse", "marketing"];

    private static readonly string[] AddedTypes =
    [
        "crm.quote", "crm.product", "crm.competitor", "logistics.trip", "logistics.lane", "orders.order", "orders.delivery",
        "warehouse.stock-item", "warehouse.facility", "fleet.vehicle", "fleet.maintenance", "marketing.campaign", "support.ticket",
    ];

    [Fact]
    public async Task Added_types_are_listed_only_when_their_module_is_enabled_and_readable()
    {
        var s = await StartAsync();
        var before = await CallAsync(s.Keyed, s.Key, "list_record_types", new JsonObject());
        string[] crmOnly = TypeKeys(before.Json!);
        Assert.Contains("crm.quote", crmOnly);
        Assert.DoesNotContain(crmOnly, t => !t.StartsWith("crm.", StringComparison.Ordinal));

        foreach (string module in AllModules)
        {
            await factory.SetModuleAsync(s.Tenant.Id, module, enabled: true);
        }

        var all = await CallAsync(s.Keyed, s.Key, "list_record_types", new JsonObject());
        // Eklenen her tür listede.
        Assert.Subset(TypeKeys(all.Json!).ToHashSet(), AddedTypes.ToHashSet());

        var (_, key) = await MemberKeyAsync(s, [LeadsRead], Scope.All);
        var limited = await CallAsync(s.Keyed, key, "list_record_types", new JsonObject());
        Assert.Empty(TypeKeys(limited.Json!).Intersect(AddedTypes));
    }

    [Fact]
    public async Task Added_crm_records_are_found_by_search_and_get()
    {
        var s = await StartAsync();
        ProductDto product = await CreateProductAsync(s.Admin);
        var competitor = await s.Admin.PostAsJsonAsync("/api/crm/competitors", new SaveCompetitorRequest($"Rakip {Guid.NewGuid():N}"[..20]));
        Assert.True(competitor.StatusCode == HttpStatusCode.Created, await competitor.Content.ReadAsStringAsync());

        await AssertSearchAndGetAsync(s, "crm.product", product.Id);
        await AssertSearchAndGetAsync(s, "crm.competitor", (await competitor.Content.ReadFromJsonAsync<CompetitorDto>())!.Id);
    }

    [Fact]
    public async Task Added_operation_records_are_found_by_search_and_get()
    {
        var s = await StartAsync(modules: ["crm", "logistics", "fleet", "warehouse", "marketing"]);
        var customer = await PostRecordAsync(s.Admin, "/api/records/core.party", new JsonObject
        {
            ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10], ["relationshipRoles"] = new JsonArray("musteri"),
        });
        var lane = await PostRecordAsync(s.Admin, "/api/records/logistics.lane", new JsonObject
        {
            ["partyId"] = customer.Id.ToString(), ["role"] = "customer", ["originCity"] = "Bursa", ["destinationCity"] = "Ankara",
        });
        var facility = await PostRecordAsync(s.Admin, "/api/records/warehouse.facility",
            new JsonObject { ["code"] = "ANT", ["name"] = "Mersin Antrepo", ["countryCode"] = "TR" });
        var vehicle = await PostRecordAsync(s.Admin, "/api/records/fleet.vehicle", new JsonObject { ["plate"] = "34MCP001" });
        var campaign = await s.Admin.PostAsJsonAsync("/api/marketing/campaigns", new SaveCampaignRequest(
            Code: "MCP-1", Name: "Bahar kampanyası", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact", CostCurrency: "EUR"));
        Assert.True(campaign.StatusCode == HttpStatusCode.Created, await campaign.Content.ReadAsStringAsync());

        await AssertSearchAndGetAsync(s, "logistics.lane", lane.Id);
        await AssertSearchAndGetAsync(s, "warehouse.facility", facility.Id);
        await AssertSearchAndGetAsync(s, "fleet.vehicle", vehicle.Id);
        await AssertSearchAndGetAsync(s, "marketing.campaign", (await campaign.Content.ReadFromJsonAsync<CampaignDto>())!.Id);

        // Başka firmanın anahtarı yeni türlerde de kaydı göremez.
        var other = await StartAsync(modules: ["warehouse"]);
        var get = await CallAsync(other.Keyed, other.Key, "get_record", new JsonObject { ["type"] = "warehouse.facility", ["id"] = facility.Id.ToString() });
        Assert.True(get.IsError);
        Assert.DoesNotContain("Mersin Antrepo", get.Text, StringComparison.Ordinal);
        var search = await CallAsync(other.Keyed, other.Key, "search_records", new JsonObject { ["type"] = "warehouse.facility" });
        Assert.False(search.IsError, search.Text);
        Assert.Empty(Records(search.Json!));
    }

    // Teslimat satırı doğrudan veritabanına eklenir: genel uçtan oluşturulamaz, planlama akışı devir teslim ister ve burada yalnız okuma sınanır.
    [Fact]
    public async Task Own_scope_member_sees_only_own_orders_and_their_deliveries()
    {
        var s = await StartAsync(modules: ["crm", "orders"]);
        CompanyDto company = await CreateCompanyAsync(s.Admin, $"Sipariş {Guid.NewGuid():N}"[..20]);
        OrderDto others = await CreateOrderAsync(s.Admin, company.Id);
        var (client, key) = await MemberKeyAsync(s,
            [CompaniesRead, CompaniesWrite, QuotesRead, QuotesWrite, QuotesPresent, QuotesRecordDecision, QuotesManualPrice,
             OrdersModule.Permissions.OrdersRead, OrdersModule.Permissions.OrdersCreate, OrdersModule.Permissions.OrdersWrite, OrdersModule.Permissions.FinancialsRead],
            Scope.Own);
        CompanyDto ownCompany = await CreateCompanyAsync(client, $"Kendi {Guid.NewGuid():N}"[..20]);
        OrderDto own = await CreateOrderAsync(client, ownCompany.Id);
        Guid othersDelivery = await AddDeliveryAsync(s.Tenant.Id, others.Id);
        Guid ownDelivery = await AddDeliveryAsync(s.Tenant.Id, own.Id);

        foreach (var (type, visible, hidden) in new[] { ("orders.order", own.Id, others.Id), ("orders.delivery", ownDelivery, othersDelivery) })
        {
            var search = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = type });
            Assert.False(search.IsError, search.Text);
            Assert.Equal([visible.ToString()], Records(search.Json!).Select(r => Prop(r, "id")!.GetValue<string>()));
            var get = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = type, ["id"] = visible.ToString() });
            Assert.False(get.IsError, get.Text);
            var denied = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = type, ["id"] = hidden.ToString() });
            Assert.True(denied.IsError);
        }
    }

    [Fact]
    public async Task Own_scope_member_sees_only_own_quotes()
    {
        var s = await StartAsync();
        CompanyDto company = await CreateCompanyAsync(s.Admin, $"Teklif {Guid.NewGuid():N}"[..20]);
        string othersTitle = $"Başkasının {Guid.NewGuid():N}"[..24];
        QuoteDto others = await CreateQuoteAsync(s.Admin, company.Id, othersTitle);
        var (client, key) = await MemberKeyAsync(s, [CompaniesRead, CompaniesWrite, QuotesRead, QuotesWrite], Scope.Own);
        CompanyDto ownCompany = await CreateCompanyAsync(client, $"Kendi {Guid.NewGuid():N}"[..20]);
        QuoteDto own = await CreateQuoteAsync(client, ownCompany.Id, "Kendi teklifim");

        var search = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "crm.quote" });
        Assert.False(search.IsError, search.Text);
        Assert.Equal([own.Id.ToString()], Records(search.Json!).Select(r => Prop(r, "id")!.GetValue<string>()));
        var get = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = "crm.quote", ["id"] = own.Id.ToString() });
        Assert.False(get.IsError, get.Text);
        var denied = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = "crm.quote", ["id"] = others.Id.ToString() });
        Assert.True(denied.IsError);
        Assert.DoesNotContain(othersTitle, denied.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sensitive_product_cost_is_not_returned_without_the_cost_permission()
    {
        var s = await StartAsync();
        ProductDto product = await CreateProductAsync(s.Admin, cost: 4321m);
        var (_, clerkKey) = await MemberKeyAsync(s, [ProductsRead], Scope.All);

        var get = await CallAsync(s.Keyed, clerkKey, "get_record", new JsonObject { ["type"] = "crm.product", ["id"] = product.Id.ToString() });
        Assert.False(get.IsError, get.Text);
        JsonNode values = Prop(get.Json!, "values")!;
        Assert.Null(Prop(values, "cost"));
        Assert.Null(Prop(values, "standardCost"));
        var search = await CallAsync(s.Keyed, clerkKey, "search_records", new JsonObject { ["type"] = "crm.product" });
        Assert.All(Records(search.Json!), r => Assert.Null(Prop(Prop(r, "values")!, "cost")));

        var adminGet = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = "crm.product", ["id"] = product.Id.ToString() });
        Assert.NotNull(Prop(Prop(adminGet.Json!, "values")!, "cost"));
    }

    // ---- 2c. Destek talebi: başvuran bilgisi ayrı izne bağlı ----

    [Fact]
    public async Task Support_ticket_is_found_and_returned_with_reporter_fields_but_without_internal_notes()
    {
        var s = await StartAsync(modules: ["support"]);
        string email = NewReporterAddress();
        TicketDto ticket = await CreateTicketAsync(s.Admin, email);
        string note = $"ICNOT{Guid.NewGuid():N}";
        var added = await s.Admin.PostAsJsonAsync($"/api/support/tickets/{ticket.Id}/messages", new AddTicketMessageRequest("note", note));
        Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync());
        // Not gerçekten kayıtlı; aşağıdaki yokluk denetimi boşa geçmez.
        Assert.Contains(note, await s.Admin.GetStringAsync($"/api/support/tickets/{ticket.Id}/messages"), StringComparison.Ordinal);

        await AssertSearchAndGetAsync(s, "support.ticket", ticket.Id);
        var search = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "support.ticket", ["search"] = email });
        Assert.False(search.IsError, search.Text);
        Assert.Single(Records(search.Json!));
        var get = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = "support.ticket", ["id"] = ticket.Id.ToString() });
        Assert.False(get.IsError, get.Text);
        JsonNode values = Prop(get.Json!, "values")!;
        Assert.Equal(ReporterName, Prop(values, "reporterName")!.GetValue<string>());
        Assert.Equal(email, Prop(values, "reporterEmail")!.GetValue<string>());
        Assert.Equal(ReporterPhone, Prop(values, "reporterPhone")!.GetValue<string>());
        Assert.Equal(TicketDescription, Prop(values, "description")!.GetValue<string>());
        Assert.DoesNotContain(note, get.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(note, search.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Support_reporter_fields_are_hidden_without_the_reporter_permission()
    {
        var s = await StartAsync(modules: ["support"]);
        string email = NewReporterAddress();
        TicketDto ticket = await CreateTicketAsync(s.Admin, email);
        var (_, key) = await MemberKeyAsync(s, [SupportModule.Permissions.TicketsRead], Scope.All);

        var get = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = "support.ticket", ["id"] = ticket.Id.ToString() });
        Assert.False(get.IsError, get.Text);
        var search = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "support.ticket" });
        Assert.False(search.IsError, search.Text);
        Assert.Single(Records(search.Json!));
        foreach (string text in new[] { get.Text, search.Text })
        {
            Assert.DoesNotContain(email, text, StringComparison.Ordinal);
        }

        foreach (JsonNode values in new[] { Prop(get.Json!, "values")!, Prop(Records(search.Json!).Single(), "values")! })
        {
            Assert.Null(Prop(values, "reporterName"));
            Assert.Null(Prop(values, "reporterEmail"));
            Assert.Null(Prop(values, "reporterPhone"));
        }

        // Arama ve süzgeç değeri ele vermez.
        var byEmail = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "support.ticket", ["search"] = email });
        Assert.False(byEmail.IsError, byEmail.Text);
        Assert.Empty(Records(byEmail.Json!));
        var filtered = await CallAsync(s.Keyed, key, "search_records",
            new JsonObject { ["type"] = "support.ticket", ["filters"] = new JsonObject { ["reporterEmail"] = email } });
        Assert.True(filtered.IsError, filtered.Text);

        // Başvuran adı ve telefonu da yanıtta yok ve aramada eşleşme vermez.
        foreach (string text in new[] { get.Text, search.Text })
        {
            Assert.DoesNotContain(ReporterName, text, StringComparison.Ordinal);
            Assert.DoesNotContain(ReporterPhone, text, StringComparison.Ordinal);
        }
        var byName = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "support.ticket", ["search"] = ReporterName });
        Assert.False(byName.IsError, byName.Text);
        Assert.Empty(Records(byName.Json!));
        var byPhone = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "support.ticket", ["search"] = ReporterPhone });
        Assert.False(byPhone.IsError, byPhone.Text);
        Assert.Empty(Records(byPhone.Json!));
        var filteredPhone = await CallAsync(s.Keyed, key, "search_records",
            new JsonObject { ["type"] = "support.ticket", ["filters"] = new JsonObject { ["reporterPhone"] = ReporterPhone } });
        Assert.True(filteredPhone.IsError, filteredPhone.Text);

        // Talep okuma izni olmayan üye türü hiç okuyamaz.
        var (_, outsiderKey) = await MemberKeyAsync(s, [LeadsRead], Scope.All);
        var denied = await CallAsync(s.Keyed, outsiderKey, "get_record", new JsonObject { ["type"] = "support.ticket", ["id"] = ticket.Id.ToString() });
        Assert.True(denied.IsError);
        Assert.DoesNotContain(TicketSubject, denied.Text, StringComparison.Ordinal);
        var deniedSearch = await CallAsync(s.Keyed, outsiderKey, "search_records", new JsonObject { ["type"] = "support.ticket" });
        Assert.True(deniedSearch.IsError);
        Assert.Null(deniedSearch.Json);
    }

    [Fact]
    public async Task Another_tenants_key_cannot_get_or_search_a_support_ticket()
    {
        var a = await StartAsync(modules: ["support"]);
        var b = await StartAsync(modules: ["support"]);
        string email = NewReporterAddress();
        TicketDto ticketB = await CreateTicketAsync(b.Admin, email);

        var get = await CallAsync(a.Keyed, a.Key, "get_record", new JsonObject { ["type"] = "support.ticket", ["id"] = ticketB.Id.ToString() });
        Assert.True(get.IsError);
        Assert.DoesNotContain(TicketSubject, get.Text, StringComparison.Ordinal);
        var search = await CallAsync(a.Keyed, a.Key, "search_records", new JsonObject { ["type"] = "support.ticket", ["search"] = email });
        Assert.False(search.IsError, search.Text);
        Assert.Empty(Records(search.Json!));
    }

    // ---- 3. list_record_types ve kapalı modül ----

    [Fact]
    public async Task List_record_types_declares_crm_and_hides_modules_that_are_not_enabled()
    {
        var s = await StartAsync();
        var list = await CallAsync(s.Keyed, s.Key, "list_record_types", new JsonObject());
        Assert.False(list.IsError, list.Text);
        string[] types = TypeKeys(list.Json!);
        Assert.Contains("crm.company", types);
        Assert.Contains("crm.lead", types);
        Assert.DoesNotContain(types, t => t.StartsWith("logistics.", StringComparison.Ordinal));

        var search = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "logistics.transport-request" });
        Assert.True(search.IsError);
        Assert.Null(search.Json);

        // Modül açılınca türler görünür.
        await factory.SetModuleAsync(s.Tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(s.Tenant.Id, "fleet", enabled: true);
        var again = await CallAsync(s.Keyed, s.Key, "list_record_types", new JsonObject());
        Assert.Contains("logistics.transport-request", TypeKeys(again.Json!));
    }

    // ---- 4. İzin ----

    [Fact]
    public async Task Member_without_read_permission_gets_tool_error_and_type_is_hidden()
    {
        var s = await StartAsync();
        CompanyDto company = await CreateCompanyAsync(s.Admin, $"Gizli {Guid.NewGuid():N}"[..20]);
        var (_, key) = await MemberKeyAsync(s, [LeadsRead], Scope.All);

        var list = await CallAsync(s.Keyed, key, "list_record_types", new JsonObject());
        string[] types = TypeKeys(list.Json!);
        Assert.DoesNotContain("crm.company", types);
        Assert.Contains("crm.lead", types);

        var search = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "crm.company" });
        Assert.True(search.IsError);
        Assert.Null(search.Json);
        var get = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = "crm.company", ["id"] = company.Id.ToString() });
        Assert.True(get.IsError);
        Assert.DoesNotContain(company.Name, get.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("crm.competitor")]
    [InlineData("warehouse.stock-item")]
    [InlineData("fleet.maintenance")]
    public async Task Member_without_read_permission_cannot_search_or_get_added_types(string type)
    {
        var s = await StartAsync(modules: ["crm", "warehouse", "fleet"]);
        string marker = $"Gizli {Guid.NewGuid():N}"[..20];
        Guid id;
        switch (type)
        {
            case "crm.competitor":
                var competitor = await s.Admin.PostAsJsonAsync("/api/crm/competitors", new SaveCompetitorRequest(marker));
                Assert.True(competitor.StatusCode == HttpStatusCode.Created, await competitor.Content.ReadAsStringAsync());
                id = (await competitor.Content.ReadFromJsonAsync<CompetitorDto>())!.Id;
                break;
            case "warehouse.stock-item":
                id = (await PostRecordAsync(s.Admin, "/api/records/warehouse.stock-item",
                    new JsonObject { ["code"] = "MCP-STK", ["name"] = marker, ["unitKey"] = "Piece" })).Id;
                break;
            default:
                var vehicle = await PostRecordAsync(s.Admin, "/api/records/fleet.vehicle", new JsonObject { ["plate"] = "34MCP002" });
                id = (await PostRecordAsync(s.Admin, "/api/records/fleet.maintenance", new JsonObject
                {
                    ["vehicleId"] = vehicle.Id.ToString(), ["performedOn"] = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd"), ["description"] = marker,
                })).Id;
                break;
        }

        // Kayıt yönetici anahtarıyla okunuyor; aşağıdaki ret yalnız izinden gelir.
        await AssertSearchAndGetAsync(s, type, id);
        var (_, key) = await MemberKeyAsync(s, [LeadsRead], Scope.All);

        var search = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = type });
        Assert.True(search.IsError);
        Assert.Null(search.Json);
        var get = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = type, ["id"] = id.ToString() });
        Assert.True(get.IsError);
        Assert.DoesNotContain(marker, get.Text, StringComparison.Ordinal);
    }

    // ---- 5. Kayıt kapsamı ----

    [Fact]
    public async Task Own_scope_member_does_not_see_other_users_company()
    {
        var s = await StartAsync();
        string othersName = $"Başkasının {Guid.NewGuid():N}"[..24];
        CompanyDto others = await CreateCompanyAsync(s.Admin, othersName);
        var (client, key) = await MemberKeyAsync(s, [CompaniesRead, CompaniesWrite], Scope.Own);
        string ownName = $"Benim {Guid.NewGuid():N}"[..20];
        CompanyDto own = await CreateCompanyAsync(client, ownName);

        var search = await CallAsync(s.Keyed, key, "search_records", new JsonObject { ["type"] = "crm.company" });
        Assert.False(search.IsError, search.Text);
        Assert.DoesNotContain(Records(search.Json!), r => Prop(r, "id")!.GetValue<string>() == others.Id.ToString());
        Assert.Contains(Records(search.Json!), r => Prop(r, "id")!.GetValue<string>() == own.Id.ToString());

        var get = await CallAsync(s.Keyed, key, "get_record", new JsonObject { ["type"] = "crm.company", ["id"] = others.Id.ToString() });
        Assert.True(get.IsError);
        Assert.DoesNotContain(othersName, get.Text, StringComparison.Ordinal);
    }

    // ---- 6. Hassas alan ----

    [Fact]
    public async Task Sensitive_amount_is_not_returned_without_the_amounts_permission()
    {
        var s = await StartAsync();
        CompanyDto company = await CreateCompanyAsync(s.Admin, $"Tutar {Guid.NewGuid():N}"[..20]);
        var created = await s.Admin.PostAsJsonAsync("/api/crm/opportunities",
            new SaveOpportunityRequest("Büyük iş", company.Id, Amount: 250_000m, Currency: "EUR", Probability: 60));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        OpportunityDto opportunity = (await created.Content.ReadFromJsonAsync<OpportunityDto>())!;

        var (_, clerkKey) = await MemberKeyAsync(s, [CompaniesRead, OpportunitiesRead], Scope.All);
        var get = await CallAsync(s.Keyed, clerkKey, "get_record", new JsonObject { ["type"] = "crm.opportunity", ["id"] = opportunity.Id.ToString() });
        Assert.False(get.IsError, get.Text);
        Assert.DoesNotContain("250000", get.Text, StringComparison.Ordinal);
        JsonNode values = Prop(get.Json!, "values")!;
        Assert.Null(Prop(values, "amount"));
        Assert.Null(Prop(values, "probability"));
        var search = await CallAsync(s.Keyed, clerkKey, "search_records", new JsonObject { ["type"] = "crm.opportunity" });
        Assert.DoesNotContain("250000", search.Text, StringComparison.Ordinal);

        // Yönetici anahtarı tutarı görür.
        var adminGet = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = "crm.opportunity", ["id"] = opportunity.Id.ToString() });
        Assert.Contains("250000", adminGet.Text, StringComparison.Ordinal);
    }

    // ---- 7. Tenant izolasyonu ----

    [Fact]
    public async Task Tenant_a_key_cannot_get_or_search_tenant_b_company()
    {
        var a = await StartAsync();
        var b = await StartAsync();
        string nameB = $"BFirma {Guid.NewGuid():N}"[..22];
        CompanyDto companyB = await CreateCompanyAsync(b.Admin, nameB);

        var get = await CallAsync(a.Keyed, a.Key, "get_record", new JsonObject { ["type"] = "crm.company", ["id"] = companyB.Id.ToString() });
        Assert.True(get.IsError);
        Assert.DoesNotContain(nameB, get.Text, StringComparison.Ordinal);

        var search = await CallAsync(a.Keyed, a.Key, "search_records", new JsonObject { ["type"] = "crm.company", ["search"] = nameB });
        Assert.False(search.IsError, search.Text);
        Assert.Empty(Records(search.Json!));
        Assert.DoesNotContain(nameB, search.Text, StringComparison.Ordinal);
    }

    // ---- 8. Argüman doğrulaması ----

    [Theory]
    [InlineData("core.tenant-setting")]
    [InlineData("crm.quote-line")]
    [InlineData("warehouse.stock-balance")]
    [InlineData("marketing.segment")]
    [InlineData("hr.employee")]
    [InlineData("accounting.invoice")]
    [InlineData("yok.boyle")]
    public async Task Undeclared_type_is_a_tool_error(string type)
    {
        var s = await StartAsync();
        var search = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = type });
        Assert.True(search.IsError);
        Assert.Contains("Bilinmeyen kayıt türü.", search.Text, StringComparison.Ordinal);
        var get = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = type, ["id"] = Guid.NewGuid().ToString() });
        Assert.True(get.IsError);
        Assert.Contains("Bilinmeyen kayıt türü.", get.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Page_size_is_clamped_and_invalid_page_or_id_are_errors()
    {
        var s = await StartAsync();
        var big = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "crm.company", ["pageSize"] = 500 });
        Assert.False(big.IsError, big.Text);
        Assert.Equal(50, Prop(big.Json!, "pageSize")!.GetValue<int>());

        var page0 = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "crm.company", ["page"] = 0 });
        Assert.True(page0.IsError);

        var badId = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = "crm.company", ["id"] = "guid-degil" });
        Assert.True(badId.IsError);
    }

    // ---- 9. Bağlam izolasyonu ----

    [Fact]
    public async Task Alternating_and_parallel_calls_never_leak_between_tenants()
    {
        var a = await StartAsync();
        var b = await StartAsync();
        string nameA = $"AAA Ortak {Guid.NewGuid():N}"[..24];
        string nameB = $"BBB Ortak {Guid.NewGuid():N}"[..24];
        await CreateCompanyAsync(a.Admin, nameA);
        await CreateCompanyAsync(b.Admin, nameB);
        var args = new Func<JsonObject>(() => new JsonObject { ["type"] = "crm.company", ["pageSize"] = 50 });

        // Sıralı, dönüşümlü.
        for (int i = 0; i < 5; i++)
        {
            Assert.Contains(nameA, (await CallAsync(a.Keyed, a.Key, "search_records", args())).Text, StringComparison.Ordinal);
            Assert.DoesNotContain(nameB, (await CallAsync(a.Keyed, a.Key, "search_records", args())).Text, StringComparison.Ordinal);
            Assert.Contains(nameB, (await CallAsync(b.Keyed, b.Key, "search_records", args())).Text, StringComparison.Ordinal);
            Assert.DoesNotContain(nameA, (await CallAsync(b.Keyed, b.Key, "search_records", args())).Text, StringComparison.Ordinal);
        }

        // Paralel.
        var tasks = new List<Task<(bool IsA, ToolReply Reply)>>();
        for (int i = 0; i < 10; i++)
        {
            tasks.Add(RunAsync(true, a));
            tasks.Add(RunAsync(false, b));
        }

        foreach ((bool isA, ToolReply reply) in await Task.WhenAll(tasks))
        {
            Assert.False(reply.IsError, reply.Text);
            Assert.Contains(isA ? nameA : nameB, reply.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(isA ? nameB : nameA, reply.Text, StringComparison.Ordinal);
        }

        async Task<(bool, ToolReply)> RunAsync(bool isA, Started s) =>
            (isA, await CallAsync(s.Keyed, s.Key, "search_records", args()));
    }

    // ---- 10. Denetim ----

    [Fact]
    public async Task Calls_are_audited_with_tool_and_result_but_without_the_search_text()
    {
        var s = await StartAsync();
        string secret = $"gizliarama{Guid.NewGuid():N}"[..24];
        string baselineSql = "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Action = @a AND Changes LIKE '%' + @x + '%'";

        var ok = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "crm.company", ["search"] = secret });
        Assert.False(ok.IsError, ok.Text);
        var bad = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = "crm.quote-line", ["search"] = secret });
        Assert.True(bad.IsError);

        Assert.True(await CountAsync(s.Tenant.Id, baselineSql, "search_records") >= 2);
        Assert.True(await CountAsync(s.Tenant.Id, baselineSql, "unknown-type") >= 1);
        Assert.True(await CountAsync(s.Tenant.Id, baselineSql, "crm.company") >= 1);
        Assert.Equal(0, await CountAsync(s.Tenant.Id, baselineSql, secret));
        Assert.Equal(0, await CountAsync(s.Tenant.Id, baselineSql, "crm.quote-line"));
    }

    // ---- 11. Salt okunur tenant bayrağı ----

    [Fact]
    public async Task Read_only_tenant_context_refuses_pipeline_writes_while_normal_context_creates()
    {
        var s = await StartAsync();
        Guid membershipId = await factory.GetMembershipIdAsync(s.User.Id, s.Tenant.Id);
        var values = new JsonObject { ["name"] = $"Salt Okunur {Guid.NewGuid():N}"[..24] };

        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current =
                new TenantContext(s.Tenant.Id, s.User.Id, membershipId) { ReadOnly = true };
            var pipeline = scope.ServiceProvider.GetRequiredService<IRecordPipeline>();
            var denied = await pipeline.CreateAsync(new RecordCommand("crm.company", null, values), CancellationToken.None);
            Assert.Equal(RecordErrorCode.PermissionDenied, denied.Error?.Code);
        }

        // Aynı kullanıcı çerez oturumuyla yazabilir.
        Assert.Equal(HttpStatusCode.Created, (await s.Admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest((string)values["name"]!))).StatusCode);
    }

    // ---- yardımcılar ----

    private sealed record Started(Tenant Tenant, ModulixUser User, HttpClient Admin, HttpClient Keyed, string Key);

    private async Task<Started> StartAsync(string[]? modules = null)
    {
        var tenant = await factory.CreateTenantAsync();
        foreach (string module in modules ?? ["crm"])
        {
            await factory.SetModuleAsync(tenant.Id, module, enabled: true);
        }

        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        var admin = await LoginAsync(user.Email!);
        await SetSettingAsync(admin, SettingKey, "true");
        string key = await CreateKeyAsync(admin);
        return new Started(tenant, user, admin, NewKeyClient(), key);
    }

    // Kısıtlı roldeki üye: kendi oturumu ve anahtarı.
    private async Task<(HttpClient Client, string Key)> MemberKeyAsync(Started s, IReadOnlyCollection<string> permissions, Scope scope)
    {
        var member = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, permissions, scope, member);
        var client = await LoginAsync(member.Email!);
        return (client, await CreateKeyAsync(client));
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private HttpClient NewKeyClient() => host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    });

    private static async Task<string> CreateKeyAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("MCP kayıt", 30));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CreateAccessKeyResponse>())!.Key;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private static async Task<RecordResponse> PostRecordAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private async Task AssertSearchAndGetAsync(Started s, string type, Guid id)
    {
        var search = await CallAsync(s.Keyed, s.Key, "search_records", new JsonObject { ["type"] = type, ["pageSize"] = 50 });
        Assert.False(search.IsError, $"{type}: {search.Text}");
        Assert.Contains(Records(search.Json!), r => Prop(r, "id")!.GetValue<string>() == id.ToString());
        var get = await CallAsync(s.Keyed, s.Key, "get_record", new JsonObject { ["type"] = type, ["id"] = id.ToString() });
        Assert.False(get.IsError, $"{type}: {get.Text}");
        Assert.Equal(type, Prop(get.Json!, "type")!.GetValue<string>());
    }

    private const string TicketSubject = "Bağlayıcı kargo gecikmesi";
    private const string TicketDescription = "Sipariş edilen ürün henüz ulaşmadı.";
    private const string ReporterName = "Zübeyde Başvuran";
    private const string ReporterPhone = "+90 555 987 65 43";

    private static string NewReporterAddress() => $"basvuran-{Guid.NewGuid():N}@musteri.example.test";

    private static async Task<TicketDto> CreateTicketAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/support/tickets", new SaveTicketRequest(
            Subject: TicketSubject, Description: TicketDescription, ReporterName: ReporterName, ReporterEmail: email, ReporterPhone: ReporterPhone));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TicketDto>())!;
    }

    private static async Task<ProductDto> CreateProductAsync(HttpClient client, decimal? cost = null)
    {
        var unitResponse = await client.PostAsJsonAsync("/api/crm/units", new SaveMeasureUnitRequest("ADET", "Adet", "count"));
        Assert.True(unitResponse.StatusCode == HttpStatusCode.Created, await unitResponse.Content.ReadAsStringAsync());
        MeasureUnitDto unit = (await unitResponse.Content.ReadFromJsonAsync<MeasureUnitDto>())!;
        var response = await client.PostAsJsonAsync("/api/crm/products",
            new SaveProductRequest("MCP-001", "Bağlayıcı ürünü", unit.Id, Cost: cost, StandardCost: cost));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ProductDto>())!;
    }

    private static async Task<QuoteDto> CreateQuoteAsync(HttpClient client, Guid companyId, string title)
    {
        var response = await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest(title, companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    // Kabul edilmiş tekliften sipariş; siparişin sorumlusu işlemi yapan kullanıcıdır.
    private static async Task<OrderDto> CreateOrderAsync(HttpClient client, Guid companyId)
    {
        QuoteDto quote = await CreateQuoteAsync(client, companyId, "Cihaz teklifi");
        var line = await client.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Cihaz", "Free", null, 1m, 100m, null, "None", 0m, 20m, null, "Standard"));
        Assert.True(line.StatusCode == HttpStatusCode.Created, await line.Content.ReadAsStringAsync());
        foreach (string action in new[] { "present", "record-accepted" })
        {
            QuoteDto current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
            var moved = await client.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/{action}", new QuoteTransitionRequest(current.Version));
            Assert.True(moved.StatusCode == HttpStatusCode.OK, $"{action}: {await moved.Content.ReadAsStringAsync()}");
        }

        var order = await client.PostAsJsonAsync($"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
        Assert.True(order.StatusCode == HttpStatusCode.Created, await order.Content.ReadAsStringAsync());
        return (await order.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private async Task<Guid> AddDeliveryAsync(Guid tenantId, Guid orderId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Persistence.ModulixDbContext>();
        var delivery = new OrderDelivery();
        var entry = db.Add(delivery);
        entry.Property(d => d.OrderId).CurrentValue = orderId;
        entry.Property(d => d.Number).CurrentValue = $"TS-{Guid.NewGuid():N}"[..20];
        entry.Property(d => d.PlannedDate).CurrentValue = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3));
        await db.SaveChangesAsync();
        return delivery.Id;
    }

    private Task<int> CountAsync(Guid tenantId, string sql, string needle) =>
        factory.ScalarAsync<int>(tenantId, sql, ("@t", tenantId), ("@a", AiToolCalled), ("@x", needle));

    private sealed record ToolReply(bool IsError, string Text, JsonNode? Json);

    // tools/call: hata ise isError=true ve content[0].text ileti; başarılıysa content[0].text araç çıktısının JSON'u.
    private static async Task<ToolReply> CallAsync(HttpClient client, string key, string tool, JsonObject arguments)
    {
        var body = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, Mcp) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await client.SendAsync(request);
        string raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {raw}");
        string? data = raw.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal));
        JsonNode root = JsonNode.Parse(data is null ? raw : data["data:".Length..].Trim())!;
        Assert.Null(root["error"]);
        JsonNode result = root["result"]!;
        bool isError = result["isError"]?.GetValue<bool>() == true;
        string text = result["content"]![0]!["text"]!.GetValue<string>();
        JsonNode? json = null;
        if (!isError)
        {
            json = result["structuredContent"] ?? JsonNode.Parse(text);
        }

        return new ToolReply(isError, text, json);
    }

    // Alan adı büyük/küçük harfe duyarsız okunur.
    private static JsonNode? Prop(JsonNode node, string name) =>
        node is JsonObject obj ? obj.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;

    private static IReadOnlyList<JsonNode> Records(JsonNode result) => [.. Prop(result, "records")!.AsArray().Select(n => n!)];

    private static string[] TypeKeys(JsonNode list)
    {
        JsonNode array = list is JsonArray ? list : Prop(list, "result") ?? list;
        return [.. array.AsArray().Select(n => Prop(n!, "type")!.GetValue<string>())];
    }
}
