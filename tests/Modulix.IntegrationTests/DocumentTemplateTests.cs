using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Templates;
using Modulix.Shared.Users;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0066 dilim d4: belge şablonu yönetim uçları (mutlu yol, doğrulama, tenant izolasyonu, yetki).</summary>
public sealed class DocumentTemplateTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates/documents";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, HttpClient Client);

    [Fact]
    public async Task Two_language_template_is_saved_activated_listed_copied_and_deleted()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateCatalogDto catalog = await ReadAsync<DocumentTemplateCatalogDto>(await setup.Client.GetAsync($"{Api}/catalog"), HttpStatusCode.OK);
        Assert.Contains(catalog.Entities, e => e.EntityKey == CrmModule.Entities.Lead);
        Assert.Equal(["belge.tarih", "belge.hazirlayan", "sirket.ad"], catalog.CommonFields);

        SaveDocumentTemplateRequest request = Request("Teklif mektubu") with
        {
            Texts =
            [
                new("tr", "<p onclick=\"x()\">{{alan.subject}} {{belge.tarih}}<img src=\"https://x.test/a.png\"></p>", "{{sirket.ad}}", "{{belge.hazirlayan}}"),
                new("en", "<p>Dear {{alan.subject}}</p><script>alert(1)</script>", "Bize yazın <info@firma.com> & ortakları", "a\r\nb\tc"),
            ],
        };
        DocumentTemplateDto created = await ReadAsync<DocumentTemplateDto>(await setup.Client.PostAsJsonAsync(Api, request), HttpStatusCode.Created);
        Assert.Equal("Draft", created.Status);
        Assert.Equal(["en", "tr"], created.Texts.Select(t => t.Language));
        Assert.Equal("<p>Dear {{alan.subject}}</p>", created.Texts[0].BodyHtml);
        Assert.Equal("<p>{{alan.subject}} {{belge.tarih}}</p>", created.Texts[1].BodyHtml);
        Assert.Equal("Bize yazın <info@firma.com> & ortakları", created.Texts[0].HeaderText);
        Assert.Equal("a b c", created.Texts[0].FooterText);
        DocumentTemplateDto read = await ReadAsync<DocumentTemplateDto>(await setup.Client.GetAsync($"{Api}/{created.Id}"), HttpStatusCode.OK);
        Assert.Equal("Bize yazın <info@firma.com> & ortakları", read.Texts[0].HeaderText);

        DocumentTemplateDto active = await ReadAsync<DocumentTemplateDto>(
            await setup.Client.PostAsJsonAsync($"{Api}/{created.Id}/activate", new SetTemplateStatusRequest(created.Version)), HttpStatusCode.OK);
        Assert.Equal("Active", active.Status);
        DocumentTemplateDto listed = Assert.Single(await ReadAsync<List<DocumentTemplateDto>>(await setup.Client.GetAsync(Api), HttpStatusCode.OK));
        Assert.Equal(2, listed.Texts.Count);

        DocumentTemplateDto copy = await ReadAsync<DocumentTemplateDto>(await setup.Client.PostAsync($"{Api}/{created.Id}/copy", null), HttpStatusCode.Created);
        Assert.Equal("Teklif mektubu (kopya)", copy.Name);
        Assert.Equal("Draft", copy.Status);
        Assert.Equal(active.Texts, copy.Texts);
        DocumentTemplateDto second = await ReadAsync<DocumentTemplateDto>(await setup.Client.PostAsync($"{Api}/{created.Id}/copy", null), HttpStatusCode.Created);
        Assert.Equal("Teklif mektubu (kopya 2)", second.Name);

        DocumentTemplateDto updated = await ReadAsync<DocumentTemplateDto>(
            await setup.Client.PutAsJsonAsync($"{Api}/{created.Id}", Request("Yeni ad") with { Version = active.Version }), HttpStatusCode.OK);
        Assert.Equal("tr", Assert.Single(updated.Texts).Language);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/{created.Id}?version={updated.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"{Api}/{created.Id}")).StatusCode);

        using IServiceScope scope = TenantScope(setup.TenantId);
        List<string> audit = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog
            .Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.DocumentTemplate && a.RecordId == created.Id)
            .Select(a => a.Changes).ToListAsync();
        Assert.Equal(4, audit.Count);
        Assert.DoesNotContain(audit, c => c.Contains("Dear", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_input_stale_version_and_limit_are_rejected()
    {
        Setup setup = await SetUpAsync();
        SaveDocumentTemplateRequest valid = Request("Belge");
        DocumentTemplateDto created = await ReadAsync<DocumentTemplateDto>(await setup.Client.PostAsJsonAsync(Api, valid), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PostAsJsonAsync(Api, valid with { Name = " BELGE " })).StatusCode);

        SaveDocumentTemplateRequest other = Request("Diğer");
        foreach (SaveDocumentTemplateRequest invalid in new[]
                 {
                     other with { Name = "  " },
                     other with { EntityKey = null },
                     other with { EntityKey = "crm.yok" },
                     other with { Scope = "1" },
                     other with { Scope = "Team" },
                     other with { DocumentKind = new string('x', 101) },
                     other with { MarginMm = 9 },
                     other with { MarginMm = 41 },
                     other with { Texts = [] },
                     other with { Texts = [new("de", "<p>x</p>")] },
                     other with { Texts = [new("tr", "<p>x</p>"), new("tr", "<p>y</p>")] },
                     other with { Texts = [new("tr", "<script>x</script>")] },
                     other with { Texts = [new("tr", new string('x', 100_001))] },
                     other with { Texts = [new("tr", "<p>{{alan.yok}}</p>")] },
                     other with { Texts = [new("tr", "<p>x</p>", "{{gonderen.ad}}")] },
                     other with { Texts = [new("tr", "<p>x</p>", null, "{{alan.yok}}")] },
                     other with { Texts = [new("tr", "<p>x</p>", new string('x', 501))] },
                     other with { Texts = [null!] },
                     other with { Texts = [new("tr", "<p>{{al<img src=\"x\">an.yok}}</p>")] },
                 })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync(Api, invalid)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Conflict,
            (await setup.Client.PutAsJsonAsync($"{Api}/{created.Id}", valid with { Version = created.Version + 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await setup.Client.PostAsJsonAsync($"{Api}/{created.Id}/activate", new SetTemplateStatusRequest(created.Version + 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.DeleteAsync($"{Api}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.DeleteAsync($"{Api}/{created.Id}?version=99")).StatusCode);

        using (IServiceScope scope = TenantScope(setup.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.DocumentTemplates.AddRange(Enumerable.Range(1, DocumentTemplateRules.MaxTemplatesPerTenant - 1).Select(i => DocumentTemplate.Create(
                $"Toplu {i}", CrmModule.Entities.Lead, null, TemplateScope.Organization, null, TemplateStatus.Draft, 20, false, false,
                setup.Admin.Id, DateTimeOffset.UtcNow)));
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync(Api, other)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsync($"{Api}/{created.Id}/copy", null)).StatusCode);
    }

    [Fact]
    public async Task Other_tenant_templates_are_not_found()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        DocumentTemplateDto foreign = await ReadAsync<DocumentTemplateDto>(await b.Client.PostAsJsonAsync(Api, Request("B şablonu")), HttpStatusCode.Created);

        Assert.Empty(await ReadAsync<List<DocumentTemplateDto>>(await a.Client.GetAsync(Api), HttpStatusCode.OK));
        foreach (HttpResponseMessage response in await WriteAllAsync(a.Client, foreign))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"{Api}/{foreign.Id}")).StatusCode);
        Assert.Equal(foreign.Version, (await b.Client.GetFromJsonAsync<DocumentTemplateDto>($"{Api}/{foreign.Id}"))!.Version);
    }

    [Fact]
    public async Task Permissions_scopes_and_support_membership_are_enforced()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateDto organization = await ReadAsync<DocumentTemplateDto>(
            await setup.Client.PostAsJsonAsync(Api, Request("Kurum")), HttpStatusCode.Created);

        HttpClient nobody = await AddMemberAsync(setup.TenantId, []);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Api}/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Api}/{organization.Id}")).StatusCode);
        foreach (HttpResponseMessage response in await WriteAllAsync(nobody, organization))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        HttpClient reader = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates, CrmModule.Permissions.LeadsRead]);
        foreach (HttpResponseMessage response in await WriteAllAsync(reader, organization))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Api, Request("Yetkisiz"))).StatusCode);
        DocumentTemplateDto personal = await ReadAsync<DocumentTemplateDto>(
            await reader.PostAsJsonAsync(Api, Request("Kişisel") with { Scope = "Personal" }), HttpStatusCode.Created);

        // Başkasının kişisel şablonu yönetici için de yoktur.
        foreach (HttpResponseMessage response in await WriteAllAsync(setup.Client, personal))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"{Api}/{personal.Id}")).StatusCode);

        // Destek erişimi etkin üye sayılmaz: yazamaz.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Memberships
                .Where(m => m.UserId == setup.Admin.Id && m.TenantId == setup.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PostAsJsonAsync(Api, Request("Destek"))).StatusCode);
        foreach (HttpResponseMessage response in await WriteAllAsync(setup.Client, organization))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Personal_template_cannot_be_raised_to_a_shared_scope_without_manage_permission()
    {
        Setup setup = await SetUpAsync();
        HttpClient reader = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates, CrmModule.Permissions.LeadsRead]);
        DocumentTemplateDto personal = await ReadAsync<DocumentTemplateDto>(
            await reader.PostAsJsonAsync(Api, Request("Kişisel") with { Scope = "Personal" }), HttpStatusCode.Created);
        TeamDetailDto team = await CreateTeamAsync(setup, "Satış");

        foreach ((string scope, Guid? teamId) in new (string, Guid?)[] { ("Organization", null), ("Team", team.Id) })
        {
            HttpResponseMessage response = await reader.PutAsJsonAsync(
                $"{Api}/{personal.Id}", Request("Kişisel") with { Scope = scope, TeamId = teamId, Version = personal.Version });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal("Personal", (await reader.GetFromJsonAsync<DocumentTemplateDto>($"{Api}/{personal.Id}"))!.Scope);
    }

    [Fact]
    public async Task Team_template_is_visible_to_members_only_and_requires_manage_to_write()
    {
        Setup setup = await SetUpAsync();
        Setup other = await SetUpAsync();
        string[] permissions = [CoreModule.Permissions.ReadTemplates, CrmModule.Permissions.LeadsRead];
        (HttpClient member, ModulixUser memberUser) = await AddUserAsync(setup.TenantId, permissions);
        HttpClient outsider = await AddMemberAsync(setup.TenantId, permissions);
        TeamDetailDto team = await CreateTeamAsync(setup, "Satış", memberUser);
        DocumentTemplateDto template = await ReadAsync<DocumentTemplateDto>(
            await setup.Client.PostAsJsonAsync(Api, Request("Ekip") with { Scope = "Team", TeamId = team.Id }), HttpStatusCode.Created);

        Assert.Equal(template.Id, Assert.Single(await ReadAsync<List<DocumentTemplateDto>>(await member.GetAsync(Api), HttpStatusCode.OK)).Id);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"{Api}/{template.Id}")).StatusCode);
        foreach (HttpResponseMessage response in await WriteAllAsync(member, template))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Empty(await ReadAsync<List<DocumentTemplateDto>>(await outsider.GetAsync(Api), HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{Api}/{template.Id}")).StatusCode);
        foreach (HttpResponseMessage response in await WriteAllAsync(outsider, template))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        TeamDetailDto foreign = await CreateTeamAsync(other, "Yabancı");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await setup.Client.PostAsJsonAsync(Api, Request("Yabancı ekip") with { Scope = "Team", TeamId = foreign.Id })).StatusCode);
    }

    private async Task<TeamDetailDto> CreateTeamAsync(Setup setup, string name, params ModulixUser[] members)
    {
        TeamDetailDto team = await ReadAsync<TeamDetailDto>(
            await setup.Client.PostAsJsonAsync("/api/teams", new SaveTeamRequest(name, null)), HttpStatusCode.Created);
        List<Guid> ids = [];
        foreach (ModulixUser member in members)
        {
            ids.Add(await factory.GetMembershipIdAsync(member.Id, setup.TenantId));
        }

        return await ReadAsync<TeamDetailDto>(
            await setup.Client.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest(ids)), HttpStatusCode.OK);
    }

    private static async Task<List<HttpResponseMessage>> WriteAllAsync(HttpClient client, DocumentTemplateDto template) =>
    [
        await client.PutAsJsonAsync($"{Api}/{template.Id}", Request("Değişti") with { Version = template.Version }),
        await client.PostAsync($"{Api}/{template.Id}/copy", null),
        await client.PostAsJsonAsync($"{Api}/{template.Id}/activate", new SetTemplateStatusRequest(template.Version)),
        await client.PostAsJsonAsync($"{Api}/{template.Id}/deactivate", new SetTemplateStatusRequest(template.Version)),
        await client.DeleteAsync($"{Api}/{template.Id}?version={template.Version}"),
    ];

    private static SaveDocumentTemplateRequest Request(string name) =>
        new(name, CrmModule.Entities.Lead, null, "Organization", null, "Draft", [new("tr", "<p>{{alan.subject}}</p>")]);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, admin, await LoginAsync(admin));
    }

    private async Task<HttpClient> AddMemberAsync(Guid tenantId, IReadOnlyCollection<string> permissions) =>
        (await AddUserAsync(tenantId, permissions)).Client;

    private async Task<(HttpClient Client, ModulixUser User)> AddUserAsync(Guid tenantId, IReadOnlyCollection<string> permissions)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        if (permissions.Count > 0)
        {
            await factory.CreateRoleAsync(tenantId, permissions, user);
        }

        return (await LoginAsync(user), user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private IServiceScope TenantScope(Guid tenantId)
    {
        IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current =
            new Modulix.Core.Contracts.Tenancy.TenantContext(tenantId, Guid.Empty, Guid.Empty);
        return scope;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
