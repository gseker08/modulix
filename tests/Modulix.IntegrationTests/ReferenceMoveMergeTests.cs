using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Fleet;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Orders.Domain;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Modulix.Shared.Support;
using Modulix.Modules.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0013: firma/kişi birleştirmede başka modüllerin ortak kayda başvuruları (Destek, Sipariş, Sözleşme, Filo; Pazarlama için
/// aşağıdaki <see cref="CampaignRunTests"/> parçası) hedefe taşınır, sürüm artar, kopyalanmış bilgiler değişmez; taşıyıcısı olmayan
/// modül başvurusu birleştirmeyi engeller.
/// </summary>
public class ReferenceMoveMergeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Companies = "/api/crm/companies";
    private const string Contacts = "/api/crm/contacts";

    private static readonly string[] Modules = ["crm", "support", "orders", "contracts", "fleet"];

    private static readonly string[] MergeOnly =
    [
        CompaniesRead, CompaniesWrite, CompaniesMerge, ContactsRead, ContactsWrite, ContactsMerge, OpportunitiesRead, OpportunitiesWrite,
        ActivitiesRead, ActivitiesWrite,
    ];

    /// <summary>Taşınması beklenen bir başvuru: kayıt türü, kayıt, alan ve önizlemedeki etiketi.</summary>
    private sealed record Ref(string Entity, Guid Id, string Field, string Label);

    private sealed record Firms(CompanyDto Source, CompanyDto Target, IReadOnlyList<Ref> Refs);

    [Fact]
    public async Task Company_merge_moves_party_references_of_every_module_and_keeps_copied_values()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var firms = await FirmsWithReferencesAsync(client, tenant.Id, "A");

        // Başka tenant'ın aynı türden kayıtları ne sayılır ne değişir.
        var (foreignTenant, foreignAdmin) = await SetUpAsync();
        using var foreign = await LoginAsync(foreignAdmin);
        var other = await FirmsWithReferencesAsync(foreign, foreignTenant.Id, "B");
        var foreignBefore = await ReadAllAsync(foreign, other.Refs);

        var before = await ReadAllAsync(client, firms.Refs);
        var request = await MergeRequestAsync(client, Companies, firms.Source.Id, firms.Target.Id);
        var preview = await PostAsync<MergePreviewDto>(client, $"{Companies}/{firms.Target.Id}/merge/preview", request);
        Assert.Empty(preview.Blockers);
        AssertImpacts(preview, firms.Refs);
        AssertUnchanged(before, await ReadAllAsync(client, firms.Refs));

        await PostAsync<MergeResultDto>(client, $"{Companies}/{firms.Target.Id}/merge", request);

        AssertMoved(before, await ReadAllAsync(client, firms.Refs), firms.Refs, firms.Source.PartyId!.Value, firms.Target.PartyId!.Value);
        AssertUnchanged(foreignBefore, await ReadAllAsync(foreign, other.Refs));
    }

    [Fact]
    public async Task Contact_merge_moves_person_references_of_every_module()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Kişi Başvuru A.Ş."));
        var source = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ali", "Kaynak", company.Id));
        var target = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ali", "Hedef", company.Id));
        var person = source.PersonId!.Value;

        var ticket = await CreateAsync<TicketDto>(client, "/api/support/tickets",
            new SaveTicketRequest(Subject: "Kişili talep", PartyId: company.PartyId, PersonId: person));
        var order = await CreateOrderAsync(client, company.Id);
        var updated = await client.PutAsJsonAsync($"/api/orders/orders/{order.Id}", new SaveOrderRequest(order.Version, order.Title, PersonId: person));
        Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        var contract = await CreateAsync<ContractDto>(client, "/api/contracts/contracts",
            new SaveContractRequest("Kişili sözleşme", company.PartyId!.Value, PersonId: person));
        var signatory = await CreateAsync<ContractPartyDto>(client, "/api/contracts/contract-parties",
            new SaveContractPartyRequest(contract.Id, "Signatory", PersonId: person));
        Ref[] refs =
        [
            new("support.ticket", ticket.Id, "personId", "destek talebi"),
            new("orders.order", order.Id, "personId", "sipariş"),
            new("contracts.contract", contract.Id, "personId", "sözleşme"),
            new("contracts.contract-party", signatory.Id, "personId", "sözleşme tarafı"),
        ];

        var before = await ReadAllAsync(client, refs);
        var request = await MergeRequestAsync(client, Contacts, source.Id, target.Id);
        var preview = await PostAsync<MergePreviewDto>(client, $"{Contacts}/{target.Id}/merge/preview", request);
        Assert.Empty(preview.Blockers);
        AssertImpacts(preview, refs);

        await PostAsync<MergeResultDto>(client, $"{Contacts}/{target.Id}/merge", request);

        AssertMoved(before, await ReadAllAsync(client, refs), refs, person, target.PersonId!.Value);
    }

    [Fact]
    public async Task Merge_permission_alone_moves_everything_without_it_nothing_moves_and_stale_versions_move_nothing()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var firms = await FirmsWithReferencesAsync(client, tenant.Id, "Y");
        var before = await ReadAllAsync(client, firms.Refs);
        var request = await MergeRequestAsync(client, Companies, firms.Source.Id, firms.Target.Id);

        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, CompaniesWrite, "support.tickets.read", "support.tickets.write"], Scope.All, writer);
        using var writerClient = await LoginAsync(writer);
        var denied = await writerClient.PostAsJsonAsync($"{Companies}/{firms.Target.Id}/merge", request);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        AssertUnchanged(before, await ReadAllAsync(client, firms.Refs));

        var stale = await client.PostAsJsonAsync($"{Companies}/{firms.Target.Id}/merge", request with { SourceVersion = request.SourceVersion - 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        AssertUnchanged(before, await ReadAllAsync(client, firms.Refs));

        // Modül izni olmayan, yalnızca CRM birleştirme izinli kullanıcı; kapalı modülün başvurusu da taşınır.
        var merger = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, MergeOnly, Scope.All, merger);
        using var mergerClient = await LoginAsync(merger);
        await factory.SetModuleAsync(tenant.Id, "support", enabled: false);
        var preview = await PostAsync<MergePreviewDto>(mergerClient, $"{Companies}/{firms.Target.Id}/merge/preview", request);
        AssertImpacts(preview, firms.Refs);
        await PostAsync<MergeResultDto>(mergerClient, $"{Companies}/{firms.Target.Id}/merge", request);
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);

        AssertMoved(before, await ReadAllAsync(client, firms.Refs), firms.Refs, firms.Source.PartyId!.Value, firms.Target.PartyId!.Value);
    }

    [Fact]
    public async Task Sla_policy_and_routing_rule_protect_the_party_from_deletion()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var party = await CreateRecordAsync(client, "core.party", new JsonObject { ["name"] = "Yalnız Destek A.Ş." });
        await CreateSlaAndRoutingAsync(client, party.Id, "S");

        var refused = await client.DeleteAsync($"/api/records/core.party/{party.Id}?version={party.Version}");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = await refused.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Contains("1 SLA politikası", body!.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.Contains("1 yönlendirme kuralı", body.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public async Task A_reference_from_a_module_without_a_mover_still_blocks_the_merge()
    {
        var (tenant, admin) = await SetUpAsync();
        await factory.SetModuleAsync(tenant.Id, "accounting", enabled: true);
        using var client = await LoginAsync(admin);
        var firms = await FirmsWithReferencesAsync(client, tenant.Id, "E");
        await CreateRecordAsync(client, "accounting.account", new JsonObject { ["partyId"] = firms.Source.PartyId.ToString(), ["isCustomer"] = true });
        var before = await ReadAllAsync(client, firms.Refs);
        var request = await MergeRequestAsync(client, Companies, firms.Source.Id, firms.Target.Id);

        var preview = await PostAsync<MergePreviewDto>(client, $"{Companies}/{firms.Target.Id}/merge/preview", request);
        Assert.Contains("taşınamıyor", Assert.Single(preview.Blockers));
        var refused = await client.PostAsJsonAsync($"{Companies}/{firms.Target.Id}/merge", request);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        AssertUnchanged(before, await ReadAllAsync(client, firms.Refs));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Companies}/{firms.Source.Id}")).StatusCode);
    }

    private async Task<Firms> FirmsWithReferencesAsync(HttpClient client, Guid tenantId, string prefix)
    {
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{prefix} Hedef A.Ş."));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{prefix} Kaynak A.Ş."));
        var party = source.PartyId!.Value;

        var ticket = await CreateAsync<TicketDto>(client, "/api/support/tickets", new SaveTicketRequest(Subject: "Firma talebi", PartyId: party));
        var (sla, rule) = await CreateSlaAndRoutingAsync(client, party, prefix);
        var order = await CreateOrderForPartyAsync(client, tenantId, party, prefix);
        var contract = await CreateAsync<ContractDto>(client, "/api/contracts/contracts", new SaveContractRequest("Firma sözleşmesi", party));
        var contractParty = await CreateAsync<ContractPartyDto>(client, "/api/contracts/contract-parties",
            new SaveContractPartyRequest(contract.Id, "Customer", PartyId: party));
        // Taşeron araçta firma "Taşıyıcı" ilişki rolünü taşımalıdır.
        var current = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/core.party/{party}"))!;
        var role = await client.PutAsJsonAsync($"/api/records/core.party/{party}",
            new RecordWriteRequest(new JsonObject { ["relationshipRoles"] = new JsonArray(FleetModule.RelationshipRoles.Carrier) }, current.Version));
        Assert.True(role.StatusCode == HttpStatusCode.OK, await role.Content.ReadAsStringAsync());
        var vehicle = await CreateRecordAsync(client, "fleet.vehicle", new JsonObject
        {
            ["plate"] = $"34{prefix}TS01", ["ownership"] = "subcontracted", ["carrierPartyId"] = party.ToString(),
        });
        var maintenance = await CreateRecordAsync(client, "fleet.maintenance", new JsonObject
        {
            ["vehicleId"] = vehicle.Id.ToString(), ["kindKey"] = "Repair", ["performedOn"] = "2026-01-15", ["supplierPartyId"] = party.ToString(),
        });

        return new Firms(source, target,
        [
            new("support.ticket", ticket.Id, "partyId", "destek talebi"),
            new("support.sla-policy", sla, "partyId", "SLA politikası"),
            new("support.routing-rule", rule, "partyId", "yönlendirme kuralı"),
            new("orders.order", order.Id, "partyId", "sipariş"),
            new("contracts.contract", contract.Id, "partyId", "sözleşme"),
            new("contracts.contract-party", contractParty.Id, "partyId", "sözleşme tarafı"),
            new("fleet.vehicle", vehicle.Id, "carrierPartyId", "araç (taşıyıcı)"),
            new("fleet.maintenance", maintenance.Id, "supplierPartyId", "bakım kaydı (servis)"),
        ]);
    }

    private static async Task<(Guid Sla, Guid Rule)> CreateSlaAndRoutingAsync(HttpClient client, Guid partyId, string prefix)
    {
        var queue = await CreateAsync<QueueDto>(client, "/api/support/queues", new SaveQueueRequest(Name: $"{prefix} kuyruğu"));
        var sla = await CreateAsync<SlaPolicyDto>(client, "/api/support/sla-policies",
            new SaveSlaPolicyRequest(Name: $"{prefix} SLA", ResolutionMinutes: 60, PartyId: partyId));
        var rule = await CreateAsync<RoutingRuleDto>(client, "/api/support/routing-rules",
            new SaveRoutingRuleRequest(Name: $"{prefix} kuralı", PartyId: partyId, QueueId: queue.Id));
        return (sla.Id, rule.Id);
    }

    /// <summary>
    /// Kaynak firmaya bağlı sipariş. CRM firma birleştirmesi teklifleri henüz taşımadığı (teklifli firma birleşemediği) için teklif başka
    /// bir firmada açılır, siparişin tarafı sonra doğrudan veritabanında kaynağa çevrilir.
    /// </summary>
    private async Task<OrderDto> CreateOrderForPartyAsync(HttpClient client, Guid tenantId, Guid partyId, string prefix)
    {
        var quoting = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{prefix} Teklif A.Ş."));
        var order = await CreateOrderAsync(client, quoting.Id);
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var row = await db.Set<SalesOrder>().SingleAsync(o => o.Id == order.Id);
        db.Entry(row).Property(o => o.PartyId).CurrentValue = partyId;
        await db.SaveChangesAsync();
        return order;
    }

    /// <summary>Sipariş yalnızca kabul edilmiş tekliften oluşur (ADR-0023).</summary>
    private static async Task<OrderDto> CreateOrderAsync(HttpClient client, Guid companyId)
    {
        var quote = await CreateAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        var line = await client.PostAsJsonAsync("/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Cihaz", "Free", null, 2m, 1000m, null, "None", 0m, 20m, null, "Standard"));
        Assert.True(line.StatusCode == HttpStatusCode.Created, await line.Content.ReadAsStringAsync());
        foreach (var action in new[] { "present", "record-accepted" })
        {
            var current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
            await PostAsync<QuoteDto>(client, $"/api/crm/quotes/{quote.Id}/{action}", new QuoteTransitionRequest(current.Version));
        }

        return await CreateAsync<OrderDto>(client, $"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
    }

    private static async Task<List<RecordResponse>> ReadAllAsync(HttpClient client, IReadOnlyList<Ref> refs)
    {
        var records = new List<RecordResponse>();
        foreach (var reference in refs)
        {
            var response = await client.GetAsync($"/api/records/{reference.Entity}/{reference.Id}");
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{reference.Entity}: {(int)response.StatusCode}");
            records.Add((await response.Content.ReadFromJsonAsync<RecordResponse>())!);
        }

        return records;
    }

    private static void AssertImpacts(MergePreviewDto preview, IReadOnlyList<Ref> refs)
    {
        foreach (var reference in refs)
        {
            var impact = Assert.Single(preview.Impacts, i => i.Label == $"{reference.Label} başvurusu yeni kayda taşınır");
            Assert.Equal(1, impact.Count);
        }
    }

    private static void AssertUnchanged(IReadOnlyList<RecordResponse> before, IReadOnlyList<RecordResponse> after)
    {
        for (var i = 0; i < before.Count; i++)
        {
            Assert.Equal(before[i].Version, after[i].Version);
            Assert.True(JsonNode.DeepEquals(before[i].Values, after[i].Values), $"{before[i].EntityKey} değişmiş");
        }
    }

    // Başvuru alanı hedefe döner, sürüm bir artar; diğer alanlar (kopyalanmış ad ve adresler dahil) aynı kalır.
    private static void AssertMoved(
        IReadOnlyList<RecordResponse> before, IReadOnlyList<RecordResponse> after, IReadOnlyList<Ref> refs, Guid from, Guid to)
    {
        for (var i = 0; i < refs.Count; i++)
        {
            var field = refs[i].Field;
            Assert.Equal(from.ToString(), before[i].Values[field]!.GetValue<string>());
            Assert.True(to.ToString() == after[i].Values[field]!.GetValue<string>(), $"{refs[i].Entity}.{field} taşınmadı");
            Assert.Equal(before[i].Version + 1, after[i].Version);
            var expected = before[i].Values.DeepClone().AsObject();
            expected[field] = to.ToString();
            Assert.True(JsonNode.DeepEquals(expected, after[i].Values), $"{refs[i].Entity}: {expected.ToJsonString()} / {after[i].Values.ToJsonString()}");
        }
    }

    private static async Task<MergeRecordsRequest> MergeRequestAsync(HttpClient client, string url, Guid sourceId, Guid targetId)
    {
        var source = (await client.GetFromJsonAsync<JsonObject>($"{url}/{sourceId}"))!;
        var target = (await client.GetFromJsonAsync<JsonObject>($"{url}/{targetId}"))!;
        return new MergeRecordsRequest(sourceId, source["version"]!.GetValue<long>(), target["version"]!.GetValue<long>());
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        foreach (var module in Modules)
        {
            await factory.SetModuleAsync(tenant.Id, module, enabled: true);
        }

        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (tenant, admin);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static Task<RecordResponse> CreateRecordAsync(HttpClient client, string entityKey, JsonObject values) =>
        CreateAsync<RecordResponse>(client, $"/api/records/{entityKey}", new RecordWriteRequest(values));

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object request)
    {
        var response = await client.PostAsJsonAsync(url, request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<T> CreateAsync<T>(HttpClient client, string url, object request)
    {
        var response = await client.PostAsJsonAsync(url, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}

// Pazarlama başvuruları (teslimat + yanıt) için gönderilmiş kampanya dünyası gerekir; CampaignRunTests'in kurulumu paylaşılır.
public partial class CampaignRunTests
{
    private static readonly string[] ContactMerger =
    [
        CrmModule.Permissions.ContactsRead, CrmModule.Permissions.ContactsWrite, CrmModule.Permissions.ContactsMerge,
        CrmModule.Permissions.ActivitiesRead, CrmModule.Permissions.ActivitiesWrite,
    ];

    [Fact]
    public async Task Contact_merge_moves_campaign_deliveries_and_responses_and_they_do_not_block_person_deletion()
    {
        var s = await SentWorldAsync();
        var delivery = s.Accepted[0];
        var person = delivery.PersonId!.Value;
        var response = await RegisterAsync(s.Responder, delivery.Id, "Interested");
        var adminUser = await factory.CreateUserAsync(s.World.Tenant);
        await factory.MakeAdministratorAsync(s.World.Tenant.Id, adminUser);
        var admin = await LoginAsync(adminUser);
        var contacts = (await admin.GetFromJsonAsync<CrmPage<ContactDto>>("/api/crm/contacts?pageSize=50"))!.Items;
        var source = Assert.Single(contacts, c => c.PersonId == person);
        var created = await admin.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Birleşik", "Kişi"));
        var target = (await created.Content.ReadFromJsonAsync<ContactDto>())!;
        var before = (await admin.GetFromJsonAsync<Modulix.Shared.Records.RecordResponse>($"/api/records/marketing.campaign-response/{response.Id}"))!;

        // Pazarlama izni olmayan birleştirici.
        var merger = await UserClientAsync(s.World.Tenant, ContactMerger);
        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version);
        var previewed = await merger.PostAsJsonAsync($"/api/crm/contacts/{target.Id}/merge/preview", request);
        var preview = (await previewed.Content.ReadFromJsonAsync<MergePreviewDto>())!;
        Assert.Empty(preview.Blockers);
        Assert.Equal(2, Assert.Single(preview.Impacts, i => i.Label == "pazarlama gönderim/yanıtı başvurusu yeni kayda taşınır").Count);
        var merged = await merger.PostAsJsonAsync($"/api/crm/contacts/{target.Id}/merge", request);
        Assert.True(merged.StatusCode == HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        var after = (await admin.GetFromJsonAsync<Modulix.Shared.Records.RecordResponse>($"/api/records/marketing.campaign-response/{response.Id}"))!;
        Assert.Equal(target.PersonId.ToString(), after.Values["personId"]!.GetValue<string>());
        Assert.Equal(before.Version + 1, after.Version);
        var deliveries = (await admin.GetFromJsonAsync<CampaignDeliveryPageDto>($"/api/marketing/campaign-runs/{response.RunId}/deliveries?pageSize=50"))!.Items;
        Assert.Equal(target.PersonId, Assert.Single(deliveries, d => d.Id == delivery.Id).PersonId);

        // Yalnız teslimatı ve yanıtı olan kişi silinebilir.
        var bare = await admin.PostAsJsonAsync("/api/records/core.person",
            new Modulix.Shared.Records.RecordWriteRequest(new System.Text.Json.Nodes.JsonObject { ["firstName"] = "Yalnız", ["lastName"] = "Gönderim" }));
        var bareRecord = (await bare.Content.ReadFromJsonAsync<Modulix.Shared.Records.RecordResponse>())!;
        using (var scope = factory.OpenScope(s.World.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var row = await db.Set<CampaignDelivery>().SingleAsync(d => d.Id == s.Accepted[1].Id);
            row.PersonId = bareRecord.Id;
            await db.SaveChangesAsync();
        }

        await RegisterAsync(s.Responder, s.Accepted[1].Id, "Interested");
        var deleted = await admin.DeleteAsync($"/api/records/core.person/{bareRecord.Id}?version={bareRecord.Version}");
        Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
    }
}
