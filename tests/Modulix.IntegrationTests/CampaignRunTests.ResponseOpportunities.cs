using System.Net;
using System.Net.Http.Json;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Modules.Crm;
using Modulix.Shared.Communication;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

// Kampanya yanıtından fırsat (ADR-0025). Dört test türü: mutlu yol, hata/doğrulama, tenant izolasyonu, yetki.
public partial class CampaignRunTests
{
    private static readonly string[] CrmForOpportunities =
    [
        CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.ContactsRead,
        CrmModule.Permissions.OpportunitiesRead, CrmModule.Permissions.OpportunitiesWrite,
    ];

    // Özellik: parçalı sınıfta dosyalar arası statik alan ilklendirme sırası belirsizdir.
    private static string[] Seller => [.. Responder, .. CrmForOpportunities];

    private static Task<HttpResponseMessage> OpportunityRawAsync(HttpClient client, Guid responseId, Guid? companyPartyId = null) =>
        client.PostAsJsonAsync($"{ResponsesUrl}/{responseId}/convert-to-opportunity", new ResponseActionRequest(CompanyPartyId: companyPartyId));

    private static async Task<CampaignResponseDto> OpportunityAsync(HttpClient client, Guid responseId, Guid? companyPartyId = null)
    {
        var response = await OpportunityRawAsync(client, responseId, companyPartyId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CampaignResponseDto>())!;
    }

