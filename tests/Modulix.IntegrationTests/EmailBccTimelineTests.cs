using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Core.Settings;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// BCC e-postalarının müşteri zaman çizelgesi kaynağı (<c>crm.email-bcc</c>): eşleşen iletiler firma ve kişi çizelgesinde yalnız ileti sahibine
/// görünür (yönetici dahil başkasına değil); tenant izolasyonu, <c>use</c> izni ve kapalı ayar.
/// </summary>
public sealed class EmailBccTimelineTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Source = "crm.email-bcc";
    private static readonly string[] OwnerPermissions =
        ["crm.email-bcc.use", "crm.companies.read", "crm.companies.write", "crm.contacts.read", "crm.contacts.write"];

    private sealed record Env(Tenant Tenant, ModulixUser Owner, HttpClient Client);

    [Fact]
    public async Task Owner_sees_matched_message_on_company_and_contact_timeline_without_body()
    {
        Env env = await NewEnvAsync();
        CompanyDto company = await CreateCompanyAsync(env.Client, "BCC Firması");
        ContactDto contact = await CreateContactAsync(env.Client, "Ayşe", "Kaya", company.Id);
        Guid matched = await SeedAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Matched, "Teklif görüşmesi", company.Id, contact.Id, EmailBccAuthState.Passed);
        Guid assigned = await SeedAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Assigned, "Atanan ileti", company.Id, null, EmailBccAuthState.Unverified);
        await SeedAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, "Eşleşmeyen ileti", null, null);

        CustomerTimelineDto timeline = (await env.Client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(Source, timeline.Sources);
        Assert.Equal([matched, assigned], timeline.Items.Where(i => i.EntityKey == "crm.email-bcc-message").Select(i => i.RecordId).Order());
        CustomerTimelineItemDto row = timeline.Items.Single(i => i.RecordId == matched);
        Assert.Equal("Teklif görüşmesi", row.Title);
        Assert.Equal("sahip@firma.example", row.Reference);
        Assert.Equal("Passed", row.Status);
        Assert.Equal("Unverified", timeline.Items.Single(i => i.RecordId == assigned).Status);
        Assert.DoesNotContain("Gövde metni", await env.Client.GetStringAsync($"/api/crm/companies/{company.Id}/timeline"));

        // Kişi çizelgesinde yalnız kişiye bağlı ileti vardır.
        CustomerTimelineDto person = (await env.Client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/contacts/{contact.Id}/timeline"))!;
        Assert.Equal(matched, Assert.Single(person.Items, i => i.EntityKey == "crm.email-bcc-message").RecordId);
    }

    [Fact]
    public async Task Other_tenants_message_never_appears_on_timeline()
    {
        Env a = await NewEnvAsync();
        Env b = await NewEnvAsync();
        CompanyDto companyA = await CreateCompanyAsync(a.Client, "A Firması");
        CompanyDto companyB = await CreateCompanyAsync(b.Client, "B Firması");
        await SeedAsync(a.Tenant.Id, a.Owner.Id, EmailBccStatus.Matched, "A iletisi", companyA.Id, null);

        CustomerTimelineDto own = (await b.Client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{companyB.Id}/timeline"))!;
        Assert.DoesNotContain(own.Items, i => i.EntityKey == "crm.email-bcc-message");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/crm/companies/{companyA.Id}/timeline")).StatusCode);
    }

    [Fact]
    public async Task Other_user_and_manager_cannot_see_the_owners_messages()
    {
        Env env = await NewEnvAsync();
        CompanyDto company = await CreateCompanyAsync(env.Client, "Gizli Firma");
        await SeedAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Matched, "Sahibe özel", company.Id, null);

        // Aynı izinlere ve tüm kapsama sahip başka kullanıcı ile yönetici (manage dahil) iletiyi görmez.
        HttpClient peer = await AddUserAsync(env.Tenant, OwnerPermissions);
        HttpClient manager = await AddUserAsync(env.Tenant, [.. OwnerPermissions, "crm.email-bcc.manage"]);
        foreach (HttpClient client in new[] { peer, manager })
        {
            CustomerTimelineDto view = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
            Assert.DoesNotContain(view.Items, i => i.EntityKey == "crm.email-bcc-message");
        }

        // use izni olmayan kullanıcı için kaynak hiç yoktur.
        HttpClient noUse = await AddUserAsync(env.Tenant, ["crm.companies.read"]);
        CustomerTimelineDto none = (await noUse.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(Source, none.Sources);
        Assert.Empty(none.Items);

        // Sahip yine görür.
        CustomerTimelineDto mine = (await env.Client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Single(mine.Items, i => i.EntityKey == "crm.email-bcc-message");
    }

    [Fact]
    public async Task Disabled_setting_yields_empty_source()
    {
        Env env = await NewEnvAsync(enabled: false);
        CompanyDto company = await CreateCompanyAsync(env.Client, "Kapalı Firma");
        await SeedAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Matched, "Kapalıyken", company.Id, null);

        CustomerTimelineDto timeline = (await env.Client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(timeline.Items, i => i.EntityKey == "crm.email-bcc-message");
        Assert.DoesNotContain(Source, timeline.Sources);
    }

    private async Task<Env> NewEnvAsync(bool enabled = true)
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser owner = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, OwnerPermissions, Scope.All, owner);
        if (enabled)
        {
            using IServiceScope scope = factory.OpenScope(tenant.Id);
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.TenantSettings.Add(new TenantSetting("crm.email-bcc.enabled", "true"));
            await db.SaveChangesAsync();
        }

        return new Env(tenant, owner, await LoginAsync(owner.Email!));
    }

    private async Task<HttpClient> AddUserAsync(Tenant tenant, string[] permissions)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, Scope.All, user);
        return await LoginAsync(user.Email!);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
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

    // Hedef (posta alıcısı) yerine doğrudan veritabanına yazar; alanların kurucusu içeride olduğundan yansımayla doldurulur.
    private async Task<Guid> SeedAsync(
        Guid tenantId, Guid userId, EmailBccStatus status, string subject, Guid? companyId, Guid? contactId,
        EmailBccAuthState authState = EmailBccAuthState.Unverified)
    {
        var message = new EmailBccMessage();
        void Set(string name, object? value) => typeof(EmailBccMessage).GetProperty(name)!.SetValue(message, value);
        Set(nameof(EmailBccMessage.UserId), userId);
        Set(nameof(EmailBccMessage.MessageId), $"<{Guid.NewGuid():N}@test>");
        Set(nameof(EmailBccMessage.Subject), subject);
        Set(nameof(EmailBccMessage.FromAddress), "sahip@firma.example");
        Set(nameof(EmailBccMessage.BodyText), "Gövde metni");
        Set(nameof(EmailBccMessage.ReceivedAt), DateTimeOffset.UtcNow);
        Set(nameof(EmailBccMessage.Status), status);
        Set(nameof(EmailBccMessage.AuthState), authState);
        Set(nameof(EmailBccMessage.ExpiresAt), EmailBccMessage.ExpiryFor(status, DateTimeOffset.UtcNow));
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.Set<EmailBccMessage>().Add(message);
        await db.SaveChangesAsync();
        if (companyId is not null || contactId is not null)
        {
            db.Set<EmailBccLink>().Add(EmailBccLink.For(message.Id, companyId, contactId));
            await db.SaveChangesAsync();
        }

        return message.Id;
    }
}
