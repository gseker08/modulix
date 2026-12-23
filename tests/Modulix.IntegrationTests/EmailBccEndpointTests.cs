using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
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
/// E-posta eşitleme (BCC) oturumlu uçları: adres üretme/yenileme/iptal, eşleşmeyen e-postaları atama ve silme, ayar ve kutu doğrulamaları,
/// tenant izolasyonu, yetki (use / manage, başkasının iletisi) ve temizlik işi.
/// </summary>
public sealed class EmailBccEndpointTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Base = "/api/crm/email-bcc";
    private const string Box = "eposta@kutu.example";
    private static readonly string[] UsePermissions = ["crm.email-bcc.use", "crm.companies.read", "crm.companies.write", "crm.contacts.read"];

    private sealed record Env(Tenant Tenant, ModulixUser Owner, HttpClient Client);

    [Fact]
    public async Task Owner_issues_rotates_and_revokes_the_address()
    {
        Env env = await NewEnvAsync();

        var issued = await env.Client.PostAsync($"{Base}/address", null);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        EmailBccAddressIssuedDto first = (await issued.Content.ReadFromJsonAsync<EmailBccAddressIssuedDto>())!;
        Assert.StartsWith("eposta+", first.Address);
        Assert.EndsWith("@kutu.example", first.Address);
        Assert.EndsWith(first.Hint, first.Address.Split('@')[0]);

        // Durum yanıtında ham adres yoktur, yalnız son karakterler.
        string statusJson = await env.Client.GetStringAsync($"{Base}/address");
        Assert.DoesNotContain(first.Address, statusJson);
        EmailBccAddressStatusDto status = (await env.Client.GetFromJsonAsync<EmailBccAddressStatusDto>($"{Base}/address"))!;
        Assert.True(status.HasAddress);
        Assert.Equal(first.Hint, status.Hint);

        Assert.Equal(HttpStatusCode.Conflict, (await env.Client.PostAsync($"{Base}/address", null)).StatusCode);

        var rotated = (await (await env.Client.PostAsync($"{Base}/address/rotate", null)).Content.ReadFromJsonAsync<EmailBccAddressIssuedDto>())!;
        Assert.NotEqual(first.Address, rotated.Address);
        using (IServiceScope scope = factory.OpenScope(env.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            List<EmailBccAddress> all = await db.Set<EmailBccAddress>().AsNoTracking().ToListAsync();
            Assert.Equal(2, all.Count);
            Assert.Single(all, a => a.RevokedAt is null);
            Assert.DoesNotContain(all, a => first.Address.Contains(a.TokenHash) || rotated.Address.Contains(a.TokenHash));
            Assert.NotEmpty(await db.AuditLog.Where(a => a.EntityKey == "crm.email-bcc-address").ToListAsync());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync($"{Base}/address")).StatusCode);
        Assert.False((await env.Client.GetFromJsonAsync<EmailBccAddressStatusDto>($"{Base}/address"))!.HasAddress);
        Assert.Equal(HttpStatusCode.NotFound, (await env.Client.DeleteAsync($"{Base}/address")).StatusCode);
    }

    [Fact]
    public async Task Owner_assigns_and_deletes_unmatched_mail()
    {
        Env env = await NewEnvAsync();
        Guid toAssign = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(10));
        Guid toDelete = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(10));
        var company = await env.Client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Acme A.Ş."));
        Guid companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;

        var list = (await env.Client.GetFromJsonAsync<List<EmailBccUnmatchedDto>>($"{Base}/unmatched"))!;
        Assert.Equal(2, list.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.PostAsJsonAsync($"{Base}/unmatched/{toAssign}/assign", new EmailBccAssignRequest(companyId, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync($"{Base}/unmatched/{toDelete}")).StatusCode);
        Assert.Empty((await env.Client.GetFromJsonAsync<List<EmailBccUnmatchedDto>>($"{Base}/unmatched"))!);

        using IServiceScope scope = factory.OpenScope(env.Tenant.Id);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        EmailBccMessage assigned = await db.Set<EmailBccMessage>().AsNoTracking().SingleAsync(m => m.Id == toAssign);
        Assert.Equal(EmailBccStatus.Assigned, assigned.Status);
        Assert.Null(assigned.ExpiresAt);
        Assert.Single(await db.Set<EmailBccLink>().AsNoTracking().Where(l => l.MessageId == toAssign && l.CompanyId == companyId).ToListAsync());
        Assert.False(await db.Set<EmailBccMessage>().AnyAsync(m => m.Id == toDelete));
    }

    [Fact]
    public async Task Unmatched_list_reports_the_sender_verification_state()
    {
        Env env = await NewEnvAsync();
        DateTimeOffset expires = DateTimeOffset.UtcNow.AddDays(10);
        Guid passed = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, expires, EmailBccAuthState.Passed);
        Guid unverified = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, expires, EmailBccAuthState.Unverified);

        var list = (await env.Client.GetFromJsonAsync<List<EmailBccUnmatchedDto>>($"{Base}/unmatched"))!;

        Assert.Equal("Passed", list.Single(m => m.Id == passed).AuthState);
        Assert.Equal("Unverified", list.Single(m => m.Id == unverified).AuthState);
    }

    [Fact]
    public async Task Validation_blocks_disabled_setting_missing_mailbox_and_bad_assignment()
    {
        Env off = await NewEnvAsync(enabled: false);
        Assert.Equal(HttpStatusCode.Conflict, (await off.Client.PostAsync($"{Base}/address", null)).StatusCode);
        Assert.False((await off.Client.GetFromJsonAsync<EmailBccAddressStatusDto>($"{Base}/address"))!.Enabled);

        Env noBox = await NewEnvAsync(mailbox: null);
        Assert.Equal(HttpStatusCode.Conflict, (await noBox.Client.PostAsync($"{Base}/address", null)).StatusCode);
        Assert.False((await noBox.Client.GetFromJsonAsync<EmailBccAddressStatusDto>($"{Base}/address"))!.MailboxConfigured);

        Env env = await NewEnvAsync();
        Guid id = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(10));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await env.Client.PostAsJsonAsync($"{Base}/unmatched/{id}/assign", new EmailBccAssignRequest(null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await env.Client.PostAsJsonAsync($"{Base}/unmatched/{id}/assign", new EmailBccAssignRequest(Guid.NewGuid(), null))).StatusCode);
    }

    [Fact]
    public async Task Other_tenant_cannot_see_or_assign_unmatched_mail()
    {
        Env a = await NewEnvAsync();
        Env b = await NewEnvAsync();
        Guid id = await SeedMessageAsync(a.Tenant.Id, a.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(10));
        var company = await b.Client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("B Firma"));
        Guid companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;

        Assert.Empty((await b.Client.GetFromJsonAsync<List<EmailBccUnmatchedDto>>($"{Base}/unmatched"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{Base}/unmatched/{id}/assign", new EmailBccAssignRequest(companyId, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"{Base}/unmatched/{id}")).StatusCode);
        Assert.Single((await a.Client.GetFromJsonAsync<List<EmailBccUnmatchedDto>>($"{Base}/unmatched"))!);
    }

    [Fact]
    public async Task Permissions_and_ownership_are_enforced()
    {
        Env env = await NewEnvAsync();
        Guid mine = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(10));

        // use izni olmayan kullanıcı
        HttpClient noUse = await AddUserAsync(env.Tenant, ["crm.companies.read"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noUse.GetAsync($"{Base}/address")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noUse.PostAsync($"{Base}/address", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noUse.GetAsync($"{Base}/unmatched")).StatusCode);

        // use var, manage yok: durum ucu 403; başkasının iletisi 404 ve listede yok
        HttpClient other = await AddUserAsync(env.Tenant, UsePermissions);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"{Base}/status")).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<List<EmailBccUnmatchedDto>>($"{Base}/unmatched"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Base}/unmatched/{mine}")).StatusCode);

        // manage: yalnız sayılar
        await env.Client.PostAsync($"{Base}/address", null);
        HttpClient manager = await AddUserAsync(env.Tenant, ["crm.email-bcc.manage"]);
        EmailBccAdminStatusDto status = (await manager.GetFromJsonAsync<EmailBccAdminStatusDto>($"{Base}/status"))!;
        Assert.True(status.Enabled);
        Assert.True(status.MailboxConfigured);
        Assert.Equal(1, status.ActiveAddressCount);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"{Base}/address")).StatusCode);
    }

    [Fact]
    public async Task Cleanup_job_removes_expired_mail_old_revoked_addresses_and_closes_inactive_owners()
    {
        Env env = await NewEnvAsync();
        Guid expired = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(-1));
        Guid fresh = await SeedMessageAsync(env.Tenant.Id, env.Owner.Id, EmailBccStatus.Unmatched, DateTimeOffset.UtcNow.AddDays(5));
        ModulixUser gone = await factory.CreateUserAsync(env.Tenant);
        Guid membershipId = await factory.GetMembershipIdAsync(env.Owner.Id, env.Tenant.Id);
        using (IServiceScope scope = factory.OpenScope(env.Tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            string token = EmailBccRules.NewToken();
            EmailBccAddress old = EmailBccAddress.Issue(env.Owner.Id, membershipId, EmailBccRules.Hash(token), EmailBccRules.Hint(token), null);
            old.Revoke(DateTimeOffset.UtcNow.AddDays(-100));
            db.Set<EmailBccAddress>().Add(old);
            string token2 = EmailBccRules.NewToken();
            db.Set<EmailBccAddress>().Add(EmailBccAddress.Issue(gone.Id, membershipId, EmailBccRules.Hash(token2), EmailBccRules.Hint(token2), null));
            await db.SaveChangesAsync();
        }

        await factory.DisableMembershipAsync(gone.Id, env.Tenant.Id);
        ModuleJobRun run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("crm.email-bcc-cleanup", env.Tenant.Id, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);

        using IServiceScope check = factory.OpenScope(env.Tenant.Id);
        ModulixDbContext verify = check.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.False(await verify.Set<EmailBccMessage>().AnyAsync(m => m.Id == expired));
        Assert.True(await verify.Set<EmailBccMessage>().AnyAsync(m => m.Id == fresh));
        List<EmailBccAddress> addresses = await verify.Set<EmailBccAddress>().AsNoTracking().ToListAsync();
        Assert.Single(addresses);
        Assert.Equal(gone.Id, addresses[0].UserId);
        Assert.NotNull(addresses[0].RevokedAt);
    }

    // ---- yardımcılar ----

    private async Task<Env> NewEnvAsync(bool enabled = true, string? mailbox = Box)
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser owner = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, UsePermissions, Scope.All, owner);
        using (IServiceScope scope = factory.OpenScope(tenant.Id))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            if (enabled)
            {
                db.TenantSettings.Add(new TenantSetting("crm.email-bcc.enabled", "true"));
            }

            if (mailbox is not null)
            {
                db.TenantSettings.Add(new TenantSetting("crm.email-bcc.mailbox", mailbox));
            }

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

    // Hedef (posta alıcısı) yerine doğrudan veritabanına yazar; alanların kurucusu içeride olduğundan yansımayla doldurulur.
    private async Task<Guid> SeedMessageAsync(
        Guid tenantId, Guid userId, EmailBccStatus status, DateTimeOffset? expiresAt, EmailBccAuthState authState = EmailBccAuthState.Unverified)
    {
        var message = new EmailBccMessage();
        void Set(string name, object? value) => typeof(EmailBccMessage).GetProperty(name)!.SetValue(message, value);
        Set(nameof(EmailBccMessage.UserId), userId);
        Set(nameof(EmailBccMessage.MessageId), $"<{Guid.NewGuid():N}@test>");
        Set(nameof(EmailBccMessage.Subject), "Teklif görüşmesi");
        Set(nameof(EmailBccMessage.FromAddress), "sahip@firma.example");
        Set(nameof(EmailBccMessage.BodyText), "Gövde metni");
        Set(nameof(EmailBccMessage.ReceivedAt), DateTimeOffset.UtcNow);
        Set(nameof(EmailBccMessage.Status), status);
        Set(nameof(EmailBccMessage.ExpiresAt), expiresAt);
        Set(nameof(EmailBccMessage.AuthState), authState);
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.Set<EmailBccMessage>().Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }
}