    private static async Task<IReadOnlyList<OpportunityDto>> OpportunitiesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PagedResult<OpportunityDto>>("/api/crm/opportunities?pageSize=50"))!.Items;

    private static async Task AssertUnchangedAsync(HttpClient client, Guid responseId)
    {
        var current = (await client.GetFromJsonAsync<CampaignResponseDto>($"{ResponsesUrl}/{responseId}"))!;
        Assert.Equal(("New", (Guid?)null, (Guid?)null), (current.Status, current.OpportunityId, current.LeadId));
    }

    [Fact]
    public async Task Company_and_person_responses_become_opportunities_once_with_the_campaign_link()
    {
        var w = await WorldAsync();
        var seller = await UserClientAsync(w.Tenant, Seller);
        var (company, contact, _) = await ResponderRecordsAsync(w, seller, "f");
        var other = await CompanyAsync(w.Preparer, "İlişkisiz Tekstil");

        var byCompany = await CreatedAsync(seller, Known(w.Campaign.Id, "Company", company.PartyId!.Value));
        var converted = await OpportunityAsync(seller, byCompany.Id, other.PartyId);
        Assert.Equal(("Converted", (Guid?)null), (converted.Status, converted.LeadId));
        var opportunity = Assert.Single(await OpportunitiesAsync(seller));
        Assert.Equal((converted.OpportunityId!.Value, company.Id, (Guid?)null), (opportunity.Id, opportunity.CompanyId, opportunity.ContactId));
        Assert.Equal((w.Campaign.Id, $"{w.Campaign.Name}: {company.Name}"), (opportunity.CampaignId, opportunity.Title));
        Assert.Contains(converted.OpportunityId.Value.ToString(), await seller.GetStringAsync($"/api/records/marketing.campaign-response/{byCompany.Id}/history"));

        // İkinci dönüşüm (fırsat ya da lead), kapatıp yeniden açtıktan sonra da reddedilir.
        AssertRejected(await OpportunityRawAsync(seller, byCompany.Id), HttpStatusCode.Conflict);
        await ResponseActionAsync(seller, byCompany.Id, "close", "bitti");
        await ResponseActionAsync(seller, byCompany.Id, "reopen", "yeniden");
        AssertRejected(await OpportunityRawAsync(seller, byCompany.Id), HttpStatusCode.Conflict);
        AssertRejected(await ResponseActionRawAsync(seller, byCompany.Id, "convert-to-lead"), HttpStatusCode.Conflict);

        // Kişi yanıtı: firma zorunludur; kişi o firmayla ilişkiliyse fırsata yazılır, değilse yazılmaz.
        var byPerson = await CreatedAsync(seller, Known(w.Campaign.Id, "Person", contact.PersonId!.Value));
        AssertRejected(await OpportunityRawAsync(seller, byPerson.Id), HttpStatusCode.UnprocessableEntity);
        await AssertUnchangedAsync(seller, byPerson.Id);
        var linked = await OpportunityAsync(seller, byPerson.Id, company.PartyId);
        var unrelated = await CreatedAsync(seller, Known(w.Campaign.Id, "Person", contact.PersonId.Value));
        var withoutContact = await OpportunityAsync(seller, unrelated.Id, other.PartyId);
        var all = await OpportunitiesAsync(seller);
        Assert.Equal(3, all.Count);
        Assert.Equal((company.Id, (Guid?)contact.Id), all.Where(o => o.Id == linked.OpportunityId).Select(o => (o.CompanyId, o.ContactId)).Single());
        Assert.Equal((other.Id, (Guid?)null), all.Where(o => o.Id == withoutContact.OpportunityId).Select(o => (o.CompanyId, o.ContactId)).Single());
    }

    [Fact]
    public async Task Lead_and_new_person_responses_cannot_become_opportunities_and_a_lead_responder_can_opt_out()
    {
        var w = await WorldAsync();
        var seller = await UserClientAsync(w.Tenant, Seller);
        var (company, _, lead) = await ResponderRecordsAsync(w, seller, "l");

        foreach (var request in new[] { Known(w.Campaign.Id, "Lead", lead.Id), Guest(w.Campaign.Id) })
        {
            var created = await CreatedAsync(seller, request);
            AssertRejected(await OpportunityRawAsync(seller, created.Id, company.PartyId), HttpStatusCode.Conflict);
            await AssertUnchangedAsync(seller, created.Id);
        }

        var complaint = await CreatedAsync(seller, Known(w.Campaign.Id, "Company", company.PartyId!.Value) with { Kind = "Complaint" });
        AssertRejected(await OpportunityRawAsync(seller, complaint.Id), HttpStatusCode.Conflict);
        Assert.Empty(await OpportunitiesAsync(seller));

        var optOut = await CreatedAsync(seller, Known(w.Campaign.Id, "Lead", lead.Id) with { Kind = "OptOut" });
        Assert.NotNull((await ResponseActionAsync(seller, optOut.Id, "apply-opt-out")).OptOutAppliedAt);
        var preferences = (await w.Preparer.GetFromJsonAsync<PreferencePageDto>("/api/communication/preferences?pageSize=100"))!.Items;
        Assert.Equal("Denied", preferences.Single(p => p.Address == lead.Email).Status);
    }

    [Fact]
    public async Task A_linked_response_opens_an_opportunity_for_the_delivery_company_and_concurrent_requests_open_only_one()
    {
        var s = await SentWorldAsync();
        var seller = await UserClientAsync(s.World.Tenant, Seller);
        var response = await RegisterAsync(seller, s.Accepted[0].Id, "MeetingRequest");

        var results = await Task.WhenAll(OpportunityRawAsync(seller, response.Id), OpportunityRawAsync(seller, response.Id));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        var opportunity = Assert.Single(await OpportunitiesAsync(seller));
        Assert.Equal(s.World.Campaign.Id, opportunity.CampaignId);
        var company = (await seller.GetFromJsonAsync<CompanyDto>($"/api/crm/companies/{opportunity.CompanyId}"))!;
        Assert.Equal(s.Accepted[0].TargetId, company.PartyId);
    }

    [Fact]
    public async Task Opportunity_conversion_needs_crm_permission_a_visible_company_and_a_writable_crm()
    {
        var w = await WorldAsync();
        var seller = await UserClientAsync(w.Tenant, Seller);
        var company = await CompanyAsync(w.Preparer, "Yetki Tekstil");
        var response = await CreatedAsync(seller, Known(w.Campaign.Id, "Company", company.PartyId!.Value));

        var withoutCreate = await UserClientAsync(w.Tenant, [.. Responder, CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.OpportunitiesRead]);
        AssertRejected(await OpportunityRawAsync(withoutCreate, response.Id), HttpStatusCode.Forbidden);
        var reader = await UserClientAsync(w.Tenant, [CampaignsRead, ResponsesRead, .. CrmForOpportunities]);
        AssertRejected(await OpportunityRawAsync(reader, response.Id), HttpStatusCode.Forbidden);

        // CRM kayıtlarında yalnızca kendi kapsamı olan kullanıcı başkasının firmasını göremez.
        var scoped = await factory.CreateUserAsync(w.Tenant);
        using (var scope = factory.OpenScope(w.Tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var role = await roles.CreateAsync("Kısıtlı firma", Seller, CancellationToken.None,
                scopeOverrides: new Dictionary<string, RecordScope> { [CrmModule.Entities.Company] = RecordScope.Own });
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(scoped.Id, w.Tenant.Id), [role.Id], CancellationToken.None));
        }

        var scopedClient = await LoginAsync(scoped);
        AssertRejected(await OpportunityRawAsync(scopedClient, response.Id), HttpStatusCode.UnprocessableEntity);
        await AssertUnchangedAsync(seller, response.Id);

        await factory.SetEntitlementEndAsync(w.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-90));
        AssertRejected(await OpportunityRawAsync(seller, response.Id), HttpStatusCode.Conflict);
        await AssertUnchangedAsync(seller, response.Id);
        Assert.Empty(await OpportunitiesAsync(seller));
    }

    [Fact]
    public async Task Another_tenant_cannot_convert_a_response_or_use_its_company_for_an_opportunity()
    {
        var a = await WorldAsync();
        var b = await WorldAsync();
        var sellerA = await UserClientAsync(a.Tenant, Seller);
        var sellerB = await UserClientAsync(b.Tenant, Seller);
        var (_, contact, _) = await ResponderRecordsAsync(a, sellerA, "t");
        var foreign = await CompanyAsync(b.Preparer, "Yabancı Tekstil");
        var response = await CreatedAsync(sellerA, Known(a.Campaign.Id, "Person", contact.PersonId!.Value));

        AssertRejected(await OpportunityRawAsync(sellerB, response.Id, foreign.PartyId), HttpStatusCode.NotFound);
        AssertRejected(await OpportunityRawAsync(sellerA, response.Id, foreign.PartyId), HttpStatusCode.UnprocessableEntity);
        await AssertUnchangedAsync(sellerA, response.Id);
        Assert.Empty(await OpportunitiesAsync(sellerA));
        Assert.Empty(await OpportunitiesAsync(sellerB));
    }

    [Fact]
    public async Task Tenant_export_contains_guest_fields_of_manual_responses()
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, Responder);
        await CreatedAsync(responder, Guest(w.Campaign.Id));
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            var export = await transfer.ExportAsync(w.Tenant.Id, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "marketing", Table: "CampaignResponses", Rows: 1 });
            var file = Assert.Single(Directory.GetFiles(directory, "*CampaignResponses*", SearchOption.AllDirectories));
            var text = await File.ReadAllTextAsync(file);
            Assert.Contains("yeni@misafir.test", text);
            Assert.Contains("Misafir Ltd", text);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
