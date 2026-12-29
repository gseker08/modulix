using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Modules.Crm;
using Modulix.Shared.Communication;
using Modulix.Shared.Marketing;

namespace Modulix.IntegrationTests;

// Elle yanıt ve fırsat dönüşümünün kalan sınır durumları (ADR-0025): eski sürüm, dar kapsam, adresi olmayan çıkış.
public partial class CampaignRunTests
{
    [Fact]
    public async Task A_stale_version_cannot_convert_to_an_opportunity_and_leaves_nothing_behind()
    {
        var w = await WorldAsync();
        var seller = await UserClientAsync(w.Tenant, Seller);
        var company = await CompanyAsync(w.Preparer, "Sürüm Tekstil");
        var created = await CreatedAsync(seller, Known(w.Campaign.Id, "Company", company.PartyId!.Value));
        var taken = await ResponseActionAsync(seller, created.Id, "take");
        Assert.NotEqual(created.Version, taken.Version);

        var stale = await seller.PostAsJsonAsync($"{ResponsesUrl}/{created.Id}/convert-to-opportunity", new ResponseActionRequest(Version: created.Version));
        AssertRejected(stale, HttpStatusCode.Conflict);

        Assert.Empty(await OpportunitiesAsync(seller));
        var current = (await seller.GetFromJsonAsync<CampaignResponseDto>($"{ResponsesUrl}/{created.Id}"))!;
        Assert.Equal((taken.Status, taken.Version, (Guid?)null), (current.Status, current.Version, current.OpportunityId));
    }

    [Theory]
    [InlineData("Lead")]
    [InlineData("Company")]
    [InlineData("Person")]
    public async Task A_record_outside_the_users_scope_cannot_be_chosen_as_the_responder(string kind)
    {
        var w = await WorldAsync();
        var seller = await UserClientAsync(w.Tenant, Seller);
        var (company, contact, lead) = await ResponderRecordsAsync(w, seller, "s");
        var (responderId, url) = kind switch
        {
            "Company" => (company.PartyId!.Value, $"/api/crm/companies/{company.Id}"),
            "Person" => (contact.PersonId!.Value, $"/api/crm/contacts/{contact.Id}"),
            _ => (lead.Id, $"/api/crm/leads/{lead.Id}"),
        };

        var scoped = await OwnScopedCrmClientAsync(w);
        AssertRejected(await scoped.GetAsync(url), HttpStatusCode.NotFound);

        var response = await scoped.PostAsJsonAsync(ResponsesUrl, Known(w.Campaign.Id, kind, responderId));

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{kind}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        Assert.Empty((await seller.GetFromJsonAsync<PagedResponses>(ResponsesUrl))!.Items);
    }

    [Theory]
    [InlineData("Company")]
    [InlineData("Person")]
    public async Task The_responder_name_of_a_record_outside_the_users_scope_is_not_shown(string kind)
    {
        var w = await WorldAsync();
        var seller = await UserClientAsync(w.Tenant, Seller);
        var (company, contact, _) = await ResponderRecordsAsync(w, seller, "g");
        var created = await CreatedAsync(seller, Known(w.Campaign.Id, kind, kind == "Company" ? company.PartyId!.Value : contact.PersonId!.Value));
        var scoped = await OwnScopedCrmClientAsync(w);

        var listed = Assert.Single((await scoped.GetFromJsonAsync<PagedResponses>(ResponsesUrl))!.Items);
        var detail = (await scoped.GetFromJsonAsync<CampaignResponseDto>($"{ResponsesUrl}/{created.Id}"))!;
        var owners = Assert.Single((await seller.GetFromJsonAsync<PagedResponses>(ResponsesUrl))!.Items);

        Assert.Equal(((string?)null, (string?)null), (listed.ResponderName, detail.ResponderName));
        Assert.False(string.IsNullOrEmpty(owners.ResponderName));
    }

    /// <summary>Pazarlama yetkisi satıcıyla aynı, CRM firma/kişi/aday kapsamı yalnız kendi kayıtları olan kullanıcı.</summary>
    private async Task<HttpClient> OwnScopedCrmClientAsync(World w)
    {
        var user = await factory.CreateUserAsync(w.Tenant);
        using (var scope = factory.OpenScope(w.Tenant.Id))
        {
            // Yalnızca CRM kayıtları daraltılır; kampanya görünür kalır.
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var role = await roles.CreateAsync("Kısıtlı CRM", Seller, CancellationToken.None, scopeOverrides: new Dictionary<string, RecordScope>
            {
                [CrmModule.Entities.Company] = RecordScope.Own,
                [CrmModule.Entities.Contact] = RecordScope.Own,
                [CrmModule.Entities.Lead] = RecordScope.Own,
            });
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, w.Tenant.Id), [role.Id], CancellationToken.None));
        }

        return await LoginAsync(user);
    }

    [Theory]
    [InlineData("Company")]
    [InlineData("Person")]
    public async Task A_manual_opt_out_of_a_known_company_or_person_is_refused_and_not_shown_as_applied(string kind)
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, Responder);
        var (company, contact, _) = await ResponderRecordsAsync(w, responder, "z");
        var created = await CreatedAsync(responder, Known(w.Campaign.Id, kind, kind == "Company" ? company.PartyId!.Value : contact.PersonId!.Value) with { Kind = "OptOut" });

        var refused = await ResponseActionRawAsync(responder, created.Id, "apply-opt-out");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var current = (await responder.GetFromJsonAsync<CampaignResponseDto>($"{ResponsesUrl}/{created.Id}"))!;
        Assert.Equal(("New", (DateTimeOffset?)null), (current.Status, current.OptOutAppliedAt));
        var preferences = (await w.Preparer.GetFromJsonAsync<PreferencePageDto>("/api/communication/preferences?pageSize=100"))!.Items;
        Assert.DoesNotContain(preferences, p => p.Status == "Denied");
    }
}
