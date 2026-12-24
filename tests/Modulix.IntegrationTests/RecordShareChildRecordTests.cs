using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0069: firma/kişi alt kayıtları (lokasyon, adres, iletişim noktaları) paylaşılan ana kaydı izler; firma–firma ilişkisi iki ucun
/// da (sahip kapsamında ya da paylaşılmış) görünmesini, yazma için de iki uçta güncelleme hakkını ister.
/// </summary>
public class RecordShareChildRecordTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private const string Contact = "crm.contact";
    private const string Relations = "/api/crm/company-relations";
    private static readonly string[] Access =
    [
        CompaniesRead, CompaniesWrite, ContactsRead, ContactsWrite, OpportunitiesRead, OpportunitiesWrite,
        QuotesRead, QuotesWrite, QuotesManualPrice, ActivitiesRead, ActivitiesWrite,
    ];

    [Theory]
    [InlineData("locations", Company)]
    [InlineData("addresses", Company)]
    [InlineData("contact-points", Company)]
    [InlineData("person-contact-points", Contact)]
    public async Task Child_record_follows_the_shared_parent(string resource, string parentKey)
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        using var outsider = await LoginAsync(env.Other);
        var parentId = parentKey == Company
            ? (await CreateCompanyAsync(owner, "Ana firma")).Id
            : (await PostAsync(owner, "/api/crm/contacts", new SaveContactRequest("Ayşe", "Yılmaz"))).Id;
        string url = $"/api/crm/{resource}";
        string list = $"{url}?{(parentKey == Company ? "companyId" : "contactId")}={parentId}";
        var child = await PostAsync(owner, url, ChildRequest(resource, parentId, "ilk"));
        string item = $"{url}/{child.Id}";

        // Paylaşımsız: liste boş, tek kayıt, güncelleme ve silme "bulunamadı"; ekleme ana kaydı bulamadığı için 422.
        Assert.Equal(0, await TotalAsync(target, list));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.GetAsync(item));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.PutAsJsonAsync(item, ChildRequest(resource, parentId, "yeni", child.Version)));
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await target.PostAsJsonAsync(url, ChildRequest(resource, parentId, "ikinci")));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.DeleteAsync($"{item}?version={child.Version}"));
        Assert.Equal(1, await TotalAsync(owner, list));

        // Yalnız Okuma: görür, ekleyemez, güncelleyemez, silemez; üçüncü kullanıcı görmez.
        await ShareAsync(env, parentKey, parentId, env.Target, RecordShareRights.Read);
        Assert.Equal(1, await TotalAsync(target, list));
        await AssertStatusAsync(HttpStatusCode.OK, await target.GetAsync(item));
        await AssertStatusAsync(HttpStatusCode.Forbidden, await target.PostAsJsonAsync(url, ChildRequest(resource, parentId, "ikinci")));
        await AssertStatusAsync(HttpStatusCode.Forbidden, await target.PutAsJsonAsync(item, ChildRequest(resource, parentId, "yeni", child.Version)));
        await AssertStatusAsync(HttpStatusCode.Forbidden, await target.DeleteAsync($"{item}?version={child.Version}"));
        Assert.Equal(0, await TotalAsync(outsider, list));
        await AssertStatusAsync(HttpStatusCode.NotFound, await outsider.GetAsync(item));

        // Güncelleme: ekleme, güncelleme ve silme açılır; doğrulama kuralları aynen geçerlidir.
        await ShareAsync(env, parentKey, parentId, env.Target, RecordShareRights.Update);
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await target.PostAsJsonAsync(url, ChildRequest(resource, parentId, "")));
        await PostAsync(target, url, ChildRequest(resource, parentId, "ikinci"));
        var updated = await target.PutAsJsonAsync(item, ChildRequest(resource, parentId, "yeni", child.Version));
        await AssertStatusAsync(HttpStatusCode.OK, updated);
        long version = (await updated.Content.ReadFromJsonAsync<Saved>())!.Version;
        Assert.True((await target.DeleteAsync($"{item}?version={version}")).IsSuccessStatusCode);
        Assert.Equal(1, await TotalAsync(target, list));
        Assert.Equal(0, await TotalAsync(outsider, list));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Relation_with_only_one_end_shared_does_not_leak(bool shareParent)
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var parent = await CreateCompanyAsync(owner, "Ana");
        var child = await CreateCompanyAsync(owner, "Bağlı");
        var relation = await PostAsync(owner, Relations, new SaveCompanyRelationRequest(parent.Id, child.Id));
        var sharedId = shareParent ? parent.Id : child.Id;
        await ShareAsync(env, Company, sharedId, env.Target, RecordShareRights.Update);

        Assert.Equal(0, await TotalAsync(target, Relations));
        Assert.Equal(0, await TotalAsync(target, $"{Relations}?companyId={sharedId}"));
        Assert.Empty((await target.GetFromJsonAsync<CrmPage<Saved>>(Relations))!.Items);
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.GetAsync($"{Relations}/{relation.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.PutAsJsonAsync(
            $"{Relations}/{relation.Id}", new SaveCompanyRelationRequest(parent.Id, child.Id, Notes: "Not", Version: relation.Version)));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.DeleteAsync($"{Relations}/{relation.Id}?version={relation.Version}"));
    }

    [Fact]
    public async Task Relation_needs_both_ends_visible_and_updatable()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        using var outsider = await LoginAsync(env.Other);
        var parent = await CreateCompanyAsync(owner, "Ana");
        var child = await CreateCompanyAsync(owner, "Bağlı");
        var third = await CreateCompanyAsync(owner, "Üçüncü");
        var relation = await PostAsync(owner, Relations, new SaveCompanyRelationRequest(parent.Id, child.Id));
        string item = $"{Relations}/{relation.Id}";
        var change = new SaveCompanyRelationRequest(parent.Id, child.Id, Notes: "Not", Version: relation.Version);
        var added = new SaveCompanyRelationRequest(child.Id, third.Id);

        // İki uç da yalnız Okuma: görünür, yazılamaz.
        await ShareAsync(env, Company, parent.Id, env.Target, RecordShareRights.Read);
        await ShareAsync(env, Company, child.Id, env.Target, RecordShareRights.Read);
        await ShareAsync(env, Company, third.Id, env.Target, RecordShareRights.Read);
        Assert.Equal(1, await TotalAsync(target, Relations));
        await AssertStatusAsync(HttpStatusCode.OK, await target.GetAsync(item));
        await AssertStatusAsync(HttpStatusCode.Forbidden, await target.PostAsJsonAsync(Relations, added));
        Assert.Equal(0, await TotalAsync(outsider, Relations));
        await AssertStatusAsync(HttpStatusCode.NotFound, await outsider.GetAsync(item));

        // Bir uç Güncelleme, diğeri Okuma: her iki yönde de yazma 403.
        foreach (var (updatable, readable) in new[] { (parent.Id, child.Id), (child.Id, parent.Id) })
        {
            await ShareAsync(env, Company, updatable, env.Target, RecordShareRights.Update);
            await ShareAsync(env, Company, readable, env.Target, RecordShareRights.Read);
            await AssertStatusAsync(HttpStatusCode.Forbidden, await target.PutAsJsonAsync(item, change));
            await AssertStatusAsync(HttpStatusCode.Forbidden, await target.DeleteAsync($"{item}?version={relation.Version}"));
        }

        await ShareAsync(env, Company, child.Id, env.Target, RecordShareRights.Update);
        await ShareAsync(env, Company, third.Id, env.Target, RecordShareRights.Read);
        await AssertStatusAsync(HttpStatusCode.Forbidden, await target.PostAsJsonAsync(Relations, added));

        // Uçların hepsi Güncelleme: doğrulama aynen geçerli; ekleme, güncelleme ve silme başarılı.
        await ShareAsync(env, Company, parent.Id, env.Target, RecordShareRights.Update);
        await ShareAsync(env, Company, third.Id, env.Target, RecordShareRights.Update);
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity,
            await target.PostAsJsonAsync(Relations, new SaveCompanyRelationRequest(parent.Id, parent.Id)));
        await PostAsync(target, Relations, added);
        var updated = await target.PutAsJsonAsync(item, change);
        await AssertStatusAsync(HttpStatusCode.OK, updated);
        long version = (await updated.Content.ReadFromJsonAsync<Saved>())!.Version;
        Assert.True((await target.DeleteAsync($"{item}?version={version}")).IsSuccessStatusCode);
        Assert.Equal(1, await TotalAsync(target, Relations));
    }

    [Fact]
    public async Task Relation_list_mixes_owned_and_shared_ends_and_pages_consistently()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var shared = await CreateCompanyAsync(owner, "Paylaşılan");
        var alsoShared = await CreateCompanyAsync(owner, "Paylaşılan iki");
        var hidden = await CreateCompanyAsync(owner, "Gizli");
        var own = await CreateCompanyAsync(target, "Kendi");
        var both = await PostAsync(owner, Relations, new SaveCompanyRelationRequest(shared.Id, alsoShared.Id));
        await PostAsync(owner, Relations, new SaveCompanyRelationRequest(shared.Id, hidden.Id));
        await ShareAsync(env, Company, shared.Id, env.Target, RecordShareRights.Update);
        await ShareAsync(env, Company, alsoShared.Id, env.Target, RecordShareRights.Read);

        // Sahip olunan uç + paylaşılan uç: kullanıcı kurar ve görür.
        var mixed = await PostAsync(target, Relations, new SaveCompanyRelationRequest(own.Id, shared.Id));
        await AssertStatusAsync(HttpStatusCode.OK, await target.GetAsync($"{Relations}/{mixed.Id}"));

        var first = (await target.GetFromJsonAsync<CrmPage<Saved>>($"{Relations}?page=1&pageSize=1"))!;
        var second = (await target.GetFromJsonAsync<CrmPage<Saved>>($"{Relations}?page=2&pageSize=1"))!;
        Assert.Equal(2, first.TotalCount);
        Assert.Equal(2, second.TotalCount);
        Assert.Equal(
            new[] { both.Id, mixed.Id }.Order(),
            first.Items.Concat(second.Items).Select(r => r.Id).Order());
    }

    [Fact]
    public async Task Share_row_of_another_tenant_opens_no_child_record()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var parent = await CreateCompanyAsync(owner, "Ana");
        var child = await CreateCompanyAsync(owner, "Bağlı");
        var address = await PostAsync(owner, "/api/crm/addresses", new SaveAddressRequest(parent.Id, "Cadde 1"));
        var relation = await PostAsync(owner, Relations, new SaveCompanyRelationRequest(parent.Id, child.Id));

        // B tenant'ında aynı kayıt kimlikleriyle paylaşım satırları.
        var other = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(other.Id, "crm", enabled: true);
        var foreignUser = await factory.CreateUserAsync(other);
        var foreignMembership = await factory.GetMembershipIdAsync(foreignUser.Id, other.Id);
        await factory.CreateRoleAsync(other.Id, Access, Scope.Own, foreignUser);
        using (var scope = factory.OpenScope(other.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.RecordShares.Add(RecordShare.ForMembership(Company, parent.Id, foreignMembership, RecordShareRights.Update, null));
            db.RecordShares.Add(RecordShare.ForMembership(Company, child.Id, foreignMembership, RecordShareRights.Update, null));
            await db.SaveChangesAsync();
        }

        Assert.Equal(0, await TotalAsync(target, "/api/crm/addresses"));
        Assert.Equal(0, await TotalAsync(target, Relations));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.GetAsync($"/api/crm/addresses/{address.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, await target.GetAsync($"{Relations}/{relation.Id}"));

        // Asıl yalıtım: satırların hedefi olan B üyesi, Güncelleme hakkı yazsa da A'nın kayıtlarına ulaşamaz.
        using var foreign = await LoginAsync(foreignUser);
        Assert.Equal(0, await TotalAsync(foreign, "/api/crm/addresses"));
        Assert.Equal(0, await TotalAsync(foreign, Relations));
        await AssertStatusAsync(HttpStatusCode.NotFound, await foreign.GetAsync($"/api/crm/addresses/{address.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, await foreign.GetAsync($"{Relations}/{relation.Id}"));
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity,
            await foreign.PostAsJsonAsync("/api/crm/addresses", new SaveAddressRequest(parent.Id, "Sızma denemesi")));
    }

    [Fact]
    public async Task Share_does_not_grant_read_permission_on_child_records()
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var noRead = await LoginAsync(env.NoRead);
        var company = await CreateCompanyAsync(owner, "İzin firması");
        var address = await PostAsync(owner, "/api/crm/addresses", new SaveAddressRequest(company.Id, "Cadde 1"));
        await ShareAsync(env, Company, company.Id, env.NoRead, RecordShareRights.Update);

        foreach (string url in new[] { "/api/crm/addresses", $"/api/crm/addresses/{address.Id}", "/api/crm/locations", "/api/crm/contact-points", Relations })
        {
            await AssertStatusAsync(HttpStatusCode.Forbidden, await noRead.GetAsync(url));
        }
    }

    [Theory]
    [InlineData("quote-lines")]
    [InlineData("activity-participants")]
    public async Task Quote_line_and_activity_child_follow_the_share(string resource)
    {
        var env = await SetUpAsync();
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "Ana");
        bool quote = resource == "quote-lines";
        string parentKey = quote ? "crm.quote" : "crm.activity";
        var parent = quote
            ? await PostAsync(owner, "/api/crm/quotes", new SaveQuoteRequest("Teklif", company.Id))
            : await PostAsync(owner, "/api/crm/activities", new SaveActivityRequest("Toplantı", CompanyId: company.Id));
        object Request(string marker) => quote
            ? new SaveQuoteLineRequest(parent.Id, marker, UnitPrice: 10m)
            : new SaveActivityParticipantRequest(parent.Id, Email: $"{marker}@example.com");
        string url = $"/api/crm/{resource}";
        string list = $"{url}?{(quote ? "quoteId" : "activityId")}={parent.Id}";
        await PostAsync(owner, url, Request("ilk"));

        Assert.Equal(0, await TotalAsync(target, list));
        await ShareAsync(env, parentKey, parent.Id, env.Target, RecordShareRights.Read);
        Assert.Equal(1, await TotalAsync(target, list));
        // Bu iki depo yazmada ana kaydı Update düzeyinde arar: yalnız Okuma paylaşımında ana kayıt "bulunamadı" (422) döner, kayıt eklenmez.
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await target.PostAsJsonAsync(url, Request("ikinci")));
        Assert.Equal(1, await TotalAsync(target, list));

        await ShareAsync(env, parentKey, parent.Id, env.Target, RecordShareRights.Update);
        await PostAsync(target, url, Request("ikinci"));
        Assert.Equal(2, await TotalAsync(target, list));
    }

    [Fact]
    public async Task Shared_opportunity_keeps_the_amount_masked_without_the_permission()
    {
        var env = await SetUpAsync();
        // Rol ataması kullanıcının rollerini değiştirir: sahip, erişim izinleriyle birlikte tutar iznini de alır; hedef almaz.
        await factory.CreateRoleAsync(env.Tenant.Id, [.. Access, OpportunityAmountsRead], Scope.Own, env.Owner);
        using var owner = await LoginAsync(env.Owner);
        using var target = await LoginAsync(env.Target);
        var company = await CreateCompanyAsync(owner, "Tutar firması");
        var opportunity = await PostAsync(owner, "/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", company.Id, Amount: 1000m));
        Assert.Equal(1000m, (await owner.GetFromJsonAsync<OpportunityDto>($"/api/crm/opportunities/{opportunity.Id}"))!.Amount);

        await ShareAsync(env, "crm.opportunity", opportunity.Id, env.Target, RecordShareRights.Read);

        Assert.Null((await target.GetFromJsonAsync<OpportunityDto>($"/api/crm/opportunities/{opportunity.Id}"))!.Amount);
        Assert.Null((await target.GetFromJsonAsync<CrmPage<OpportunityDto>>("/api/crm/opportunities"))!.Items.Single().Amount);
    }

    // Boş işaret zorunlu alanı boş bırakır (doğrulama 422).
    private static object ChildRequest(string resource, Guid parentId, string marker, long? version = null) => resource switch
    {
        "locations" => new SaveLocationRequest(parentId, marker, Version: version),
        "addresses" => new SaveAddressRequest(parentId, marker, Version: version),
        "contact-points" => new SaveContactPointRequest(parentId, marker.Length == 0 ? "" : $"{marker}@example.com", "Email", Version: version),
        _ => new SavePersonContactPointRequest(parentId, marker.Length == 0 ? "" : $"{marker}@example.com", "Email", Version: version),
    };

    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response) =>
        Assert.True(expected == response.StatusCode,
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");

    private static async Task<int> TotalAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<CrmPage<Saved>>(url))!.TotalCount;

    private static async Task<Saved> PostAsync(HttpClient client, string url, object request)
    {
        var response = await client.PostAsJsonAsync(url, request);
        await AssertStatusAsync(HttpStatusCode.Created, response);
        return (await response.Content.ReadFromJsonAsync<Saved>())!;
    }

    private static Task<Saved> CreateCompanyAsync(HttpClient client, string name) =>
        PostAsync(client, "/api/crm/companies", new SaveCompanyRequest(name));

    // Hedefin bu kayıttaki paylaşımı verilen hakla değiştirilir.
    private async Task ShareAsync(Env env, string entityKey, Guid recordId, ModulixUser target, RecordShareRights rights)
    {
        var membership = await factory.GetMembershipIdAsync(target.Id, env.Tenant.Id);
        using var scope = factory.OpenScope(env.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var existing = await db.RecordShares.Where(s => s.RecordId == recordId && s.TargetMembershipId == membership).ToListAsync();
        db.RecordShares.RemoveRange(existing);
        await db.SaveChangesAsync();
        db.RecordShares.Add(RecordShare.ForMembership(entityKey, recordId, membership, rights, null));
        await db.SaveChangesAsync();
    }

    private sealed record Saved(Guid Id, long Version);

    private sealed record Env(Core.Platform.Tenant Tenant, ModulixUser Owner, ModulixUser Target, ModulixUser Other, ModulixUser NoRead);

    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var owner = await factory.CreateUserAsync(tenant);
        var target = await factory.CreateUserAsync(tenant);
        var other = await factory.CreateUserAsync(tenant);
        var noRead = await factory.CreateUserAsync(tenant);

        // Herkes yalnızca kendi kayıtlarını görür (Own); paylaşım olmadan başkasının kaydı görünmez.
        await factory.CreateRoleAsync(tenant.Id, Access, Scope.Own, owner, target, other);
        await factory.CreateRoleAsync(tenant.Id, [ActivitiesRead], Scope.Own, noRead);
        return new Env(tenant, owner, target, other, noRead);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
