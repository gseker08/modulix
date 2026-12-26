using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using CrmPermissions = Modulix.Modules.Crm.CrmModule.Permissions;
using RecordScope = Modulix.Core.Contracts.Authorization.RecordScope;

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

        await AssertBlockedAsync(client, client, Companies, pair.Source.Id, pair.Target.Id, records,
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

        await AssertBlockedAsync(client, client, Companies, pair.Source.Id, pair.Target.Id, records, "Taşıyıcı anlaşması: 1 anlaşma");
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

        await AssertBlockedAsync(client, client, Contacts, source.Id, target.Id, records, "Çalışan kartı:", "Sürücü kartı:");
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

        var preview = await MergeAsync(client, Contacts, source.Id, target.Id);
        AssertImpacts(preview, ("çalışan kartı", 1), ("sürücü kartı", 1));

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

        // Otomatik yevmiye: kesilen fatura ve tahsilat fiş üretir; birleştirme bunlara dokunmaz.
        var setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "accounting.journal.auto-post");
        var saved = await client.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [setting.Key] = new("true", setting.Version) }));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var template = await client.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(template.StatusCode == HttpStatusCode.OK, await template.Content.ReadAsStringAsync());

        // Aynı para birimi farklı şirkette, aynı şirkette farklı para biriminde cari çakışmaz.
        var account = await AccountAsync(client, pair.From);
        await AccountAsync(client, pair.To, "USD");
        await AccountAsync(client, pair.To, companyId: second.Id);
        var invoice = await RecordAsync(client, "accounting.sales-invoice", new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = "2026-03-10",
            ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hizmet", ["quantity"] = 1m, ["unitPrice"] = 100m, ["taxRatePercent"] = 20m }),
        });
        var issued = await client.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(issued.StatusCode == HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
        invoice = (await issued.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
        var receipt = await RecordAsync(client, "accounting.receipt", new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = "2026-03-11", ["amount"] = 120m, ["method"] = "bank",
            ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoice.Id.ToString(), ["amount"] = 120m }),
        });
        var financial = new List<RecordResponse> { receipt };
        foreach (var sourceId in new[] { invoice.Id, receipt.Id })
        {
            financial.Add(Assert.Single(
                (await client.GetFromJsonAsync<RecordPageResponse>($"/api/records/accounting.journal-entry?sourceId={sourceId}"))!.Items));
        }

        // Pasif güzergâh ve kesişmeyen anlaşma dönemi engel değildir.
        var lane = await LaneAsync(client, pair.From);
        var passive = await client.PutAsJsonAsync($"/api/records/logistics.lane/{lane.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = false }, lane.Version));
        Assert.True(passive.IsSuccessStatusCode, await passive.Content.ReadAsStringAsync());
        lane = await ReadAsync(client, lane);
        await LaneAsync(client, pair.To);
        var terms = await TermsAsync(client, pair.From, "2024-01-01", "2024-12-31", "A-1");
        await TermsAsync(client, pair.To, "2026-01-01", number: "A-2");
        var passiveTerms = await TermsAsync(client, pair.From, "2026-02-01", number: "A-3");
        var deactivated = await client.PutAsJsonAsync($"/api/records/logistics.carrier-terms/{passiveTerms.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = false }, passiveTerms.Version));
        Assert.True(deactivated.IsSuccessStatusCode, await deactivated.Content.ReadAsStringAsync());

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
        var brokerAttorney = await AttorneyAsync(client, third.From, pair.From);
        var importerDeclaration = await DeclarationAsync(client, "TASI-2", pair.From, third.From);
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
            (passiveTerms, ["carrierPartyId"]), (brokerAttorney, ["brokerPartyId"]), (importerDeclaration, ["importerPartyId"]),
        ];
        var before = new List<RecordResponse>();
        foreach (var (record, _) in moved)
        {
            before.Add(await ReadAsync(client, record));
        }

        invoice = await ReadAsync(client, invoice);
        for (var i = 0; i < financial.Count; i++)
        {
            financial[i] = await ReadAsync(client, financial[i]);
        }

        var preview = await MergeAsync(client, Companies, pair.Source.Id, pair.Target.Id);
        AssertImpacts(preview,
            ("cari hesap", 1), ("güzergâh", 1), ("taşıyıcı anlaşması", 2),
            ("taşıma talebi (müşteri)", 1), ("taşıma talebi (gönderen)", 1), ("taşıma talebi (alıcı)", 1),
            ("sevkiyat (müşteri)", 1), ("sevkiyat (gönderen)", 1), ("sevkiyat (alıcı)", 1),
            ("sefer (taşıyıcı)", 1), ("sefer masrafı (tedarikçi)", 1), ("sürücü (taşıyıcı)", 1),
            ("vekâlet (ithalatçı)", 1), ("vekâlet (müşavir)", 1), ("gümrük beyannamesi (ithalatçı)", 1),
            ("gümrük beyannamesi (müşavir)", 1), ("parti (malik)", 1), ("parti (faturalanan taraf)", 1));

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
        foreach (var record in financial)
        {
            var after = await ReadAsync(client, record);
            Assert.Equal(record.Version, after.Version);
            Assert.True(JsonNode.DeepEquals(record.Values, after.Values), $"{record.EntityKey} değişmiş");
        }

        foreach (var record in foreignRecords)
        {
            var after = await ReadAsync(foreign, record);
            Assert.Equal(record.Version, after.Version);
            Assert.Equal(foreignPair.From.ToString(), after.Values["partyId"]!.GetValue<string>());
        }
    }

    // ADR-0013: taşıma çağıranın şirket erişiminden ve kayıt kapsamından bağımsızdır. Birleştiren yalnız varsayılan şirkete atanmıştır,
    // modül izni yoktur ve CRM kapsamı "kendi"dir; modül kayıtlarını yönetici ikinci şirkette açar.
    [Fact]
    public async Task Moves_and_blocks_cover_companies_and_records_the_caller_cannot_access()
    {
        var (tenant, admin) = await SetUpAsync();
        var home = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var other = await factory.CreateCompanyAsync(tenant.Id, "Erişilemeyen Şirket");
        var merger = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(merger.Id, tenant.Id), home.Id);
        await factory.CreateRoleAsync(tenant.Id,
            [
                CrmPermissions.CompaniesRead, CrmPermissions.CompaniesWrite, CrmPermissions.CompaniesMerge, CrmPermissions.ContactsRead,
                CrmPermissions.ContactsWrite, CrmPermissions.ContactsMerge, CrmPermissions.OpportunitiesRead, CrmPermissions.OpportunitiesWrite,
                CrmPermissions.ActivitiesRead, CrmPermissions.ActivitiesWrite,
            ],
            RecordScope.Own, merger);
        using var client = await LoginAsync(admin);
        using var mergerClient = await LoginAsync(merger);

        async Task<Pair> OwnPairAsync(string name) => new(
            await CreateAsync<CompanyDto>(mergerClient, Companies, new SaveCompanyRequest($"{name} Kaynak A.Ş.")),
            await CreateAsync<CompanyDto>(mergerClient, Companies, new SaveCompanyRequest($"{name} Hedef A.Ş.")));

        var pair = await OwnPairAsync("Gizli");
        var account = await AccountAsync(client, pair.From, companyId: other.Id);
        var cargo = Cargo(pair.From);
        cargo["senderPartyId"] = pair.From.ToString();
        cargo["receiverPartyId"] = pair.From.ToString();
        cargo["companyId"] = other.Id.ToString();
        var request = await RecordAsync(client, "logistics.transport-request", cargo);
        var approval = await client.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.True(approval.StatusCode == HttpStatusCode.OK, await approval.Content.ReadAsStringAsync());
        request = (await approval.Content.ReadFromJsonAsync<RecordResponse>())!;
        var shipment = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/logistics.shipment/{request.Values["shipmentId"]!.GetValue<string>()}"))!;
        foreach (var record in new[] { account, request, shipment })
        {
            Assert.Equal(other.Id.ToString(), record.Values["companyId"]!.GetValue<string>());
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await mergerClient.GetAsync($"/api/records/accounting.account/{account.Id}")).StatusCode);

        var preview = await MergeAsync(mergerClient, Companies, pair.Source.Id, pair.Target.Id);

        string[] labels =
        [
            "cari hesap",
            "taşıma talebi (müşteri)", "taşıma talebi (gönderen)", "taşıma talebi (alıcı)",
            "sevkiyat (müşteri)", "sevkiyat (gönderen)", "sevkiyat (alıcı)",
        ];
        foreach (var label in labels)
        {
            Assert.Equal(1, Assert.Single(preview.Impacts, i => i.Label == $"{label} başvurusu yeni kayda taşınır").Count);
        }

        Assert.Equal(pair.To.ToString(), (await ReadAsync(client, account)).Values["partyId"]!.GetValue<string>());
        foreach (var record in new[] { request, shipment })
        {
            var after = await ReadAsync(client, record);
            foreach (var field in new[] { "customerPartyId", "senderPartyId", "receiverPartyId" })
            {
                Assert.True(pair.To.ToString() == after.Values[field]?.GetValue<string>(), $"{after.EntityKey}.{field} taşınmadı");
            }

            Assert.True(after.Version > record.Version, $"{after.EntityKey} sürümü artmadı");
        }

        // Erişilemeyen şirketteki cari çakışması da engeller.
        var clash = await OwnPairAsync("Çakışan");
        var clashing = new List<RecordResponse>
        {
            await AccountAsync(client, clash.From, companyId: other.Id),
            await AccountAsync(client, clash.To, companyId: other.Id),
        };
        await AssertBlockedAsync(mergerClient, client, Companies, clash.Source.Id, clash.Target.Id, clashing, "Cari hesap: 1 cari");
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

    // Plan çakışma görmez, çakışma kayıt anında benzersiz dizinde çıkar: hedefin cari para birimi henüz onaylanmamış bir işlemde
    // kaynağınkine çevrilir (READ_COMMITTED_SNAPSHOT nedeniyle plan eski değeri okur, yazma ise bekler).
    [Fact]
    public async Task A_unique_clash_at_save_time_moves_nothing_and_is_not_a_server_error()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var pair = await PairAsync(client, "Yarış");
        var lane = await LaneAsync(client, pair.From);
        var account = await AccountAsync(client, pair.From);
        var other = await AccountAsync(client, pair.To, "USD");
        var request = await RequestAsync(client, Companies, pair.Source.Id, pair.Target.Id);

        HttpResponseMessage response;
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.Equal(1, await db.Database.ExecuteSqlAsync($"UPDATE accounting.Accounts SET Currency = 'TRY' WHERE Id = {other.Id}"));
            var merging = client.PostAsJsonAsync($"{Companies}/{pair.Target.Id}/merge", request);
            await Task.Delay(TimeSpan.FromSeconds(5));
            await transaction.CommitAsync();
            response = await merging;
        }

        // Olağan sırada plan çakışmayı görmez ve kayıt benzersiz dizinde bekler (409). Yavaş ortamda istek plana commit'ten sonra
        // ulaşırsa çakışmayı plan yakalar (422). İkisinde de sunucu hatası olmamalı ve hiçbir başvuru taşınmamalıdır.
        Assert.True(
            response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
            $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Companies}/{pair.Source.Id}")).StatusCode);
        foreach (var record in new[] { lane, account })
        {
            var after = await ReadAsync(client, record);
            Assert.Equal(record.Version, after.Version);
            Assert.Equal(pair.From.ToString(), after.Values["partyId"]!.GetValue<string>());
        }
    }

    private static void AssertImpacts(MergePreviewDto preview, params (string Label, int Count)[] expected)
    {
        foreach (var (label, count) in expected)
        {
            Assert.Equal(count, Assert.Single(preview.Impacts, i => i.Label == $"{label} başvurusu yeni kayda taşınır").Count);
        }
    }

    private static async Task AssertBlockedAsync(
        HttpClient client, HttpClient reader, string url, Guid sourceId, Guid targetId, IReadOnlyList<RecordResponse> records,
        params string[] blockers)
    {
        var before = new List<RecordResponse>();
        foreach (var record in records)
        {
            before.Add(await ReadAsync(reader, record));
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
            var after = await ReadAsync(reader, record);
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
