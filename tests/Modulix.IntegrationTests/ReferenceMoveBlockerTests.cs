using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0013: Muhasebe, İK, Lojistik ve Depo başvurularının firma/kişi birleştirmede taşınması ve çakışma engelleri (engel varsa
/// hiçbir şey yazılmaz), engellenmeyen sınırlar ve her modül başvurusunun taşıyıcısı olduğu.
/// </summary>
public class ReferenceMoveBlockerTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Companies = "/api/crm/companies";
    private const string Contacts = "/api/crm/contacts";

    private static readonly string[] Modules = ["crm", "accounting", "hr", "logistics", "warehouse"];

    /// <summary>Birleştirilecek iki firma ve ikisine bağlanan kayıtlar (tür, kimlik).</summary>
    private sealed record Pair(CompanyDto Source, CompanyDto Target)
    {
        public Guid From => Source.PartyId!.Value;

        public Guid To => Target.PartyId!.Value;
    }

    [Fact]
    public async Task Company_conflicts_are_all_listed_and_nothing_changes()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var pair = await PairAsync(client, "Engel");
        var third = await PairAsync(client, "Üçüncü");
        var records = new List<RecordResponse>
        {
            await AccountAsync(client, pair.From),
            await AccountAsync(client, pair.To),
            await LaneAsync(client, pair.From),
            await LaneAsync(client, pair.To),
            await TermsAsync(client, pair.From, "2026-01-01"),
            await TermsAsync(client, pair.To, "2026-06-01"),
            // Vekâlet: kaynak ithalatçı, hedef müşavir. Beyanname: ters yön.
            await AttorneyAsync(client, pair.From, pair.To),
            await DeclarationAsync(client, "ENGEL-1", pair.To, pair.From),
            // Engelsiz başvurular da taşınmamalı.
            await AttorneyAsync(client, pair.From, third.From),
            await RecordAsync(client, "logistics.transport-request", Cargo(pair.From)),
        };

        await AssertBlockedAsync(client, Companies, pair.Source.Id, pair.Target.Id, records,
            "Cari hesap: 1 cari", "Güzergâh: 1 etkin", "Taşıyıcı anlaşması: 1 anlaşma", "Vekâlet: 1 kayıtta", "Gümrük beyannamesi: 1 kayıtta");
    }

    [Fact]
    public async Task The_same_agreement_number_blocks_even_when_the_periods_do_not_overlap()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var pair = await PairAsync(client, "Numara");
        var records = new List<RecordResponse>
        {
            await TermsAsync(client, pair.From, "2024-01-01", "2024-12-31", "KN-1"),
            await TermsAsync(client, pair.To, "2026-01-01", number: "kn-1"),
        };

        await AssertBlockedAsync(client, Companies, pair.Source.Id, pair.Target.Id, records, "Taşıyıcı anlaşması: 1 anlaşma");
    }

    [Fact]
    public async Task Contact_merge_is_blocked_when_both_people_have_an_employee_or_driver_card()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var source = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Kart", "Kaynak"));
        var target = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Kart", "Hedef"));
        var records = new List<RecordResponse>();
        foreach (var person in new[] { source.PersonId!.Value, target.PersonId!.Value })
        {
            records.Add(await EmployeeAsync(client, person));
            records.Add(await RecordAsync(client, "logistics.driver", new JsonObject { ["personId"] = person.ToString() }));
        }

        await AssertBlockedAsync(client, Contacts, source.Id, target.Id, records, "Çalışan kartı:", "Sürücü kartı:");
    }

    [Fact]
    public async Task Cards_only_on_the_source_person_move_to_the_target()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var source = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Tek", "Kaynak"));
        var target = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Tek", "Hedef"));
        var employee = await EmployeeAsync(client, source.PersonId!.Value);
        var driver = await RecordAsync(client, "logistics.driver", new JsonObject { ["personId"] = source.PersonId.ToString() });

        await MergeAsync(client, Contacts, source.Id, target.Id);

        foreach (var record in new[] { employee, driver })
        {
            var after = await ReadAsync(client, record);
            Assert.Equal(target.PersonId.ToString(), after.Values["personId"]!.GetValue<string>());
            Assert.Equal(record.Version + 1, after.Version);
        }
    }

    [Fact]
    public async Task Non_conflicting_records_move_and_invoice_content_stays()
    {
        var (tenant, admin) = await SetUpAsync();
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        using var client = await LoginAsync(admin);
        var pair = await PairAsync(client, "Taşı");
        var third = await PairAsync(client, "Müşavir");

        // Başka tenant'ın kayıtları değişmez.
        var (_, foreignAdmin) = await SetUpAsync();
        using var foreign = await LoginAsync(foreignAdmin);
        var foreignPair = await PairAsync(foreign, "Yabancı");
        var foreignRecords = new[] { await AccountAsync(foreign, foreignPair.From), await LaneAsync(foreign, foreignPair.From) };

        // Aynı para birimi farklı şirkette, aynı şirkette farklı para biriminde cari çakışmaz.
        var account = await AccountAsync(client, pair.From);
        await AccountAsync(client, pair.To, "USD");
        await AccountAsync(client, pair.To, companyId: second.Id);
        var invoice = await RecordAsync(client, "accounting.sales-invoice", new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = "2026-03-10",
        });

        // Pasif güzergâh ve kesişmeyen anlaşma dönemi engel değildir.
        var lane = await LaneAsync(client, pair.From);
        var passive = await client.PutAsJsonAsync($"/api/records/logistics.lane/{lane.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = false }, lane.Version));
        Assert.True(passive.IsSuccessStatusCode, await passive.Content.ReadAsStringAsync());
        lane = await ReadAsync(client, lane);
        await LaneAsync(client, pair.To);
        var terms = await TermsAsync(client, pair.From, "2024-01-01", "2024-12-31", "A-1");
        await TermsAsync(client, pair.To, "2026-01-01", number: "A-2");

        var cargo = Cargo(pair.From);
        cargo["senderPartyId"] = pair.From.ToString();
        cargo["receiverPartyId"] = pair.From.ToString();
        var request = await RecordAsync(client, "logistics.transport-request", cargo);
        // Sevkiyat talebin onayıyla oluşur ve taraf alanları talepten kopyalanır.
        var approval = await client.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.True(approval.StatusCode == HttpStatusCode.OK, await approval.Content.ReadAsStringAsync());
        request = (await approval.Content.ReadFromJsonAsync<RecordResponse>())!;
        var shipment = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/logistics.shipment/{request.Values["shipmentId"]!.GetValue<string>()}"))!;
        var trip = await RecordAsync(client, "logistics.trip", new JsonObject { ["plannedStart"] = "2026-12-28", ["carrierPartyId"] = pair.From.ToString() });
        var expense = await RecordAsync(client, "logistics.trip-expense", new JsonObject
        {
            ["tripId"] = trip.Id.ToString(), ["kindKey"] = "Toll", ["description"] = "Köprü", ["expenseDate"] = "2026-12-20",
            ["amount"] = 100, ["currency"] = "TRY", ["supplierPartyId"] = pair.From.ToString(),
        });
        var person = await RecordAsync(client, "core.person", new JsonObject { ["firstName"] = "Şoför", ["lastName"] = "Kişi" });
        var driver = await RecordAsync(client, "logistics.driver",
            new JsonObject { ["personId"] = person.Id.ToString(), ["carrierPartyId"] = pair.From.ToString(), ["driverType"] = "subcontracted" });
        var attorney = await AttorneyAsync(client, pair.From, third.From);
        var declaration = await DeclarationAsync(client, "TASI-1", third.From, pair.From);
        var item = await RecordAsync(client, "warehouse.stock-item", new JsonObject { ["code"] = "BIR-1", ["name"] = "Ürün" });
        var lot = await RecordAsync(client, "warehouse.lot", new JsonObject
        {
            ["lotNo"] = "P-1", ["stockItemId"] = item.Id.ToString(), ["ownerPartyId"] = pair.From.ToString(), ["billToPartyId"] = pair.From.ToString(),
        });

        (RecordResponse Record, string[] Fields)[] moved =
        [
            (account, ["partyId"]), (lane, ["partyId"]), (terms, ["carrierPartyId"]),
            (request, ["customerPartyId", "senderPartyId", "receiverPartyId"]),
            (shipment, ["customerPartyId", "senderPartyId", "receiverPartyId"]),
            (trip, ["carrierPartyId"]), (expense, ["supplierPartyId"]), (driver, ["carrierPartyId"]),
            (attorney, ["importerPartyId"]), (declaration, ["brokerPartyId"]), (lot, ["ownerPartyId", "billToPartyId"]),
        ];
        var before = new List<RecordResponse>();
        foreach (var (record, _) in moved)
        {
            before.Add(await ReadAsync(client, record));
        }

        invoice = await ReadAsync(client, invoice);

        var preview = await MergeAsync(client, Companies, pair.Source.Id, pair.Target.Id);
        Assert.Contains(preview.Impacts, i => i.Label == "cari hesap başvurusu yeni kayda taşınır" && i.Count == 1);

        for (var i = 0; i < moved.Length; i++)
        {
            var after = await ReadAsync(client, moved[i].Record);
            foreach (var field in moved[i].Fields)
            {
                Assert.True(pair.To.ToString() == after.Values[field]?.GetValue<string>(), $"{after.EntityKey}.{field} taşınmadı");
            }

            Assert.True(after.Version > before[i].Version, $"{after.EntityKey} sürümü artmadı");
        }

        var invoiceAfter = await ReadAsync(client, invoice);
        Assert.Equal(invoice.Version, invoiceAfter.Version);
        Assert.True(JsonNode.DeepEquals(invoice.Values, invoiceAfter.Values), invoiceAfter.Values.ToJsonString());

        foreach (var record in foreignRecords)
        {
            var after = await ReadAsync(foreign, record);
            Assert.Equal(record.Version, after.Version);
            Assert.Equal(foreignPair.From.ToString(), after.Values["partyId"]!.GetValue<string>());
        }
    }

    // Yeni bir modül ortak kayda başvuru bildirirse deposu taşıyıcı olmalı; aksi halde birleştirme o başvuruda sürekli engellenir.
    [Fact]
    public async Task Every_module_reference_has_a_mover_that_knows_the_field()
    {
        var (tenant, _) = await SetUpAsync();
        using var scope = factory.OpenScope(tenant.Id);
        var catalog = scope.ServiceProvider.GetRequiredService<ModuleCatalog>();
        var stores = scope.ServiceProvider.GetRequiredService<IRecordStoreRegistry>();
        var references = new[] { SharedEntities.Party, SharedEntities.Person }
            .SelectMany(catalog.SharedReferencesTo)
            .Where(r => !r.EntityKey.StartsWith("crm.", StringComparison.Ordinal) && !r.EntityKey.StartsWith("core.", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(references);

        foreach (var reference in references)
        {
            var mover = stores.Find(reference.EntityKey) as IReferenceMover;
            Assert.True(mover is not null, $"{reference.EntityKey} taşıyıcı değil");
            var plan = await mover.PlanRepointAsync(reference.Field, Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
            Assert.Equal(0, plan.Count);
            Assert.Empty(plan.Blockers);
        }
    }

    private static async Task AssertBlockedAsync(
        HttpClient client, string url, Guid sourceId, Guid targetId, IReadOnlyList<RecordResponse> records, params string[] blockers)
    {
        var before = new List<RecordResponse>();
        foreach (var record in records)
        {
            before.Add(await ReadAsync(client, record));
        }

        var request = await RequestAsync(client, url, sourceId, targetId);
        var response = await client.PostAsJsonAsync($"{url}/{targetId}/merge/preview", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var preview = (await response.Content.ReadFromJsonAsync<MergePreviewDto>())!;
        Assert.Equal(blockers.Length, preview.Blockers.Count);
        foreach (var expected in blockers)
        {
            Assert.Single(preview.Blockers, b => b.StartsWith(expected, StringComparison.Ordinal));
        }

        var refused = await client.PostAsJsonAsync($"{url}/{targetId}/merge", request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{url}/{sourceId}")).StatusCode);
        foreach (var record in before)
        {
            var after = await ReadAsync(client, record);
            Assert.Equal(record.Version, after.Version);
            Assert.True(JsonNode.DeepEquals(record.Values, after.Values), $"{record.EntityKey} değişmiş");
        }
    }

    private static async Task<Pair> PairAsync(HttpClient client, string name)
    {
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{name} Hedef A.Ş."));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{name} Kaynak A.Ş."));
        foreach (var party in new[] { source.PartyId!.Value, target.PartyId!.Value })
        {
            var current = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/core.party/{party}"))!;
            var roles = await client.PutAsJsonAsync($"/api/records/core.party/{party}",
                new RecordWriteRequest(new JsonObject { ["relationshipRoles"] = new JsonArray("tasiyici", "ithalatci-malik", "gumruk-musaviri") }, current.Version));
            Assert.True(roles.StatusCode == HttpStatusCode.OK, await roles.Content.ReadAsStringAsync());
        }

        return new Pair(
            (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{source.Id}"))!,
            (await client.GetFromJsonAsync<CompanyDto>($"{Companies}/{target.Id}"))!);
    }

    private static Task<RecordResponse> AccountAsync(HttpClient client, Guid party, string currency = "TRY", Guid? companyId = null)
    {
        var values = new JsonObject { ["partyId"] = party.ToString(), ["isCustomer"] = true, ["currency"] = currency };
        if (companyId is { } company)
        {
            values["companyId"] = company.ToString();
        }

        return RecordAsync(client, "accounting.account", values);
    }

    private static Task<RecordResponse> LaneAsync(HttpClient client, Guid party) =>
        RecordAsync(client, "logistics.lane", new JsonObject
        {
            ["partyId"] = party.ToString(), ["role"] = "customer", ["originCity"] = "Bursa", ["destinationCity"] = "Ankara",
        });

    private static Task<RecordResponse> TermsAsync(HttpClient client, Guid party, string from, string? to = null, string? number = null) =>
        RecordAsync(client, "logistics.carrier-terms", new JsonObject
        {
            ["carrierPartyId"] = party.ToString(), ["title"] = "Anlaşma", ["validFrom"] = from, ["validTo"] = to, ["agreementNo"] = number,
            ["currency"] = "TRY",
        });

    private static Task<RecordResponse> AttorneyAsync(HttpClient client, Guid importer, Guid broker) =>
        RecordAsync(client, "warehouse.power-of-attorney", new JsonObject
        {
            ["importerPartyId"] = importer.ToString(), ["brokerPartyId"] = broker.ToString(), ["validFrom"] = "2026-01-01",
        });

    private static Task<RecordResponse> DeclarationAsync(HttpClient client, string number, Guid importer, Guid broker) =>
        RecordAsync(client, "warehouse.customs-declaration", new JsonObject
        {
            ["registrationNo"] = number, ["registrationDate"] = "2026-03-10", ["importerPartyId"] = importer.ToString(),
            ["brokerPartyId"] = broker.ToString(), ["statusKey"] = "Draft",
        });

    private static Task<RecordResponse> EmployeeAsync(HttpClient client, Guid person) =>
        RecordAsync(client, "hr.employee", new JsonObject { ["personId"] = person.ToString(), ["hireDate"] = "2020-01-01" });

    private static JsonObject Cargo(Guid customer) => new()
    {
        ["customerPartyId"] = customer.ToString(), ["pickupCity"] = "Ankara", ["deliveryCity"] = "İzmir", ["pickupDate"] = "2026-12-28",
        ["cargoDescription"] = "24 palet",
    };

    private static async Task<MergePreviewDto> MergeAsync(HttpClient client, string url, Guid sourceId, Guid targetId)
    {
        var request = await RequestAsync(client, url, sourceId, targetId);
        var previewed = await client.PostAsJsonAsync($"{url}/{targetId}/merge/preview", request);
        Assert.True(previewed.StatusCode == HttpStatusCode.OK, await previewed.Content.ReadAsStringAsync());
        var preview = (await previewed.Content.ReadFromJsonAsync<MergePreviewDto>())!;
        Assert.Empty(preview.Blockers);
        var merged = await client.PostAsJsonAsync($"{url}/{targetId}/merge", request);
        Assert.True(merged.StatusCode == HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        return preview;
    }

    private static async Task<MergeRecordsRequest> RequestAsync(HttpClient client, string url, Guid sourceId, Guid targetId)
    {
        var source = (await client.GetFromJsonAsync<JsonObject>($"{url}/{sourceId}"))!;
        var target = (await client.GetFromJsonAsync<JsonObject>($"{url}/{targetId}"))!;
        return new MergeRecordsRequest(sourceId, source["version"]!.GetValue<long>(), target["version"]!.GetValue<long>());
    }

    private static async Task<RecordResponse> ReadAsync(HttpClient client, RecordResponse record)
    {
        var response = await client.GetAsync($"/api/records/{record.EntityKey}/{record.Id}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{record.EntityKey}: {(int)response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static Task<RecordResponse> RecordAsync(HttpClient client, string entityKey, JsonObject values) =>
        CreateAsync<RecordResponse>(client, $"/api/records/{entityKey}", new RecordWriteRequest(values));

    private static async Task<T> CreateAsync<T>(HttpClient client, string url, object request)
    {
        var response = await client.PostAsJsonAsync(url, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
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
}
