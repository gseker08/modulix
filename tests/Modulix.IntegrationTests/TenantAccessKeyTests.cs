using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Settings;

namespace Modulix.IntegrationTests;

/// <summary>
/// Yönetici erişim anahtarı uçları (ADR-0047 Ek A): GET/DELETE /api/tenant/access-keys. Yönetici başkasının anahtarını listeler ve iptal eder,
/// tenant izolasyonu, yetki, ikinci iptalde 404, denetim satırı ve sahibe giden e-posta (ham anahtar içermez).
/// </summary>
public sealed class TenantAccessKeyTests : IClassFixture<ModulixApiFactory>, IAsyncLifetime
{
    private const string Own = "/api/account/access-keys";
    private const string Admin = "/api/tenant/access-keys";
    private const string Mcp = "/api/mcp";
    private const string SettingKey = "core.ai-connector.enabled";
    private const int AccessKeyRevoked = 21;

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public TenantAccessKeyTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.WithWebHostBuilder(builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await host.DisposeAsync();

    [Fact]
    public async Task Admin_lists_member_keys_and_revokes_one_then_key_is_unauthorized()
    {
        var (tenant, admin, adminClient) = await StartAsync();
        var member = await factory.CreateUserAsync(tenant);
        using var memberClient = await LoginAsync(member.Email!);
        var first = await CreateKeyAsync(memberClient, "Üye anahtarı", 30);
        var second = await CreateKeyAsync(memberClient, "Üye ikinci", 90);

        var response = await adminClient.GetAsync(Admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        string raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("mxk_", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("hash", raw, StringComparison.OrdinalIgnoreCase);
        var list = (await response.Content.ReadFromJsonAsync<List<TenantAccessKeyDto>>())!;
        var dto = list.Single(k => k.Id == first.Id);
        Assert.Equal("Üye anahtarı", dto.Name);
        Assert.Equal(first.Key[^4..], dto.Hint);
        Assert.Equal(member.Email, dto.OwnerEmail);
        Assert.False(dto.IsMine);
        Assert.Contains(list, k => k.Id == second.Id);

        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, first.Key)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.DeleteAsync($"{Admin}/{first.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpCallAsync(keyClient, first.Key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, second.Key)).StatusCode);

        // Sahibin kendi listesinde iptal görünür; ikinci iptal 404.
        var own = (await memberClient.GetFromJsonAsync<List<AccessKeyDto>>(Own))!;
        Assert.True(own.Single(k => k.Id == first.Id).Revoked);
        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.DeleteAsync($"{Admin}/{first.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.DeleteAsync($"{Admin}/{Guid.NewGuid()}")).StatusCode);

        int audited = await factory.ScalarAsync<int>(
            tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Action = @a AND UserId = @u AND Changes LIKE '%byAdmin%'",
            ("@t", tenant.Id), ("@a", AccessKeyRevoked), ("@u", admin.Id));
        Assert.Equal(1, audited);
        int leaked = await factory.ScalarAsync<int>(
            tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Changes LIKE '%mxk_%'", ("@t", tenant.Id));
        Assert.Equal(0, leaked);
    }

    [Fact]
    public async Task Other_tenant_admin_cannot_list_or_revoke_keys()
    {
        var (tenantA, _, clientA) = await StartAsync();
        var keyA = await CreateKeyAsync(clientA, "A anahtarı", 30);
        var (_, _, clientB) = await StartAsync();

        var listB = (await clientB.GetFromJsonAsync<List<TenantAccessKeyDto>>(Admin))!;
        Assert.DoesNotContain(listB, k => k.Id == keyA.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Admin}/{keyA.Id}")).StatusCode);

        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, keyA.Key)).StatusCode);
        var listA = (await clientA.GetFromJsonAsync<List<TenantAccessKeyDto>>(Admin))!;
        Assert.False(listA.Single(k => k.Id == keyA.Id).Revoked);
        Assert.NotEqual(Guid.Empty, tenantA.Id);
    }

    [Fact]
    public async Task Member_without_settings_permission_is_forbidden()
    {
        var (tenant, _, adminClient) = await StartAsync();
        var key = await CreateKeyAsync(adminClient, "Yönetici anahtarı", 30);
        var member = await factory.CreateUserAsync(tenant);
        using var memberClient = await LoginAsync(member.Email!);

        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.GetAsync(Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.DeleteAsync($"{Admin}/{key.Id}")).StatusCode);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, key.Key)).StatusCode);

        using var anonymous = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Admin)).StatusCode);
    }

    [Fact]
    public async Task Locked_owner_key_is_still_listed()
    {
        var (tenant, _, adminClient) = await StartAsync();
        var member = await factory.CreateUserAsync(tenant);
        using var memberClient = await LoginAsync(member.Email!);
        var key = await CreateKeyAsync(memberClient, "Kilitli sahip", 30);

        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset until = DateTimeOffset.UtcNow.AddHours(1);
            Guid id = member.Id;
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [platform].[Users] SET [LockoutEnd] = {until} WHERE [Id] = {id}"));
        }

        var list = (await adminClient.GetFromJsonAsync<List<TenantAccessKeyDto>>(Admin))!;
        Assert.Contains(list, k => k.Id == key.Id && !k.Revoked);
    }

    [Fact]
    public async Task Emails_are_queued_for_owner_without_raw_key_and_not_for_own_revoke()
    {
        var (tenant, admin, adminClient) = await StartAsync();
        var member = await factory.CreateUserAsync(tenant);
        using var memberClient = await LoginAsync(member.Email!);
        var created = await CreateKeyAsync(memberClient, "<b>Posta</b>", 30);

        var createdMail = await LatestEmailAsync(member.Email!, $"core.access-key-created:{member.Id:N}");
        Assert.DoesNotContain("mxk_", createdMail.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain(created.Key, createdMail.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>Posta</b>", createdMail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Posta&lt;/b&gt;", createdMail.HtmlBody, StringComparison.Ordinal);
        Assert.Equal("tr", createdMail.Language);

        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.DeleteAsync($"{Admin}/{created.Id}")).StatusCode);
        var revokedMail = await LatestEmailAsync(member.Email!, $"core.access-key-revoked:{member.Id:N}");
        Assert.DoesNotContain("mxk_", revokedMail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Posta&lt;/b&gt;", revokedMail.HtmlBody, StringComparison.Ordinal);

        // Yönetici kendi anahtarını iptal ederse bildirim e-postası yoktur.
        var own = await CreateKeyAsync(adminClient, "Kendi", 30);
        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.DeleteAsync($"{Admin}/{own.Id}")).StatusCode);
        using var scope = factory.Services.CreateScope();
        int count = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
            .CountAsync(e => e.Reference == $"core.access-key-revoked:{admin.Id:N}");
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Support_membership_cannot_revoke_member_keys()
    {
        var (tenant, admin, adminClient) = await StartAsync();
        var member = await factory.CreateUserAsync(tenant);
        using var memberClient = await LoginAsync(member.Email!);
        var key = await CreateKeyAsync(memberClient, "Üye anahtarı", 30);

        using (var scope = factory.Services.CreateScope())
        {
            // Destek üyeliği yalnız etkin bir erişim kaydı (SupportAccessGrant) varken çözülür; kayıt yoksa üyelik hiç bulunmaz
            // ve 403 "IsSupport" korumasından değil "üyelik yok" dalından gelirdi.
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == admin.Id && m.TenantId == tenant.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
            Guid membershipId = await factory.GetMembershipIdAsync(admin.Id, tenant.Id);
            db.SupportAccessGrants.Add(new SupportAccessGrant(tenant.Id, admin.Id, membershipId, "Anahtar iptali sınaması", DateTimeOffset.UtcNow, 30));
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await adminClient.DeleteAsync($"{Admin}/{key.Id}")).StatusCode);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, key.Key)).StatusCode);
    }

    // ---- yardımcılar ----

    private async Task<QueuedEmail> LatestEmailAsync(string address, string reference)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
            .Where(e => e.ToAddress == address && e.Reference == reference)
            .OrderByDescending(e => e.CreatedAt)
            .FirstAsync();
    }

    private async Task<(Tenant Tenant, ModulixUser User, HttpClient Client)> StartAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        var client = await LoginAsync(user.Email!);
        await SetSettingAsync(client, SettingKey, "true");
        return (tenant, user, client);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private HttpClient NewKeyClient() => host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    });

    private static async Task<CreateAccessKeyResponse> CreateKeyAsync(HttpClient client, string name, int days)
    {
        var response = await client.PostAsJsonAsync(Own, new CreateAccessKeyRequest(name, days));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CreateAccessKeyResponse>())!;
    }

    private static async Task<HttpResponseMessage> McpCallAsync(HttpClient client, string key)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list", ["params"] = new JsonObject() };
        using var request = new HttpRequestMessage(HttpMethod.Post, Mcp)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await client.SendAsync(request);
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
