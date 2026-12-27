using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Files;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0013: mükerrer önerisi (kesin ve olası eşleşme), mevcut ortak kaydı seçerek uzantı oluşturma ve güvenli birleştirme
/// (izin, kapsam, sürüm, tek işlem, iz, tekrar koruması, engeller).
/// </summary>
public class CustomerMergeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Companies = "/api/crm/companies";
    private const string Contacts = "/api/crm/contacts";
    private const string Links = "/api/crm/company-contacts";

    private static readonly string[] MergeAccess =
    [
        CompaniesRead, CompaniesWrite, CompaniesMerge, ContactsRead, ContactsWrite, ContactsMerge, OpportunitiesRead, OpportunitiesWrite,
        ActivitiesRead, ActivitiesWrite,
    ];

    [Fact]
    public async Task Company_merge_moves_related_records_merges_twins_and_leaves_a_trace()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Acme Lojistik A.Ş.", TaxNumber: "1111111111", Phone: "0216 555 00 11"));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("ACME Lojistik Anonim Şirketi", Phone: "0212 111 22 33", City: "Gebze"));
        var ali = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ali", "Veli"));
        var zeynep = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Zeynep", "Kaya"));

        // Ali iki firmada da aktif (ikiz ilişki); Zeynep yalnızca kaynakta ve oradaki ana irtibat.
        var aliTarget = await CreateAsync<CompanyContactDto>(client, Links, new SaveCompanyContactRequest(target.Id, ali.Id, Roles: ["Purchasing"]));
        var aliSource = await CreateAsync<CompanyContactDto>(client, Links, new SaveCompanyContactRequest(source.Id, ali.Id, Roles: ["Finance"], IsDecisionMaker: true));
        var zeynepSource = await CreateAsync<CompanyContactDto>(client, Links, new SaveCompanyContactRequest(source.Id, zeynep.Id, Roles: ["Technical"], IsPrimary: true));
        await CreateAsync<PersonContactPointDto>(client, "/api/crm/person-contact-points",
            new SavePersonContactPointRequest(ali.Id, "ali.fin@acme.test", "Email", aliSource.Id));
        var depot = await CreateAsync<LocationDto>(client, "/api/crm/locations", new SaveLocationRequest(source.Id, "Gebze deposu", "GEB"));
        await CreateAsync<AddressDto>(client, "/api/crm/addresses", new SaveAddressRequest(source.Id, "Organize Sanayi 1", City: "Gebze"));
        await CreateAsync<AddressDto>(client, "/api/crm/addresses", new SaveAddressRequest(target.Id, "Merkez cad. 5", IsPrimary: true, City: "İstanbul"));
        var child = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Alt Firma Ltd."));
        await CreateAsync<CompanyRelationDto>(client, "/api/crm/company-relations", new SaveCompanyRelationRequest(source.Id, child.Id));
        await CreateAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Yıllık anlaşma", source.Id));
        await CreateAsync<ActivityDto>(client, "/api/crm/activities", new SaveActivityRequest("Ara", CompanyId: source.Id));

        // Önizleme yazmaz: kaynak yerinde kalır.
        (source, target) = (await GetAsync<CompanyDto>(client, Companies, source.Id), await GetAsync<CompanyDto>(client, Companies, target.Id));
        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version, new() { ["phone"] = "source", ["city"] = "source" });
        var preview = await PostAsync<MergePreviewDto>(client, $"{Companies}/{target.Id}/merge/preview", request);
        Assert.Empty(preview.Blockers);
        // Hedefin değeri doluysa hedef önerilir; boşsa kaynak önerilir (kaynağın vergi no'su boş, hedefinki dolu).
        Assert.Contains(preview.Fields, f => f.Field == "phone" && f.Suggested == "target");
        Assert.Contains(preview.Impacts, i => i.Label.Contains("hedefteki ilişkiyle birleşir") && i.Count == 1);
        Assert.Contains(preview.Impacts, i => i.Label == "Kişi ilişkisi taşınır" && i.Count == 1);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Companies}/{source.Id}")).StatusCode);
        Assert.Equal(1, (await client.GetFromJsonAsync<CrmPage<LocationDto>>($"/api/crm/locations?companyId={source.Id}"))!.TotalCount);

        var merged = await PostAsync<MergeResultDto>(client, $"{Companies}/{target.Id}/merge", request);
        Assert.Equal(target.Id, merged.TargetId);
        Assert.True(merged.TargetVersion > target.Version);

        // Kaynak kalktı; eski kimlik hedefe çözülür.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Companies}/{source.Id}")).StatusCode);
        var trace = (await client.GetFromJsonAsync<MergedRecordDto>($"{Companies}/merged/{source.Id}"))!;
        Assert.Equal(target.Id, trace.TargetId);

        // Seçilen alanlar kaynaktan geldi, seçilmeyen hedefte kaldı.
        var result = await GetAsync<CompanyDto>(client, Companies, target.Id);
        Assert.Equal("0212 111 22 33", result.Phone);
        Assert.Equal("Gebze", result.City);
        Assert.Equal("Acme Lojistik A.Ş.", result.Name);
        Assert.Equal("1111111111", result.TaxNumber);

        // İki firmanın da ana telefonu vardı: seçilen kaynağınki ana oldu, hedefinki ikincil kaldı (tek ana nokta).
        var phones = (await client.GetFromJsonAsync<CrmPage<ContactPointDto>>($"/api/crm/contact-points?companyId={target.Id}&channel=Phone"))!.Items;
        Assert.Equal(2, phones.Count);
        Assert.Equal("0212 111 22 33", Assert.Single(phones, p => p.IsPrimary).Value);

        // İlişkiler: ikiz birleşti (roller birleşik), Zeynep taşındı ve ana irtibat oldu; kişilerin firması hedef.
        var links = (await client.GetFromJsonAsync<CrmPage<CompanyContactDto>>($"{Links}?companyId={target.Id}"))!.Items;
        Assert.Equal(2, links.Count);
        var mergedAli = Assert.Single(links, l => l.ContactId == ali.Id);
        Assert.Equal(aliTarget.Id, mergedAli.Id);
        Assert.Contains("Purchasing", mergedAli.Roles);
        Assert.Contains("Finance", mergedAli.Roles);
        Assert.True(mergedAli.IsDecisionMaker);
        Assert.True(Assert.Single(links, l => l.ContactId == zeynep.Id).IsPrimary);
        Assert.Equal(target.Id, (await GetAsync<ContactDto>(client, Contacts, zeynep.Id)).CompanyId);
        Assert.Equal(target.Id, (await GetAsync<ContactDto>(client, Contacts, ali.Id)).CompanyId);

        // İlişkiye özel iletişim noktası ikiz ilişkiye geçti.
        var points = (await client.GetFromJsonAsync<CrmPage<PersonContactPointDto>>($"/api/crm/person-contact-points?contactId={ali.Id}"))!.Items;
        Assert.Equal(aliTarget.Id, Assert.Single(points, p => p.Value == "ali.fin@acme.test").CompanyContactId);

        // Lokasyon, adres (ana adres hedefinki kaldı), firma ilişkisi, fırsat ve aktivite hedefte.
        Assert.Equal(target.Id, (await client.GetFromJsonAsync<CrmPage<LocationDto>>("/api/crm/locations?companyId=" + target.Id))!.Items.Single().CompanyId);
        var addresses = (await client.GetFromJsonAsync<CrmPage<AddressDto>>($"/api/crm/addresses?companyId={target.Id}"))!.Items;
        // Kaynakta şehir alanının aynası olan ana adres ve bir ek adres, hedefte "Merkez cad. 5" vardı. "city" kaynaktan seçildiği için
        // ana adres kaynağın içeriğini aldı; hedefin eski ana adresi ikincil olarak kaldı (hiçbir adres kaybolmadı, tek ana adres var).
        Assert.Equal(3, addresses.Count);
        Assert.Equal("Gebze", Assert.Single(addresses, a => a.IsPrimary).City);
        Assert.Contains(addresses, a => a.Line1 == "Merkez cad. 5" && !a.IsPrimary);
        Assert.Contains(addresses, a => a.Line1 == "Organize Sanayi 1");
        Assert.Equal(target.Id, (await client.GetFromJsonAsync<CrmPage<CompanyRelationDto>>("/api/crm/company-relations?parentCompanyId=" + target.Id))!.Items.Single().ParentCompanyId);
        Assert.Equal(1, (await client.GetFromJsonAsync<CrmPage<OpportunityDto>>("/api/crm/opportunities?companyId=" + target.Id))!.TotalCount);
        Assert.Equal(1, (await client.GetFromJsonAsync<CrmPage<ActivityDto>>("/api/crm/activities?companyId=" + target.Id))!.TotalCount);
        _ = depot;

        // Aynı istek tekrarlanırsa sessizce başarılı olmaz; kaynağın zaten birleştirildiği söylenir.
        var replay = await client.PostAsJsonAsync($"{Companies}/{target.Id}/merge", request);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Contains("zaten birleştirilmiş", await replay.Content.ReadAsStringAsync());

        // Hedefin geçmişinde birleştirme görünür.
        var history = await client.GetStringAsync($"/api/records/crm.company/{target.Id}/history");
        Assert.Contains(source.Id.ToString(), history);
    }

    [Fact]
    public async Task Stale_versions_and_concurrent_merges_leave_data_consistent()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Yarış Kaynak A.Ş."));
        var one = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Yarış Hedef Bir A.Ş."));
        var two = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Yarış Hedef İki A.Ş."));
        await CreateAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", source.Id));

        // Eski sürümle birleştirme 409; hiçbir şey taşınmaz.
        var stale = await client.PostAsJsonAsync($"{Companies}/{one.Id}/merge", new MergeRecordsRequest(source.Id, source.Version - 1, one.Version));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Companies}/{source.Id}")).StatusCode);

        // Aynı kaynağı iki hedefe birlikte birleştiren iki istekten yalnızca biri başarılı olur.
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync($"{Companies}/{one.Id}/merge", new MergeRecordsRequest(source.Id, source.Version, one.Version)),
            client.PostAsJsonAsync($"{Companies}/{two.Id}/merge", new MergeRecordsRequest(source.Id, source.Version, two.Version)));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Contains((int)r.StatusCode, new[] { 404, 409, 422 }));

        // Fırsat tam olarak bir hedefe taşındı (kaybolmadı, çoğalmadı).
        var counts = new[] { one.Id, two.Id }.Select(async id =>
            (await client.GetFromJsonAsync<CrmPage<OpportunityDto>>("/api/crm/opportunities?companyId=" + id))!.TotalCount);
        Assert.Equal(1, (await Task.WhenAll(counts)).Sum());
    }

    [Fact]
    public async Task Merge_needs_its_own_permission_and_both_records_in_the_callers_scope_and_tenant()
    {
        var (tenant, admin) = await SetUpAsync();
        var rep = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, MergeAccess, Scope.Own, rep);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, CompaniesWrite], Scope.All, writer);
        using var adminClient = await LoginAsync(admin);
        using var repClient = await LoginAsync(rep);
        using var writerClient = await LoginAsync(writer);
        var mineA = await CreateAsync<CompanyDto>(repClient, Companies, new SaveCompanyRequest("Benim A"));
        var mineB = await CreateAsync<CompanyDto>(repClient, Companies, new SaveCompanyRequest("Benim B"));
        var others = await CreateAsync<CompanyDto>(adminClient, Companies, new SaveCompanyRequest("Yöneticinin firması"));

        // Birleştirme izni olmadan 403 (yazma izni yetmez).
        var denied = await writerClient.PostAsJsonAsync($"{Companies}/{mineA.Id}/merge", new MergeRecordsRequest(mineB.Id, mineB.Version, mineA.Version));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writerClient.PostAsJsonAsync($"{Companies}/{mineA.Id}/merge/preview", new MergeRecordsRequest(mineB.Id, 1, 1))).StatusCode);

        // Kapsam dışı kayıt kaynak da hedef de olamaz: var olmayan kayıtla aynı cevap (404).
        Assert.Equal(HttpStatusCode.NotFound,
            (await repClient.PostAsJsonAsync($"{Companies}/{mineA.Id}/merge", new MergeRecordsRequest(others.Id, others.Version, mineA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await repClient.PostAsJsonAsync($"{Companies}/{others.Id}/merge/preview", new MergeRecordsRequest(mineA.Id, mineA.Version, others.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync($"{Companies}/{others.Id}")).StatusCode);

        // Kapsamındaki iki kayıt birleşir; eski kimliğin izini kapsam dışındaki göremez.
        var ok = await repClient.PostAsJsonAsync($"{Companies}/{mineA.Id}/merge", new MergeRecordsRequest(mineB.Id, mineB.Version, mineA.Version));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await repClient.GetAsync($"{Companies}/merged/{mineB.Id}")).StatusCode);

        // Başka tenant'ın kayıtları görünmez.
        var (_, foreignAdmin) = await SetUpAsync();
        using var foreignClient = await LoginAsync(foreignAdmin);
        var foreignTarget = await CreateAsync<CompanyDto>(foreignClient, Companies, new SaveCompanyRequest("Yabancı hedef"));
        Assert.Equal(HttpStatusCode.NotFound,
            (await foreignClient.PostAsJsonAsync($"{Companies}/{foreignTarget.Id}/merge", new MergeRecordsRequest(others.Id, others.Version, foreignTarget.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreignClient.GetAsync($"{Companies}/merged/{mineB.Id}")).StatusCode);
    }

    [Fact]
    public async Task Merge_refuses_unresolved_conflicts_changes_nothing_and_rejects_bad_requests()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Çakışma Hedef A.Ş."));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Çakışma Kaynak A.Ş."));

        // Kendisiyle ve bilinmeyen alan seçimiyle birleştirme reddedilir.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync($"{Companies}/{target.Id}/merge", new MergeRecordsRequest(target.Id, target.Version, target.Version))).StatusCode);
        var unknown = await client.PostAsJsonAsync($"{Companies}/{target.Id}/merge",
            new MergeRecordsRequest(source.Id, source.Version, target.Version, new() { ["yok"] = "source" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync($"{Companies}/{target.Id}/merge",
                new MergeRecordsRequest(source.Id, source.Version, target.Version, new() { ["phone"] = "ikisi" }))).StatusCode);

        // Aynı lokasyon kodu iki firmada da varsa birleştirme engellenir ve hiçbir şey taşınmaz.
        await CreateAsync<LocationDto>(client, "/api/crm/locations", new SaveLocationRequest(target.Id, "Depo", "D1"));
        await CreateAsync<LocationDto>(client, "/api/crm/locations", new SaveLocationRequest(source.Id, "Depo (eski)", "d1"));
        await CreateAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Taşınmamalı", source.Id));
        (source, target) = (await GetAsync<CompanyDto>(client, Companies, source.Id), await GetAsync<CompanyDto>(client, Companies, target.Id));
        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version);
        var preview = await PostAsync<MergePreviewDto>(client, $"{Companies}/{target.Id}/merge/preview", request);
        Assert.Contains(preview.Blockers, b => b.Contains("Lokasyon kodu"));
        var refused = await client.PostAsJsonAsync($"{Companies}/{target.Id}/merge", request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Companies}/{source.Id}")).StatusCode);
        Assert.Equal(1, (await client.GetFromJsonAsync<CrmPage<OpportunityDto>>("/api/crm/opportunities?companyId=" + source.Id))!.TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Companies}/merged/{source.Id}")).StatusCode);

        // Tüzel kişi ile gerçek kişi firması birleştirilmez.
        var person = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Şahıs Firması", TaxNumber: "12345678901", Kind: "Individual"));
        var kinds = await PostAsync<MergePreviewDto>(client, $"{Companies}/{target.Id}/merge/preview", new MergeRecordsRequest(person.Id, person.Version, target.Version));
        Assert.Contains(kinds.Blockers, b => b.Contains("gerçek kişi"));

        // Firma ilişkilerinde döngü oluşturacak birleştirme engellenir: T→X ve X→S iken S, T'ye katılamaz.
        var t = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Döngü T"));
        var x = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Döngü X"));
        var s = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Döngü S"));
        await CreateAsync<CompanyRelationDto>(client, "/api/crm/company-relations", new SaveCompanyRelationRequest(t.Id, x.Id));
        await CreateAsync<CompanyRelationDto>(client, "/api/crm/company-relations", new SaveCompanyRelationRequest(x.Id, s.Id));
        (s, t) = (await GetAsync<CompanyDto>(client, Companies, s.Id), await GetAsync<CompanyDto>(client, Companies, t.Id));
        var cycle = await PostAsync<MergePreviewDto>(client, $"{Companies}/{t.Id}/merge/preview", new MergeRecordsRequest(s.Id, s.Version, t.Version));
        Assert.Contains(cycle.Blockers, b => b.Contains("döngü"));

        // Hedefte vergi no yokken kaynaktaki seçilirse hedef alır (kaynak aynı işlemde silinir; benzersizlik bozulmaz).
        var withTax = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Vergili Kaynak", TaxNumber: "2222222222"));
        var without = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Vergisiz Hedef"));
        var taxed = await client.PostAsJsonAsync($"{Companies}/{without.Id}/merge",
            new MergeRecordsRequest(withTax.Id, withTax.Version, without.Version, new() { ["taxNumber"] = "source" }));
        Assert.Equal(HttpStatusCode.OK, taxed.StatusCode);
        Assert.Equal("2222222222", (await GetAsync<CompanyDto>(client, Companies, without.Id)).TaxNumber);
    }

    [Fact]
    public async Task Contact_merge_unifies_relationships_points_and_references()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Kişi Birleştirme A.Ş."));
        var other = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("İkinci Firma A.Ş."));
        var target = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Mehmet", "Yılmaz", Title: "Müdür"));
        var source = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Mehmet", "Yilmaz", Notes: "Eski kayıt notu"));
        var targetLink = await CreateAsync<CompanyContactDto>(client, Links, new SaveCompanyContactRequest(company.Id, target.Id, Roles: ["Purchasing"]));
        var sourceLink = await CreateAsync<CompanyContactDto>(client, Links, new SaveCompanyContactRequest(company.Id, source.Id, Roles: ["Finance"], IsPrimary: true));
        var sourceOther = await CreateAsync<CompanyContactDto>(client, Links, new SaveCompanyContactRequest(other.Id, source.Id, Roles: ["Technical"]));
        await CreateAsync<PersonContactPointDto>(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(source.Id, "mehmet@yilmaz.test", "Email"));
        await CreateAsync<PersonContactPointDto>(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(target.Id, "mehmet@yilmaz.test", "Email"));
        await CreateAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Kişili fırsat", company.Id, source.Id));
        await CreateAsync<ActivityDto>(client, "/api/crm/activities", new SaveActivityRequest("Görüşme", ContactId: source.Id));
        await CreateAsync<LocationDto>(client, "/api/crm/locations", new SaveLocationRequest(company.Id, "Şube", ContactId: source.Id));

        (source, target) = (await GetAsync<ContactDto>(client, Contacts, source.Id), await GetAsync<ContactDto>(client, Contacts, target.Id));
        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version);
        var preview = await PostAsync<MergePreviewDto>(client, $"{Contacts}/{target.Id}/merge/preview", request);
        Assert.Empty(preview.Blockers);
        Assert.Equal("Mehmet Yilmaz", preview.SourceName);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Contacts}/{source.Id}")).StatusCode);

        await PostAsync<MergeResultDto>(client, $"{Contacts}/{target.Id}/merge", request);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Contacts}/{source.Id}")).StatusCode);
        Assert.Equal(target.Id, (await client.GetFromJsonAsync<MergedRecordDto>($"{Contacts}/merged/{source.Id}"))!.TargetId);

        // Notlar kaybolmaz; aynı firmadaki iki ilişki birleşti, diğer firma ilişkisi taşındı.
        var merged = await GetAsync<ContactDto>(client, Contacts, target.Id);
        Assert.Equal("Eski kayıt notu", merged.Notes);
        Assert.Equal("Müdür", merged.Title);
        var links = (await client.GetFromJsonAsync<CrmPage<CompanyContactDto>>($"{Links}?contactId={target.Id}"))!.Items;
        Assert.Equal(2, links.Count);
        var same = Assert.Single(links, l => l.CompanyId == company.Id);
        Assert.Equal(targetLink.Id, same.Id);
        Assert.Contains("Finance", same.Roles);
        Assert.True(same.IsPrimary);
        Assert.Single(links, l => l.Id == sourceOther.Id);
        Assert.Empty((await client.GetFromJsonAsync<CrmPage<CompanyContactDto>>($"{Links}?contactId={source.Id}"))!.Items);
        _ = sourceLink;

        // Aynı e-posta tek nokta kalır; fırsat, aktivite ve lokasyon yetkilisi başvuruları hedefte.
        var points = (await client.GetFromJsonAsync<CrmPage<PersonContactPointDto>>($"/api/crm/person-contact-points?contactId={target.Id}"))!.Items;
        Assert.Single(points, p => p.Value == "mehmet@yilmaz.test");
        Assert.Equal(1, (await client.GetFromJsonAsync<CrmPage<OpportunityDto>>("/api/crm/opportunities?contactId=" + target.Id))!.TotalCount);
        Assert.Equal(1, (await client.GetFromJsonAsync<CrmPage<ActivityDto>>("/api/crm/activities?contactId=" + target.Id))!.TotalCount);
        Assert.Equal(target.Id, (await client.GetFromJsonAsync<CrmPage<LocationDto>>($"/api/crm/locations?companyId={company.Id}"))!.Items.Single().ContactId);

        // Ortak kişi kaydı da kalktı.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/records/core.person/{source.PersonId}")).StatusCode);
    }

    [Fact]
    public async Task Company_merge_repoints_shared_person_references_to_the_target_party()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Taraf Hedef A.Ş."));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Taraf Kaynak A.Ş."));

        // Başka bir modülün (Core kişi kaydının) kaynak tarafa başvurusu: birleştirmeden sonra hedef tarafa bakar.
        var person = await client.PostAsJsonAsync("/api/records/core.person",
            new RecordWriteRequest(new JsonObject { ["firstName"] = "Bağımsız", ["lastName"] = "Kişi", ["partyId"] = source.PartyId.ToString() }));
        Assert.Equal(HttpStatusCode.Created, person.StatusCode);
        var personId = (await person.Content.ReadFromJsonAsync<RecordResponse>())!.Id;

        await PostAsync<MergeResultDto>(client, $"{Companies}/{target.Id}/merge", new MergeRecordsRequest(source.Id, source.Version, target.Version));

        var moved = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/core.person/{personId}"))!;
        Assert.Equal(target.PartyId.ToString(), moved.Values["partyId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/records/core.party/{source.PartyId}")).StatusCode);
    }

    [Fact]
    public async Task Company_merge_moves_quotes_leads_and_customer_price_lists()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Teklif Hedef A.Ş."));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Teklif Kaynak A.Ş."));
        var draft = await CreateAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Taslak teklif", source.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        var accepted = await CreateAcceptedQuoteAsync(client, source.Id);
        var open = await CreateAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Açık aday", LastName: "Kaya", CompanyName: "Elle yazılan ad", CompanyId: source.Id));
        var converted = await CreateConvertedLeadAsync(client, source.Id, null);
        var prices = await CreateAsync<PriceListDto>(client, "/api/crm/price-lists",
            new SavePriceListRequest("Özel liste", Scope: "Customer", CompanyId: source.Id));

        var request = await CompanyRequestAsync(client, source.Id, target.Id);
        var preview = await PostAsync<MergePreviewDto>(client, $"{Companies}/{target.Id}/merge/preview", request);
        Assert.Empty(preview.Blockers);
        Assert.Equal(2, Assert.Single(preview.Impacts, i => i.Label == "Teklif taşınır").Count);
        Assert.Equal(2, Assert.Single(preview.Impacts, i => i.Label == "Müşteri adayı başvurusu taşınır").Count);
        Assert.Equal(1, Assert.Single(preview.Impacts, i => i.Label == "Müşteriye özel fiyat listesi taşınır").Count);
        Assert.Equal(source.Id, (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{draft.Id}"))!.CompanyId);

        await PostAsync<MergeResultDto>(client, $"{Companies}/{target.Id}/merge", request);

        foreach (var quote in new[] { draft.Id, accepted.Id })
        {
            Assert.Equal(target.Id, (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote}"))!.CompanyId);
        }

        var after = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{accepted.Id}"))!;
        Assert.Equal(accepted.CustomerNameSnapshot, after.CustomerNameSnapshot);
        Assert.Equal(accepted.GrossTotal, after.GrossTotal);
        Assert.Equal(accepted.Status, after.Status);
        var openAfter = (await client.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{open.Id}"))!;
        Assert.Equal(target.Id, openAfter.CompanyId);
        Assert.Equal("Elle yazılan ad", openAfter.CompanyName);
        var convertedAfter = (await client.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{converted.Id}"))!;
        Assert.Equal(target.Id, convertedAfter.CompanyId);
        Assert.Equal(target.Id, convertedAfter.ConvertedCompanyId);
        Assert.Equal(converted.Version + 1, convertedAfter.Version);
        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(target.Id, (await db.Set<PriceList>().AsNoTracking().SingleAsync(p => p.Id == prices.Id)).CompanyId);
    }

    [Fact]
    public async Task Contact_merge_unifies_opportunity_contacts_and_moves_quotes_and_leads()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Fırsat Kişisi A.Ş."));
        var target = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ece", "Hedef", company.Id));
        var source = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ece", "Kaynak", company.Id));
        var both = await CreateAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("İkisi de", company.Id));
        var only = await CreateAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Yalnız kaynak", company.Id));
        const string links = "/api/crm/opportunity-contacts";
        var twin = await CreateAsync<OpportunityContactDto>(client, links,
            new SaveOpportunityContactRequest(both.Id, target.Id, ["DecisionMaker"], Note: "Hedef notu"));
        await CreateAsync<OpportunityContactDto>(client, links,
            new SaveOpportunityContactRequest(both.Id, source.Id, ["BudgetOwner"], IsPrimary: true, Note: "Kaynak notu"));
        var moved = await CreateAsync<OpportunityContactDto>(client, links, new SaveOpportunityContactRequest(only.Id, source.Id));
        var quote = await CreateAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Kişili teklif", company.Id, ContactId: source.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        var lead = await CreateConvertedLeadAsync(client, company.Id, source.Id);

        (source, target) = (await GetAsync<ContactDto>(client, Contacts, source.Id), await GetAsync<ContactDto>(client, Contacts, target.Id));
        var request = new MergeRecordsRequest(source.Id, source.Version, target.Version);
        var preview = await PostAsync<MergePreviewDto>(client, $"{Contacts}/{target.Id}/merge/preview", request);
        Assert.Empty(preview.Blockers);
        Assert.Contains(preview.Impacts, i => i.Label == "Fırsat kişisi hedefteki kayıtla birleşir" && i.Count == 1);
        Assert.Contains(preview.Impacts, i => i.Label == "Teklif taşınır" && i.Count == 1);

        await PostAsync<MergeResultDto>(client, $"{Contacts}/{target.Id}/merge", request);

        var merged = Assert.Single((await client.GetFromJsonAsync<CrmPage<OpportunityContactDto>>($"{links}?opportunityId={both.Id}"))!.Items);
        Assert.Equal(twin.Id, merged.Id);
        Assert.Equal(target.Id, merged.ContactId);
        Assert.True(merged.IsPrimary);
        Assert.Contains("DecisionMaker", merged.Roles);
        Assert.Contains("BudgetOwner", merged.Roles);
        Assert.Equal("Hedef notu\nKaynak notu", merged.Note);
        var other = Assert.Single((await client.GetFromJsonAsync<CrmPage<OpportunityContactDto>>($"{links}?opportunityId={only.Id}"))!.Items);
        Assert.Equal(moved.Id, other.Id);
        Assert.Equal(target.Id, other.ContactId);
        Assert.Equal(target.Id, (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.ContactId);
        var leadAfter = (await client.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{lead.Id}"))!;
        Assert.Equal(target.Id, leadAfter.ContactId);
        Assert.Equal(target.Id, leadAfter.ConvertedContactId);
    }

    [Theory]
    [InlineData("company")]
    [InlineData("contact")]
    public async Task Merge_moves_bcc_links_and_campaign_targets_and_resolves_their_clashes(string kind)
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var url = kind == "company" ? Companies : Contacts;
        Guid source, target;
        if (kind == "company")
        {
            source = (await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Bağ Kaynak A.Ş."))).Id;
            target = (await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Bağ Hedef A.Ş."))).Id;
        }
        else
        {
            source = (await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Bağ", "Kaynak"))).Id;
            target = (await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Bağ", "Hedef"))).Id;
        }

        var only = await SeedBccAsync(tenant.Id, admin.Id, kind, source);
        var clash = await SeedBccAsync(tenant.Id, admin.Id, kind, source, target);
        var alone = await RunCampaignAsync(client, kind, source);
        var shared = await RunCampaignAsync(client, kind, source, target);

        var request = await RequestAsync(client, url, source, target);
        var preview = await PostAsync<MergePreviewDto>(client, $"{url}/{target}/merge/preview", request);
        Assert.Contains(preview.Impacts, i => i.Label == "E-posta bağı taşınır" && i.Count == 1);
        Assert.Contains(preview.Impacts, i => i.Label == "Aynı e-posta bağı tek kalır" && i.Count == 1);
        Assert.Contains(preview.Impacts, i => i.Label == "Hızlı kampanya hedefi taşınır" && i.Count == 1);

        await PostAsync<MergeResultDto>(client, $"{url}/{target}/merge", request);

        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        foreach (var message in new[] { only, clash })
        {
            var link = Assert.Single(await db.Set<EmailBccLink>().AsNoTracking().Where(l => l.MessageId == message).ToListAsync());
            Assert.Equal(target, kind == "company" ? link.CompanyId : link.ContactId);
        }

        var targets = await db.Set<QuickCampaignTarget>().AsNoTracking()
            .Where(t => t.QuickCampaignId == alone || t.QuickCampaignId == shared).ToListAsync();
        Assert.Equal(target, Assert.Single(targets, t => t.QuickCampaignId == alone).TargetId);
        // Aynı kampanyada hedef zaten vardı: kaynak satırı çalıştırma geçmişi olarak olduğu gibi kalır.
        Assert.Equal(new[] { source, target }.Order(), targets.Where(t => t.QuickCampaignId == shared).Select(t => t.TargetId).Order());
    }

    [Fact]
    public async Task Merge_traces_follow_a_chain_of_merges()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var a = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Zincir A"));
        var b = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Zincir B"));
        var c = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Zincir C"));

        await PostAsync<MergeResultDto>(client, $"{Companies}/{b.Id}/merge", await CompanyRequestAsync(client, a.Id, b.Id));
        await PostAsync<MergeResultDto>(client, $"{Companies}/{c.Id}/merge", await CompanyRequestAsync(client, b.Id, c.Id));

        Assert.Equal(c.Id, (await client.GetFromJsonAsync<MergedRecordDto>($"{Companies}/merged/{a.Id}"))!.TargetId);
        Assert.Equal(c.Id, (await client.GetFromJsonAsync<MergedRecordDto>($"{Companies}/merged/{b.Id}"))!.TargetId);
    }

    [Fact]
    public async Task A_company_with_a_quote_and_an_order_merges_end_to_end()
    {
        var (tenant, admin) = await SetUpAsync();
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        using var client = await LoginAsync(admin);
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Uçtan Uca Hedef"));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Uçtan Uca Kaynak"));
        var quote = await CreateAcceptedQuoteAsync(client, source.Id);
        var order = await CreateAsync<OrderDto>(client, $"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());

        await PostAsync<MergeResultDto>(client, $"{Companies}/{target.Id}/merge", await CompanyRequestAsync(client, source.Id, target.Id));

        var moved = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/orders.order/{order.Id}"))!;
        Assert.Equal(target.PartyId.ToString(), moved.Values["partyId"]!.GetValue<string>());
        Assert.Equal(target.Id, (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.CompanyId);
    }

    [Fact]
    public async Task Internal_references_move_only_with_a_successful_merge_and_stay_inside_the_tenant()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Yetki Hedef"));
        var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Yetki Kaynak"));
        var quote = await CreateAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Teklif", source.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

        var (_, foreignAdmin) = await SetUpAsync();
        using var foreign = await LoginAsync(foreignAdmin);
        var foreignCompany = await CreateAsync<CompanyDto>(foreign, Companies, new SaveCompanyRequest("Yabancı"));
        var foreignQuote = await CreateAsync<QuoteDto>(foreign, "/api/crm/quotes",
            new SaveQuoteRequest("Yabancı teklif", foreignCompany.Id, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, CompaniesWrite], Scope.All, writer);
        using var writerClient = await LoginAsync(writer);
        var merger = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, MergeAccess, Scope.All, merger);
        using var mergerClient = await LoginAsync(merger);

        var request = await CompanyRequestAsync(client, source.Id, target.Id);
        var url = $"{Companies}/{target.Id}/merge";
        Assert.Equal(HttpStatusCode.Forbidden, (await writerClient.PostAsJsonAsync(url, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync(url, request with { SourceVersion = request.SourceVersion - 1 })).StatusCode);
        Assert.Equal(source.Id, (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.CompanyId);

        // Teklif izni olmayan birleştirici: başvurular yine tam taşınır.
        await PostAsync<MergeResultDto>(mergerClient, url, request);

        Assert.Equal(target.Id, (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!.CompanyId);
        var untouched = (await foreign.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{foreignQuote.Id}"))!;
        Assert.Equal(foreignCompany.Id, untouched.CompanyId);
        Assert.Equal(foreignQuote.Version, untouched.Version);
    }

    // Tamlık bekçisi: firma ya da kişiye yabancı anahtarla bağlanan yeni bir tablo eklenirse birleştirme de onu ele almalıdır.
    [Fact]
    public async Task Every_foreign_key_to_companies_and_contacts_is_handled_by_the_merge()
    {
        var (tenant, _) = await SetUpAsync();
        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var keys = await db.Database.SqlQueryRaw<string>(
            """
            SELECT DISTINCT CONCAT(OBJECT_SCHEMA_NAME(k.parent_object_id), '.', OBJECT_NAME(k.parent_object_id), '.', c.name, '>',
                OBJECT_NAME(k.referenced_object_id)) AS Value
            FROM sys.foreign_keys k
            JOIN sys.foreign_key_columns f ON f.constraint_object_id = k.object_id
            JOIN sys.columns c ON c.object_id = f.parent_object_id AND c.column_id = f.parent_column_id
            WHERE k.referenced_object_id IN (OBJECT_ID('crm.Companies'), OBJECT_ID('crm.Contacts')) AND c.name <> 'TenantId'
            """).ToListAsync();

        string[] handled =
        [
            "crm.Activities.CompanyId>Companies", "crm.Activities.ContactId>Contacts", "crm.ActivityParticipants.ContactId>Contacts",
            "crm.Addresses.CompanyId>Companies", "crm.CompanyContacts.CompanyId>Companies", "crm.CompanyContacts.ContactId>Contacts",
            "crm.CompanyRelations.ChildCompanyId>Companies", "crm.CompanyRelations.ParentCompanyId>Companies",
            "crm.ContactPoints.CompanyId>Companies", "crm.ContactPoints.ContactId>Contacts", "crm.Contacts.CompanyId>Companies",
            "crm.Leads.CompanyId>Companies", "crm.Leads.ContactId>Contacts", "crm.Leads.ConvertedCompanyId>Companies",
            "crm.Leads.ConvertedContactId>Contacts", "crm.Locations.CompanyId>Companies", "crm.Locations.ContactId>Contacts",
            "crm.Opportunities.CompanyId>Companies", "crm.Opportunities.ContactId>Contacts",
            "crm.OpportunityContacts.ContactId>Contacts", "crm.PriceLists.CompanyId>Companies", "crm.Quotes.CompanyId>Companies",
            "crm.Quotes.ContactId>Contacts",
        ];
        Assert.Equal(handled.Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Duplicate_suggestions_separate_exact_from_similar_and_ignore_shared_values()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var acme = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Acme Lojistik A.Ş.", TaxNumber: "3333333333"));
        await CreateAsync<ContactPointDto>(client, "/api/crm/contact-points", new SaveContactPointRequest(acme.Id, "satis@acme.test", "Email"));
        await CreateAsync<ContactPointDto>(client, "/api/crm/contact-points", new SaveContactPointRequest(acme.Id, "0850 000 11 22", "Phone", IsShared: true));
        var other = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Tamamen Başka Firma"));
        await CreateAsync<ContactPointDto>(client, "/api/crm/contact-points", new SaveContactPointRequest(other.Id, "0850 000 11 22", "Phone", IsShared: true));

        // Vergi numarası kesin eşleşmedir; ad varyantı ve paylaşılmayan e-posta olası eşleşmedir.
        var exact = (await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Companies}/duplicates?taxNumber=3333333333"))!;
        var hit = Assert.Single(exact);
        Assert.Equal(CrmMatchKinds.Exact, hit.Match);
        Assert.Equal(acme.Id, hit.Id);
        var similar = (await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Companies}/duplicates?name=ACME%20Lojistik%20Anonim%20%C5%9Eirketi&email=SATIS@acme.test"))!;
        var variant = Assert.Single(similar);
        Assert.Equal(CrmMatchKinds.Similar, variant.Match);
        Assert.Contains("Ad benzer", variant.Reasons);
        Assert.Contains("Aynı e-posta", variant.Reasons);

        // Paylaşılan santral eşleşme kanıtı değildir; düzenlenen kaydın kendisi önerilmez.
        Assert.Empty((await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Companies}/duplicates?phone=0850%20000%2011%2022"))!);
        Assert.Empty((await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Companies}/duplicates?taxNumber=3333333333&excludeId={acme.Id}"))!);

        // Kişide yalnızca olası eşleşme vardır; aynı e-posta farklı kişide paylaşılansa eşleşme sayılmaz.
        var ayse = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ayşe", "Demir"));
        var can = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Can", "Öztürk"));
        await CreateAsync<PersonContactPointDto>(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(ayse.Id, "ayse@demir.test", "Email"));
        await CreateAsync<PersonContactPointDto>(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(can.Id, "info@ortak.test", "Email", IsShared: true));
        var byName = (await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Contacts}/duplicates?firstName=Ayse&lastName=Demir&email=ayse@demir.test"))!;
        var person = Assert.Single(byName);
        Assert.Equal(CrmMatchKinds.Similar, person.Match);
        Assert.Contains("Aynı ad ve soyad", person.Reasons);
        Assert.Empty((await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Contacts}/duplicates?email=info@ortak.test"))!);
    }

    [Fact]
    public async Task An_existing_shared_record_can_be_selected_to_create_the_crm_extension()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);

        // Başka bir modülde (ortak kayıt olarak) açılmış firma: CRM uzantısı yok; öneri onu kimliğiyle verir.
        var party = await client.PostAsJsonAsync("/api/records/core.party",
            new RecordWriteRequest(new JsonObject { ["name"] = "Lojistik Müşterisi A.Ş.", ["taxNumber"] = "4444444444" }));
        Assert.Equal(HttpStatusCode.Created, party.StatusCode);
        var partyId = (await party.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
        var suggestion = Assert.Single((await client.GetFromJsonAsync<List<DuplicateCandidateDto>>($"{Companies}/duplicates?taxNumber=4444444444"))!);
        Assert.Null(suggestion.Id);
        Assert.Equal(partyId, suggestion.SharedId);
        Assert.Equal(CrmMatchKinds.Exact, suggestion.Match);

        // Seçilen kayıtla CRM uzantısı açılır (yeni taraf açılmaz); ikinci deneme reddedilir.
        var company = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest("Lojistik Müşterisi A.Ş.", PartyId: partyId));
        Assert.Equal(partyId, company.PartyId);
        Assert.Equal("4444444444", company.TaxNumber);
        var again = await client.PostAsJsonAsync(Companies, new SaveCompanyRequest("Yine", PartyId: partyId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Contains("partyId", await again.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync(Companies, new SaveCompanyRequest("Yok", PartyId: Guid.NewGuid()))).StatusCode);

        // Kişide aynı akış: mevcut ortak kişiyle CRM kişisi açılır.
        var person = await client.PostAsJsonAsync("/api/records/core.person",
            new RecordWriteRequest(new JsonObject { ["firstName"] = "Ortak", ["lastName"] = "Kişi" }));
        var personId = (await person.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
        var contact = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest("Ortak", "Kişi", PersonId: personId));
        Assert.Equal(personId, contact.PersonId);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync(Contacts, new SaveContactRequest("Ortak", "Kişi", PersonId: personId))).StatusCode);
    }

    [Theory]
    [InlineData("company")]
    [InlineData("contact")]
    public async Task Merge_moves_notes_and_files_of_the_extension_and_the_shared_record(string kind)
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var (url, target, source) = await CreatePairAsync(client, kind, "Ek");
        var kept = new List<SeededAttachments>();
        foreach (var (key, id, targetId) in new[] { (source.Key, source.Id, target.Id), (source.SharedKey, source.SharedId, target.SharedId) })
        {
            kept.Add(await SeedAttachmentsAsync(client, key, id, targetId));
        }

        var request = await RequestAsync(client, url, source.Id, target.Id);
        var preview = await PostAsync<MergePreviewDto>(client, $"{url}/{target.Id}/merge/preview", request);
        Assert.Equal(2, Assert.Single(preview.Impacts, i => i.Label == "Not taşınır").Count);
        Assert.Equal(2, Assert.Single(preview.Impacts, i => i.Label == "Dosya taşınır").Count);

        var merged = await PostAsync<MergeResultDto>(client, $"{url}/{target.Id}/merge", request);
        Assert.Equal(2, Assert.Single(merged.Impacts, i => i.Label == "Not taşınır").Count);
        Assert.Equal(2, Assert.Single(merged.Impacts, i => i.Label == "Dosya taşınır").Count);

        foreach (var item in kept)
        {
            // Not hedefte listelenir; yazarı ve tarihi aynıdır.
            var note = Assert.Single(await NotesAsync(client, item.Key, item.TargetId));
            Assert.Equal(item.Note.Id, note.Id);
            Assert.Equal(item.Note.Values["createdByUserId"]!.GetValue<string>(), note.Values["createdByUserId"]!.GetValue<string>());
            Assert.Equal(item.Note.Values["createdAt"]!.GetValue<string>(), note.Values["createdAt"]!.GetValue<string>());
            Assert.Equal(item.Note.Version, note.Version);

            // Dosya ve not eki indirilir.
            var file = Assert.Single(await FilesAsync(client, item.Key, item.TargetId));
            Assert.Equal(item.File.Id, file.Id);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
            var attachment = Assert.Single(await FilesAsync(client, "core.note", note.Id));
            Assert.Equal(item.NoteFile.Id, attachment.Id);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/files/{attachment.Id}/content")).StatusCode);
        }

        Assert.Equal((0, 0), await CountAttachmentsAsync(tenant.Id, source.Id, source.SharedId));
        Assert.Equal((2, 2), await CountAttachmentsAsync(tenant.Id, target.Id, target.SharedId));
    }

    [Fact]
    public async Task Preview_and_a_stale_merge_leave_notes_and_files_on_the_source()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var (url, target, source) = await CreatePairAsync(client, "company", "Eski");
        await SeedAttachmentsAsync(client, source.Key, source.Id, target.Id);
        await SeedAttachmentsAsync(client, source.SharedKey, source.SharedId, target.SharedId);

        var request = await RequestAsync(client, url, source.Id, target.Id);
        await PostAsync<MergePreviewDto>(client, $"{url}/{target.Id}/merge/preview", request);
        Assert.Equal((2, 2), await CountAttachmentsAsync(tenant.Id, source.Id, source.SharedId));

        var stale = await client.PostAsJsonAsync($"{url}/{target.Id}/merge", request with { SourceVersion = request.SourceVersion - 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal((2, 2), await CountAttachmentsAsync(tenant.Id, source.Id, source.SharedId));
        Assert.Equal((0, 0), await CountAttachmentsAsync(tenant.Id, target.Id, target.SharedId));
    }

    [Fact]
    public async Task Notes_and_files_do_not_move_without_merge_permission_or_from_another_tenant()
    {
        var (tenant, admin) = await SetUpAsync();
        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, CompaniesWrite], Scope.All, writer);
        using var client = await LoginAsync(admin);
        using var writerClient = await LoginAsync(writer);
        var (url, target, source) = await CreatePairAsync(client, "company", "Yetki");
        await SeedAttachmentsAsync(client, source.Key, source.Id, target.Id);
        await SeedAttachmentsAsync(client, source.SharedKey, source.SharedId, target.SharedId);
        var request = await RequestAsync(client, url, source.Id, target.Id);

        var (foreign, foreignAdmin) = await SetUpAsync();
        using var foreignClient = await LoginAsync(foreignAdmin);
        var (_, foreignTarget, foreignSource) = await CreatePairAsync(foreignClient, "company", "Yabancı");
        await SeedAttachmentsAsync(foreignClient, foreignSource.Key, foreignSource.Id, foreignTarget.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await writerClient.PostAsJsonAsync($"{url}/{target.Id}/merge", request)).StatusCode);
        var foreignRequest = await RequestAsync(foreignClient, url, foreignSource.Id, foreignTarget.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await foreignClient.PostAsJsonAsync($"{url}/{foreignTarget.Id}/merge",
            request with { TargetVersion = foreignRequest.TargetVersion })).StatusCode);
        Assert.Equal((2, 2), await CountAttachmentsAsync(tenant.Id, source.Id, source.SharedId));
        Assert.Equal((0, 0), await CountAttachmentsAsync(tenant.Id, target.Id, target.SharedId));

        // Bir tenant'taki birleştirme ötekinin not ve dosyalarına dokunmaz.
        await PostAsync<MergeResultDto>(client, $"{url}/{target.Id}/merge", request);
        Assert.Equal((1, 1), await CountAttachmentsAsync(foreign.Id, foreignSource.Id, foreignSource.SharedId));
        Assert.Equal((0, 0), await CountAttachmentsAsync(foreign.Id, foreignTarget.Id, foreignTarget.SharedId));
    }

    [Fact]
    public async Task Merge_keeps_both_files_when_the_two_records_hold_the_same_content()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var (url, target, source) = await CreatePairAsync(client, "company", "Aynı");
        var content = Guid.NewGuid().ToString();
        var first = await UploadAsync(client, target.Key, target.Id, "Sözleşme.pdf", content);
        var second = await UploadAsync(client, source.Key, source.Id, "Sözleşme.pdf", content);
        Assert.Equal(first.Sha256, second.Sha256);

        await PostAsync<MergeResultDto>(client, $"{url}/{target.Id}/merge", await RequestAsync(client, url, source.Id, target.Id));

        var files = await FilesAsync(client, target.Key, target.Id);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), files.Select(f => f.Id).Order());
    }

    private sealed record MergeSide(string Key, Guid Id, string SharedKey, Guid SharedId);

    private sealed record SeededAttachments(string Key, Guid TargetId, RecordResponse Note, StoredFileDto File, StoredFileDto NoteFile);

    private static async Task<(string Url, MergeSide Target, MergeSide Source)> CreatePairAsync(HttpClient client, string kind, string prefix)
    {
        if (kind == "company")
        {
            var target = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{prefix} Hedef A.Ş."));
            var source = await CreateAsync<CompanyDto>(client, Companies, new SaveCompanyRequest($"{prefix} Kaynak A.Ş."));
            return (Companies, Side(target.Id, target.PartyId!.Value), Side(source.Id, source.PartyId!.Value));
        }

        var targetContact = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest(prefix, "Hedef"));
        var sourceContact = await CreateAsync<ContactDto>(client, Contacts, new SaveContactRequest(prefix, "Kaynak"));
        return (Contacts,
            new MergeSide("crm.contact", targetContact.Id, "core.person", targetContact.PersonId!.Value),
            new MergeSide("crm.contact", sourceContact.Id, "core.person", sourceContact.PersonId!.Value));

        static MergeSide Side(Guid id, Guid partyId) => new("crm.company", id, "core.party", partyId);
    }

    // Kaynak kayda bir not, bir dosya ve nota bir ek.
    private static async Task<SeededAttachments> SeedAttachmentsAsync(HttpClient client, string key, Guid id, Guid targetId)
    {
        var response = await client.PostAsJsonAsync("/api/records/core.note", new RecordWriteRequest(new JsonObject
        {
            ["parentEntityKey"] = key,
            ["parentId"] = id.ToString(),
            ["body"] = $"{key} notu",
        }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var note = (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
        note = (await client.GetFromJsonAsync<RecordResponse>($"/api/records/core.note/{note.Id}"))!;
        var file = await UploadAsync(client, key, id, "Belge.pdf", Guid.NewGuid().ToString());
        var noteFile = await UploadAsync(client, "core.note", note.Id, "Ek.pdf", Guid.NewGuid().ToString());
        return new SeededAttachments(key, targetId, note, file, noteFile);
    }

    private static async Task<StoredFileDto> UploadAsync(HttpClient client, string key, Guid id, string fileName, string content)
    {
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes($"%PDF-1.7\n{content}\n"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(key), "entityKey" },
            { new StringContent(id.ToString()), "recordId" },
            { file, "file", fileName },
        };
        var response = await client.PostAsync("/api/files", form);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<StoredFileDto>())!;
    }

    private static async Task<IReadOnlyList<RecordResponse>> NotesAsync(HttpClient client, string key, Guid id) =>
        (await client.GetFromJsonAsync<RecordPageResponse>($"/api/records/core.note?parentEntityKey={key}&parentId={id}"))!.Items;

    private static async Task<List<StoredFileDto>> FilesAsync(HttpClient client, string key, Guid id) =>
        (await client.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey={key}&recordId={id}"))!;

    // Verilen kimliklere bakan not ve dosya satırı sayısı (not ekleri nota bağlı olduğundan sayılmaz).
    private async Task<(int Notes, int Files)> CountAttachmentsAsync(Guid tenantId, params Guid[] ids)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return (await db.RecordNotes.CountAsync(n => ids.Contains(n.ParentId)), await db.StoredFiles.CountAsync(f => ids.Contains(f.RecordId)));
    }

    private static async Task<MergeRecordsRequest> RequestAsync(HttpClient client, string url, Guid sourceId, Guid targetId)
    {
        var source = (await client.GetFromJsonAsync<JsonObject>($"{url}/{sourceId}"))!;
        var target = (await client.GetFromJsonAsync<JsonObject>($"{url}/{targetId}"))!;
        return new MergeRecordsRequest(sourceId, source["version"]!.GetValue<long>(), target["version"]!.GetValue<long>());
    }

    private static Task<MergeRecordsRequest> CompanyRequestAsync(HttpClient client, Guid sourceId, Guid targetId) =>
        RequestAsync(client, Companies, sourceId, targetId);

    private static async Task<QuoteDto> CreateAcceptedQuoteAsync(HttpClient client, Guid companyId)
    {
        var quote = await CreateAsync<QuoteDto>(client, "/api/crm/quotes",
            new SaveQuoteRequest("Kabul edilen teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await CreateAsync<JsonObject>(client, "/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Cihaz", "Free", null, 2m, 1000m, null, "None", 0m, 20m, null, "Standard"));
        foreach (var action in new[] { "present", "record-accepted" })
        {
            var current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
            await PostAsync<QuoteDto>(client, $"/api/crm/quotes/{quote.Id}/{action}", new QuoteTransitionRequest(current.Version));
        }

        return (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
    }

    private static async Task<LeadDto> CreateConvertedLeadAsync(HttpClient client, Guid companyId, Guid? contactId)
    {
        var lead = await CreateAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Dönüşecek aday", LastName: "Demir", Email: "demir@aday.test", NeedDescription: "Filo",
                CompanyId: companyId, ContactId: contactId));
        var qualified = await PostAsync<LeadDto>(client, $"/api/crm/leads/{lead.Id}/qualify", new QualifyLeadRequest(lead.Version));
        var converted = await PostAsync<ConvertLeadResultDto>(client, $"/api/crm/leads/{lead.Id}/convert",
            new ConvertLeadRequest(qualified.Version, CompanyId: companyId, ContactId: contactId));
        return converted.Lead;
    }

    private static async Task<Guid> RunCampaignAsync(HttpClient client, string targetType, params Guid[] ids) =>
        (await PostAsync<QuickCampaignResultDto>(client, "/api/crm/quick-campaigns",
            new RunQuickCampaignRequest("Kampanya", "call", "me", "Arama", targetType, ids))).Id;

    // BCC iletisi posta alıcısı yerine doğrudan yazılır; alanların kurucusu içeride olduğundan yansımayla doldurulur.
    private async Task<Guid> SeedBccAsync(Guid tenantId, Guid userId, string kind, params Guid[] ids)
    {
        var message = new EmailBccMessage();
        void Set(string name, object? value) => typeof(EmailBccMessage).GetProperty(name)!.SetValue(message, value);
        Set(nameof(EmailBccMessage.UserId), userId);
        Set(nameof(EmailBccMessage.MessageId), $"<{Guid.NewGuid():N}@test>");
        Set(nameof(EmailBccMessage.ReceivedAt), DateTimeOffset.UtcNow);
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.Set<EmailBccMessage>().Add(message);
        await db.SaveChangesAsync();
        foreach (var id in ids)
        {
            db.Set<EmailBccLink>().Add(EmailBccLink.For(message.Id, kind == "company" ? id : null, kind == "company" ? null : id));
        }

        await db.SaveChangesAsync();
        return message.Id;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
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

    private static async Task<T> GetAsync<T>(HttpClient client, string url, Guid id) =>
        (await client.GetFromJsonAsync<T>($"{url}/{id}"))!;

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
