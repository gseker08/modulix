using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Auth;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Tenancy;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Settings;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kişisel erişim anahtarı ve MCP bağlayıcısı (ADR-0047 Ek A): anahtar yönetimi, /api/mcp kimlik doğrulaması ve ret davranışı,
/// tenant izolasyonu, şema ayrımı, ham anahtarın saklanmaması, hız sınırı ve çerez akışı gerilemesi.
/// </summary>
public sealed class AccessKeyMcpTests : IClassFixture<ModulixApiFactory>
{
    private const string Keys = "/api/account/access-keys";
    private const string Mcp = "/api/mcp";
    private const string SettingKey = "core.ai-connector.enabled";
    private const int AiToolCalled = 22;
    private const int AccessKeyCreated = 20;

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public AccessKeyMcpTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("public-url", builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    // ---- 1. Mutlu yol ----

    // Kapsam sabitleri üç yerde durur (Web yalnızca Shared'a başvurabilir); ayrışırsa anahtar sessizce yanlış yetkiyle davranır.
    [Fact]
    public void Scope_constants_are_identical_in_shared_infrastructure_and_api()
    {
        Assert.Equal(AccessKeyScopes.McpRead, AccessKeyScopeNames.Read);
        Assert.Equal(AccessKeyScopes.McpPropose, AccessKeyScopeNames.Propose);
        Assert.Equal(AccessKeyScopes.McpRead, AccessKeyAuthentication.ReadScope);
        Assert.Equal(AccessKeyScopes.McpPropose, AccessKeyAuthentication.ProposeScope);
    }

    [Fact]
    public async Task Happy_path_lists_tools_calls_whoami_audits_and_marks_last_use()
    {
        var (tenant, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Asistan", 30);
        Assert.StartsWith("mxk_", created.Key, StringComparison.Ordinal);

        using var keyClient = NewKeyClient();
        var list = await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject());
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Contains("whoami", list.Body!.ToJsonString(), StringComparison.Ordinal);

        var call = await McpCallAsync(keyClient, created.Key, "tools/call", new JsonObject { ["name"] = "whoami", ["arguments"] = new JsonObject() });
        Assert.Equal(HttpStatusCode.OK, call.Status);
        string text = call.Body!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        JsonNode who = JsonNode.Parse(text)!;
        Assert.Equal(tenant.Name, (who["tenant"] ?? who["Tenant"])!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace((who["user"] ?? who["User"])!.GetValue<string>()));

        int audited = await factory.ScalarAsync<int>(
            tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Action = @a",
            ("@t", tenant.Id), ("@a", AiToolCalled));
        Assert.True(audited >= 1, "AiToolCalled denetim kaydı yok");

        var dto = (await client.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!.Single(k => k.Id == created.Id);
        Assert.NotNull(dto.LastUsedAt);
        Assert.Equal(created.Key[^4..], dto.Hint);
        Assert.False(dto.Revoked);
    }

    [Fact]
    public async Task Create_response_is_not_cached()
    {
        var (_, _, client) = await StartAsync();
        var response = await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("Önbellek", 30));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Only_propose_scope_key_lists_the_proposal_tool_and_unknown_scope_is_forbidden()
    {
        var (tenant, user, client) = await StartAsync();
        string raw;
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var issued = await scope.ServiceProvider.GetRequiredService<PersonalAccessKeys>()
                .IssueAsync(user.Id, tenant.Id, "Öneri", 30, AccessKeyScopes.McpPropose, CancellationToken.None);
            raw = issued.RawKey;
        }

        using var keyClient = NewKeyClient();
        var list = await McpCallAsync(keyClient, raw, "tools/list", new JsonObject());
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Contains("propose_follow_up", list.Body!.ToJsonString(), StringComparison.Ordinal);

        // Arayüzden üretilen anahtar salt okuma kapsamındadır; kapsam yükseltilmez.
        var created = await CreateKeyAsync(client, "Okuma", 30);
        Assert.Equal("mcp.read", await factory.ScalarAsync<string>(tenant.Id, "SELECT Scope FROM platform.AccessKeys WHERE Id = @i", ("@i", created.Id)));

        var readList = await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject());
        Assert.DoesNotContain("propose_follow_up", readList.Body!.ToJsonString(), StringComparison.Ordinal);

        // Öneri ayarı kapalıyken (varsayılan) mcp.propose anahtarı üretilemez.
        var asked = await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("İstenen", 30, "mcp.propose"));
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);

        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Guid id = created.Id;
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [platform].[AccessKeys] SET [Scope] = 'mcp.write' WHERE [Id] = {id}"));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    // ---- 2. 401'ler ----

    [Fact]
    public async Task Missing_random_revoked_and_expired_keys_are_unauthorized()
    {
        var (tenant, _, client) = await StartAsync();
        using var keyClient = NewKeyClient();

        var none = await McpCallAsync(keyClient, null, "tools/list", new JsonObject());
        Assert.Equal(HttpStatusCode.Unauthorized, none.Status);
        Assert.Contains("Bearer", none.WwwAuthenticate, StringComparison.Ordinal);

        string random = "mxk_" + RandomToken()[..43];
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpCallAsync(keyClient, random, "tools/list", new JsonObject())).Status);

        var revoked = await CreateKeyAsync(client, "İptal", 30);
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, revoked.Key, "tools/list", new JsonObject())).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Keys}/{revoked.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpCallAsync(keyClient, revoked.Key, "tools/list", new JsonObject())).Status);

        var expiring = await CreateKeyAsync(client, "Süre", 30);
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, expiring.Key, "tools/list", new JsonObject())).Status);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset past = DateTimeOffset.UtcNow.AddDays(-1);
            Guid id = expiring.Id;
            int rows = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [platform].[AccessKeys] SET [ExpiresAt] = {past} WHERE [Id] = {id}");
            Assert.Equal(1, rows);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await McpCallAsync(keyClient, expiring.Key, "tools/list", new JsonObject())).Status);
    }

    // ---- 3. Ayar ----

    [Fact]
    public async Task Disabled_setting_blocks_creation_and_later_disabling_blocks_mcp()
    {
        var (tenant, user, _) = await StartAsync(connectorEnabled: false);
        using var admin = await LoginAsync(user.Email!);
        var blocked = await admin.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("Kapalı", 30));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        await SetSettingAsync(admin, SettingKey, "true");
        var created = await CreateKeyAsync(admin, "Açık", 30);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);

        await SetSettingAsync(admin, SettingKey, "false");
        Assert.Equal(HttpStatusCode.Forbidden, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
        Assert.NotEqual(Guid.Empty, tenant.Id);
    }

    // ---- 4. Pasif üye ----

    [Fact]
    public async Task Disabled_membership_is_forbidden()
    {
        var (tenant, user, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Pasif", 30);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);

        await factory.DisableMembershipAsync(user.Id, tenant.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    // ---- 5. Tenant izolasyonu ----

    [Fact]
    public async Task Tenants_cannot_see_or_revoke_each_others_keys_and_whoami_returns_own_tenant()
    {
        var (tenantA, _, clientA) = await StartAsync();
        var (tenantB, _, clientB) = await StartAsync();
        var keyA = await CreateKeyAsync(clientA, "A anahtarı", 30);
        var keyB = await CreateKeyAsync(clientB, "B anahtarı", 30);

        var listB = (await clientB.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!;
        Assert.DoesNotContain(listB, k => k.Id == keyA.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.DeleteAsync($"{Keys}/{keyA.Id}")).StatusCode);
        Assert.Contains((await clientA.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!, k => k.Id == keyA.Id && !k.Revoked);

        using var keyClient = NewKeyClient();
        var who = await McpCallAsync(keyClient, keyA.Key, "tools/call", new JsonObject { ["name"] = "whoami", ["arguments"] = new JsonObject() });
        string text = who.Body!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains(tenantA.Name, text, StringComparison.Ordinal);
        Assert.DoesNotContain(tenantB.Name, text, StringComparison.Ordinal);
        Assert.NotEqual(keyA.Key, keyB.Key);
    }

    [Fact]
    public async Task User_in_two_tenants_sees_only_the_active_tenants_keys()
    {
        var tenantA = await factory.CreateTenantAsync();
        var tenantB = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenantA, tenantB);
        await factory.MakeAdministratorAsync(tenantA.Id, user);
        await factory.MakeAdministratorAsync(tenantB.Id, user);
        using var client = await LoginAsync(user.Email!);

        Assert.True((await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(tenantA.Id))).IsSuccessStatusCode);
        await SetSettingAsync(client, SettingKey, "true");
        var keyA = await CreateKeyAsync(client, "A'da üretildi", 30);
        Assert.Contains((await client.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!, k => k.Id == keyA.Id);

        var switched = await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(tenantB.Id));
        Assert.True(switched.IsSuccessStatusCode, await switched.Content.ReadAsStringAsync());
        Assert.DoesNotContain((await client.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!, k => k.Id == keyA.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{Keys}/{keyA.Id}")).StatusCode);
    }

    // ---- 6. Şema ayrımı ----

    [Fact]
    public async Task Key_works_only_on_mcp_and_cookie_session_does_not_work_on_mcp()
    {
        var (_, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Şema", 30);
        using var keyClient = NewKeyClient();

        foreach (string path in new[] { "/api/auth/me", Keys })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", created.Key);
            Assert.Equal(HttpStatusCode.Unauthorized, (await keyClient.SendAsync(request)).StatusCode);
        }

        // Çerezli oturum /api/mcp'de geçmez.
        using var cookieRequest = McpRequest(null, "tools/list", new JsonObject());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(cookieRequest)).StatusCode);
    }

    // ---- 7. Doğrulama ----

    [Fact]
    public async Task Invalid_days_name_and_sixth_key_are_rejected()
    {
        var (_, _, client) = await StartAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("Ad", 7))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("", 30))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest(new string('a', 101), 30))).StatusCode);

        foreach (int days in new[] { 30, 90, 365, 30, 90 })
        {
            await CreateKeyAsync(client, $"Anahtar {days}", days);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("Altıncı", 30))).StatusCode);
    }

    // ---- 8. Ham anahtar saklanmaz ----

    [Fact]
    public async Task Raw_key_is_never_stored_in_the_database_or_audit()
    {
        var (tenant, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Özet", 30);
        string raw = created.Key;

        string hash = (await factory.ScalarAsync<string>(null, "SELECT TokenHash FROM platform.AccessKeys WHERE Id = @i", ("@i", created.Id)))!;
        Assert.Equal(64, hash.Length);
        Assert.NotEqual(raw, hash);
        Assert.DoesNotContain(raw, hash, StringComparison.Ordinal);

        int created20 = await factory.ScalarAsync<int>(
            tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Action = @a", ("@t", tenant.Id), ("@a", AccessKeyCreated));
        Assert.True(created20 >= 1);
        int leaks = await factory.ScalarAsync<int>(
            tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND (Changes LIKE '%' + @raw + '%' OR Changes LIKE '%' + @hash + '%')",
            ("@t", tenant.Id), ("@raw", raw), ("@hash", hash));
        Assert.Equal(0, leaks);
    }

    // ---- 9. Origin ----

    [Fact]
    public async Task Foreign_origin_is_forbidden_and_missing_origin_works()
    {
        var (_, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Origin", 30);
        using var keyClient = NewKeyClient();

        using (var bad = McpRequest(created.Key, "tools/list", new JsonObject()))
        {
            bad.Headers.Add("Origin", "https://evil.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await keyClient.SendAsync(bad)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    // ---- 10. Hız sınırı ----

    [Fact]
    public async Task Rate_limit_returns_429_after_the_per_minute_budget()
    {
        var (_, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Hız", 30);
        using var limited = host.WithWebHostBuilder(builder => builder.UseSetting("Mcp:RateLimitPerMinute", "2"));
        using var keyClient = limited.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
            AllowAutoRedirect = false,
        });

        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    // ---- 11. Çerez akışı gerilemesi ----

    [Fact]
    public async Task Cookie_login_me_and_logout_still_work()
    {
        var (_, user, _) = await StartAsync();
        using var client = await LoginAsync(user.Email!);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.True((await client.PostAsync("/api/auth/logout", null)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    // ---- 12. Dışa aktarım ----

    [Fact]
    public async Task Export_contains_access_keys_without_the_token_hash()
    {
        var (tenant, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Dışa aktarım", 30);
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>().ExportAsync(tenant.Id, directory, CancellationToken.None);
            Assert.Contains(result.Tables, t => t is { Schema: "platform", Table: "AccessKeys", Rows: >= 1 });

            string json = await File.ReadAllTextAsync(Path.Combine(directory, "platform.AccessKeys.json"));
            Assert.Contains(created.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TokenHash", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(created.Key, json, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // ---- 12. Kullanıcı kilidi, askıdaki firma, iki adımlı doğrulama, Origin: null ----

    [Fact]
    public async Task Locked_user_key_is_unauthorized()
    {
        var (tenant, user, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Kilit", 30);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);

        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset until = DateTimeOffset.UtcNow.AddHours(1);
            Guid id = user.Id;
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [platform].[Users] SET [LockoutEnd] = {until} WHERE [Id] = {id}"));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    [Fact]
    public async Task Suspended_tenant_key_is_forbidden()
    {
        var (tenant, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Askı", 30);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            (await db.Tenants.SingleAsync(t => t.Id == tenant.Id)).Suspend();
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    [Fact]
    public async Task Key_of_member_without_two_factor_is_forbidden_when_tenant_requires_it()
    {
        var (tenant, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "2FA", 30);
        using var keyClient = NewKeyClient();
        Assert.Equal(HttpStatusCode.OK, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);

        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.TenantSettings.Add(new Modulix.Core.Settings.TenantSetting(SettingKeys.RequireTwoFactor, "true"));
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await McpCallAsync(keyClient, created.Key, "tools/list", new JsonObject())).Status);
    }

    [Fact]
    public async Task Null_origin_is_forbidden()
    {
        var (_, _, client) = await StartAsync();
        var created = await CreateKeyAsync(client, "Null", 30);
        using var keyClient = NewKeyClient();
        using var request = McpRequest(created.Key, "tools/list", new JsonObject());
        request.Headers.Add("Origin", "null");
        Assert.Equal(HttpStatusCode.Forbidden, (await keyClient.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Concurrent_creation_never_leaves_more_than_five_active_keys()
    {
        var (_, _, client) = await StartAsync();
        using var c = client;

        // Aynı kullanıcı aynı anda on anahtar ister: sınır yarışta aşılmamalı, en çok beş anahtar kalmalı.
        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(i => c.PostAsJsonAsync(Keys, new CreateAccessKeyRequest($"yarış {i}", 30))));

        int created = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(5, created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));

        var listed = (await c.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!;
        Assert.Equal(5, listed.Count(k => !k.Revoked));
    }

    // ---- yardımcılar ----

    private async Task<(Tenant Tenant, ModulixUser User, HttpClient Client)> StartAsync(bool connectorEnabled = true)
    {
        var tenant = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        var client = await LoginAsync(user.Email!);
        if (connectorEnabled)
        {
            await SetSettingAsync(client, SettingKey, "true");
        }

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

    // Anahtarlı istekler çerezsiz istemciyle atılır.
    private HttpClient NewKeyClient() => host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    });

    private static async Task<CreateAccessKeyResponse> CreateKeyAsync(HttpClient client, string name, int days)
    {
        var response = await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest(name, days));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CreateAccessKeyResponse>())!;
    }

    private static HttpRequestMessage McpRequest(string? key, string method, JsonObject parameters)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = method, ["params"] = parameters };
        var request = new HttpRequestMessage(HttpMethod.Post, Mcp)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return request;
    }

    private static async Task<McpReply> McpCallAsync(HttpClient client, string? key, string method, JsonObject parameters)
    {
        using var request = McpRequest(key, method, parameters);
        using var response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        string? www = response.Headers.WwwAuthenticate.Count > 0 ? response.Headers.WwwAuthenticate.ToString() : null;
        JsonNode? json = null;
        if (response.IsSuccessStatusCode)
        {
            // Yanıt text/event-stream: "event: message\ndata: {json}".
            string? data = text.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal));
            json = JsonNode.Parse(data is null ? text : data["data:".Length..].Trim());
        }

        return new McpReply(response.StatusCode, json, www);
    }

    private sealed record McpReply(HttpStatusCode Status, JsonNode? Body, string? WwwAuthenticate);

    private static string RandomToken() =>
        Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
