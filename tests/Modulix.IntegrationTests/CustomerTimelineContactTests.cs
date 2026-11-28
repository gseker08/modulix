using System.Net;
using System.Net.Http.Json;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kişi kartındaki zaman çizelgesi (ADR-0059, dilim 1): yalnızca kişiye bağlanabildiğini bildiren CRM kaynakları (aktivite, teklif) çağrılır.
/// Kaynak listesi koda yazılı değildir; yanıttaki <c>sources</c> kayıtlı kaynakların bildiriminden gelir.
/// </summary>
public class CustomerTimelineContactTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Activities = "crm.activities";
    private const string Quotes = "crm.quotes";
    private const string Leads = "crm.leads";
    private const string Opportunities = "crm.opportunities";

    [Fact]
    public async Task Contact_timeline_shows_only_the_contacts_activities_and_quotes_and_lists_the_sources_that_support_persons()
    {
        var (_, admin) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Kişi Lojistik");
        var ali = await CreateContactAsync(client, "Ali", "Veli", company.Id);
        var ayse = await CreateContactAsync(client, "Ayşe", "Kaya", company.Id);
        var aliActivity = await CreateActivityAsync(client, "Ali ile görüşme", company.Id, ali.Id);
        var ayseActivity = await CreateActivityAsync(client, "Ayşe ile görüşme", company.Id, ayse.Id);
        var aliQuote = await CreateQuoteAsync(client, company.Id, ali.Id);
        await CreateQuoteAsync(client, company.Id, ayse.Id);
        var aliOpportunity = await CreateOpportunityAsync(client, company.Id, ali.Id);
        var ayseOpportunity = await CreateOpportunityAsync(client, company.Id, ayse.Id);
        var companyOpportunity = await CreateOpportunityAsync(client, company.Id, null);

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{ali.Id}/timeline?take=50"))!;
        Assert.Contains(timeline.Items, i => i.RecordId == aliActivity.Id);
        Assert.Contains(timeline.Items, i => i.RecordId == aliQuote.Id);
        Assert.DoesNotContain(timeline.Items, i => i.RecordId == ayseActivity.Id);
        // Fırsat kişinin kendi fırsatıyla gelir; başka kişinin ya da kişisiz firma fırsatı gelmez.
        Assert.Contains(timeline.Items, i => i.RecordId == aliOpportunity.Id);
        Assert.DoesNotContain(timeline.Items, i => i.RecordId == ayseOpportunity.Id || i.RecordId == companyOpportunity.Id);
        Assert.Equal([Activities, Leads, Opportunities, Quotes], timeline.Sources);
        Assert.Equal(timeline.Items.OrderByDescending(i => i.OccurredAt).Select(i => i.RecordId), timeline.Items.Select(i => i.RecordId));

        // Firma çizelgesi değişmez: iki kişinin kayıtları ve fırsat orada durur.
        var companyView = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=50"))!;
        Assert.Contains(companyView.Items, i => i.RecordId == ayseActivity.Id);
        Assert.Equal(3, companyView.Items.Count(i => i.EntityKey == CrmEntityKeys.Opportunity));

        // Özet şeridi aynı kaynaklardan beslenir: açık iş yalnızca kişinin aktivitesini ve fırsatını sayar.
        var summary = (await client.GetFromJsonAsync<CustomerTimelineSummaryDto>($"/api/crm/contacts/{ali.Id}/timeline/summary"))!;
        Assert.Equal(1, summary.Open.Single(o => o.Source == Opportunities).Count);
        Assert.Equal(1, summary.Open.Single(o => o.Source == Activities).Count);
    }

    [Fact]
    public async Task Contact_timeline_works_for_a_contact_without_a_company_and_validates_the_query()
    {
        var (_, admin) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var loner = await CreateContactAsync(client, "Firmasız", "Kişi", null);
        var activity = await CreateActivityAsync(client, "Firmasız görüşme", null, loner.Id);

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{loner.Id}/timeline"))!;
        Assert.Equal(activity.Id, Assert.Single(timeline.Items).RecordId);

        // Tanınmayan kaynak reddedilir; sayı sınırı aşılamaz; olmayan kişi bulunamaz.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/crm/contacts/{loner.Id}/timeline?sources=yok.boyle")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/crm/contacts/{loner.Id}/timeline?take=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/crm/contacts/{Guid.NewGuid()}/timeline")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_contact_is_not_found_and_does_not_leak_its_rows()
    {
        var (_, adminA) = await TenantWithAdminAsync();
        var (_, adminB) = await TenantWithAdminAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var contactA = await CreateContactAsync(clientA, "A", "Kişisi", null);
        await CreateActivityAsync(clientA, "A kaydı", null, contactA.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/contacts/{contactA.Id}/timeline")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/contacts/{contactA.Id}/timeline/summary")).StatusCode);
    }

    [Fact]
    public async Task A_lead_converted_into_the_contact_shows_up_on_its_timeline_and_never_on_another_contacts_or_tenants()
    {
        var (_, adminA) = await TenantWithAdminAsync();
        var (_, adminB) = await TenantWithAdminAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var companyA = await CreateCompanyAsync(clientA, "Aday Lojistik");
        var ali = await CreateContactAsync(clientA, "Ali", "Veli", companyA.Id);
        var ayse = await CreateContactAsync(clientA, "Ayşe", "Kaya", companyA.Id);
        var aliLead = await ConvertedLeadAsync(clientA, companyA.Id, ali.Id);
        var ayseLead = await ConvertedLeadAsync(clientA, companyA.Id, ayse.Id);

        // Aday yalnızca dönüştüğü kişinin çizelgesindedir; dönüşüm fırsat da açtığından kişide fırsat satırı da vardır.
        var aliView = (await clientA.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{ali.Id}/timeline?take=50"))!;
        Assert.Contains(aliView.Items, i => i.RecordId == aliLead.Id);
        Assert.DoesNotContain(aliView.Items, i => i.RecordId == ayseLead.Id);
        Assert.Single(aliView.Items, i => i.EntityKey == CrmEntityKeys.Opportunity);

        // Başka tenant'ın kişisinin çizelgesinde A'nın aday ve fırsat satırı yoktur; A'nın kişisi B'de bulunamaz.
        var companyB = await CreateCompanyAsync(clientB, "B Tenant A.Ş.");
        var contactB = await CreateContactAsync(clientB, "B", "Kişisi", companyB.Id);
        var opportunityB = await CreateOpportunityAsync(clientB, companyB.Id, contactB.Id);
        var viewB = (await clientB.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{contactB.Id}/timeline"))!;
        Assert.Equal(opportunityB.Id, Assert.Single(viewB.Items, i => i.EntityKey == CrmEntityKeys.Opportunity).RecordId);
        Assert.DoesNotContain(viewB.Items, i => i.RecordId == aliLead.Id || i.RecordId == ayseLead.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/contacts/{ali.Id}/timeline")).StatusCode);
    }

    [Fact]
    public async Task Opportunity_and_lead_rows_follow_the_callers_read_permissions_and_data_scope()
    {
        var (tenant, admin) = await TenantWithAdminAsync();
        using var adminClient = await LoginAsync(admin);
        var company = await CreateCompanyAsync(adminClient, "Kapsam Lojistik");
        var contact = await CreateContactAsync(adminClient, "Kapsam", "Kişisi", company.Id);
        var lead = await ConvertedLeadAsync(adminClient, company.Id, contact.Id);

        // Yalnızca aday okuyabilen kullanıcı: aday satırı gelir, fırsat kaynağı (dönüşümün açtığı fırsat dahil) yanıtta yoktur.
        var leadsOnly = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead, LeadsRead, CompaniesRead], Scope.All, leadsOnly);
        using var leadsClient = await LoginAsync(leadsOnly);
        var leadView = (await leadsClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{contact.Id}/timeline?take=50"))!;
        Assert.Equal([Leads], leadView.Sources);
        Assert.Contains(leadView.Items, i => i.RecordId == lead.Id);
        Assert.DoesNotContain(leadView.Items, i => i.EntityKey == CrmEntityKeys.Opportunity);

        // Fırsat okuyan ama aday okuyamayan kullanıcı: aday satırı yoktur.
        var opportunitiesOnly = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead, OpportunitiesRead, CompaniesRead], Scope.All, opportunitiesOnly);
        using var opportunitiesClient = await LoginAsync(opportunitiesOnly);
        var opportunityView = (await opportunitiesClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{contact.Id}/timeline?take=50"))!;
        Assert.Equal([Opportunities], opportunityView.Sources);
        Assert.DoesNotContain(opportunityView.Items, i => i.RecordId == lead.Id);

        // Veri kapsamı "kendi": kullanıcı yalnızca kendi fırsatını görür, yöneticinin aynı kişiye bağlı fırsatı çıkmaz.
        var own = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead, ContactsWrite, CompaniesRead, CompaniesWrite, OpportunitiesRead, OpportunitiesWrite], Scope.Own, own);
        using var ownClient = await LoginAsync(own);
        var ownCompany = await CreateCompanyAsync(ownClient, "Kendi Lojistik");
        var ownContact = await CreateContactAsync(ownClient, "Kendi", "Kişisi", ownCompany.Id);
        var ownOpportunity = await CreateOpportunityAsync(ownClient, ownCompany.Id, ownContact.Id, amount: null);
        var othersOpportunity = await CreateOpportunityAsync(adminClient, ownCompany.Id, ownContact.Id);
        var ownView = (await ownClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{ownContact.Id}/timeline?take=50"))!;
        Assert.Contains(ownView.Items, i => i.RecordId == ownOpportunity.Id);
        Assert.DoesNotContain(ownView.Items, i => i.RecordId == othersOpportunity.Id);
        var adminView = (await adminClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{ownContact.Id}/timeline?take=50"))!;
        Assert.Contains(adminView.Items, i => i.RecordId == othersOpportunity.Id);
        Assert.Contains(adminView.Items, i => i.RecordId == ownOpportunity.Id);
    }

    [Fact]
    public async Task Sources_the_caller_cannot_read_are_missing_and_a_user_without_contact_permission_is_refused()
    {
        var (tenant, admin) = await TenantWithAdminAsync();
        using var adminClient = await LoginAsync(admin);
        var company = await CreateCompanyAsync(adminClient, "Yetki Lojistik");
        var contact = await CreateContactAsync(adminClient, "Yetki", "Kişisi", company.Id);
        await CreateActivityAsync(adminClient, "Görüşme", company.Id, contact.Id);
        await CreateQuoteAsync(adminClient, company.Id, contact.Id);
        var opportunity = await CreateOpportunityAsync(adminClient, company.Id, contact.Id);

        // Kişiyi okuyabilir ama yalnızca aktiviteleri: teklif kaynağı yanıtta yoktur.
        var activitiesOnly = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead, ActivitiesRead, CompaniesRead], Scope.All, activitiesOnly);
        using var activitiesClient = await LoginAsync(activitiesOnly);
        var view = (await activitiesClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{contact.Id}/timeline?take=50"))!;
        Assert.Equal([Activities], view.Sources);
        Assert.DoesNotContain(view.Items, i => i.EntityKey is CrmEntityKeys.Quote or CrmEntityKeys.Opportunity);

        // Fırsat izni verilince fırsat kaynağı ve satırı gelir; teklif hâlâ yoktur.
        var withOpportunities = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead, OpportunitiesRead, CompaniesRead], Scope.All, withOpportunities);
        using var withOpportunitiesClient = await LoginAsync(withOpportunities);
        var opportunityView = (await withOpportunitiesClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{contact.Id}/timeline?take=50"))!;
        Assert.Equal([Opportunities], opportunityView.Sources);
        Assert.Equal(opportunity.Id, Assert.Single(opportunityView.Items).RecordId);

        // Kişi okuma izni olmayan kullanıcı uca giremez.
        var noContacts = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ActivitiesRead], Scope.All, noContacts);
        using var noContactsClient = await LoginAsync(noContacts);
        Assert.Equal(HttpStatusCode.Forbidden, (await noContactsClient.GetAsync($"/api/crm/contacts/{contact.Id}/timeline")).StatusCode);
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> TenantWithAdminAsync()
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

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private static async Task<ContactDto> CreateContactAsync(HttpClient client, string first, string last, Guid? companyId)
    {
        var response = await client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest(first, last, companyId));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ContactDto>())!;
    }

    private static async Task<ActivityDto> CreateActivityAsync(HttpClient client, string subject, Guid? companyId, Guid contactId)
    {
        var response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(subject, DueAt: DateTimeOffset.UtcNow.AddDays(1), CompanyId: companyId, ContactId: contactId));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ActivityDto>())!;
    }

    private static async Task<QuoteDto> CreateQuoteAsync(HttpClient client, Guid companyId, Guid contactId)
    {
        var response = await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest("Kişi teklifi", companyId, ContactId: contactId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task<OpportunityDto> CreateOpportunityAsync(HttpClient client, Guid companyId, Guid? contactId, decimal? amount = 1_000m)
    {
        var response = await client.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest($"Fırsat {Guid.NewGuid():N}"[..14], companyId, contactId, Amount: amount, Currency: "TRY"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OpportunityDto>())!;
    }

    /// <summary>Nitelendirilip mevcut firma ve kişiye dönüştürülen müşteri adayı (dönüşüm ayrıca bir fırsat açar).</summary>
    private static async Task<LeadDto> ConvertedLeadAsync(HttpClient client, Guid companyId, Guid contactId)
    {
        var created = await client.PostAsJsonAsync("/api/crm/leads",
            new SaveLeadRequest($"Talep {Guid.NewGuid():N}"[..16], FirstName: "Mehmet", LastName: "Kaya", CompanyName: "Kapsam Lojistik", Email: "kaya@kapsam.test", NeedDescription: "Yıllık bakım ihtiyacı"));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var lead = (await created.Content.ReadFromJsonAsync<LeadDto>())!;
        var qualified = await client.PostAsJsonAsync($"/api/crm/leads/{lead.Id}/qualify", new QualifyLeadRequest(lead.Version));
        Assert.True(qualified.IsSuccessStatusCode, await qualified.Content.ReadAsStringAsync());
        lead = (await qualified.Content.ReadFromJsonAsync<LeadDto>())!;
        var converted = await client.PostAsJsonAsync($"/api/crm/leads/{lead.Id}/convert", new ConvertLeadRequest(lead.Version, CompanyId: companyId, ContactId: contactId));
        Assert.True(converted.StatusCode == HttpStatusCode.OK, await converted.Content.ReadAsStringAsync());
        return lead;
    }
}
