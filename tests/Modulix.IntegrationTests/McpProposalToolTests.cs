using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Account;
using Modulix.Shared.Ai;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// MCP öneri aracı <c>propose_follow_up</c> ve erişim anahtarı kapsamı (ADR-0047 dilim 4): anahtar hiçbir iş kaydı yazmaz, öneriyi sahibi
/// onaylar; doğrulama, tenant izolasyonu, yetki ve denetim.
/// </summary>
public sealed class McpProposalToolTests : IClassFixture<ModulixApiFactory>
{
    private const string Keys = "/api/account/access-keys";
    private const string Proposals = "/api/account/ai-proposals";
    private const string Mcp = "/api/mcp";
    private const string Tool = "propose_follow_up";
    private const string Connector = "core.ai-connector.enabled";
    private const string Suggestions = "core.ai-connector.proposals.enabled";

    // ASCII: denetim JSON'unda kaçışlanmaz, "metin yazılmadı" iddiası boşa geçmez.
    private const string Marker = "GIZLI-ISARET-42";

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public McpProposalToolTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("public-url", builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, HttpClient Keyed, string Key, LeadDto Lead);

    // ---- Mutlu yol ve basamak ----

    [Theory]
    [InlineData("crm.lead")]
    [InlineData("crm.opportunity")]
    public async Task Proposal_is_left_without_writing_a_record_and_the_owner_approves_it(string type)
    {
        var env = await StartAsync();
        Guid targetId = type == "crm.lead" ? env.Lead.Id : (await CreateOpportunityAsync(env.Client)).Id;
        long before = await VersionAsync(env, type, targetId);

        var reply = await ProposeAsync(env, env.Key, Arguments(type, targetId));

        Assert.False(reply.IsError, reply.Text);
        Guid proposalId = Guid.Parse(Prop(reply.Json!, "proposalId")!.GetValue<string>());
        Assert.Equal("Pending", Prop(reply.Json!, "status")!.GetValue<string>());
        Assert.Equal($"https://app.modulix.test/hesabim/yapay-zeka-onerileri/{proposalId}", Prop(reply.Json!, "approvalUrl")!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(Prop(reply.Json!, "dueDate")?.GetValue<string>()));
        Assert.True(Prop(reply.Json!, "expiresAt")!.GetValue<DateTimeOffset>() > DateTimeOffset.UtcNow);
        Assert.Contains("kayıt yazılmadı", Prop(reply.Json!, "message")!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(Prop(reply.Json!, "assigneeId"));

        // Araç hiçbir iş kaydı yazmaz, hedef değişmez.
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
        Assert.Equal(before, await VersionAsync(env, type, targetId));

        // Denetim: araç çağrısı ve öneri satırı, metinsiz.
        string audit = await AuditAsync(env.Tenant);
        Assert.Contains(Tool, audit, StringComparison.Ordinal);
        Assert.Contains("proposal.create", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, audit, StringComparison.Ordinal);

        var dto = (await env.Client.GetFromJsonAsync<AiProposalDto>($"{Proposals}/{proposalId}"))!;
        var decision = new AiProposalDecisionRequest(dto.Version);

        // Anahtar kendi önerisini onaylayamaz.
        using var keyOnly = NewClient(cookies: false);
        keyOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", env.Key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keyOnly.PostAsJsonAsync($"{Proposals}/{proposalId}/approve", decision)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keyOnly.PostAsJsonAsync($"{Proposals}/{proposalId}/reject", decision)).StatusCode);
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
        Assert.Equal("Pending", (await env.Client.GetFromJsonAsync<AiProposalDto>($"{Proposals}/{proposalId}"))!.Status);

        var approved = await env.Client.PostAsJsonAsync($"{Proposals}/{proposalId}/approve", decision);
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));
    }

    // ---- Doğrulama ----

    [Fact]
    public async Task Invalid_input_is_a_tool_error_and_is_audited_without_text()
    {
        var env = await StartAsync();
        var cases = new[]
        {
            Arguments("crm.lead", env.Lead.Id, subject: " "),
            Arguments("crm.lead", env.Lead.Id, subject: Marker + new string('a', 200)),
            Arguments("crm.lead", env.Lead.Id, dueInDays: 400),
            new JsonObject { ["type"] = "crm.lead", ["id"] = "guid-degil", ["subject"] = Marker },
            Arguments("crm.company", Guid.NewGuid()),
        };
        foreach (JsonObject arguments in cases)
        {
            var reply = await ProposeAsync(env, env.Key, arguments);
            Assert.True(reply.IsError, $"{arguments.ToJsonString()} -> {reply.Text}");
        }

        Assert.Equal(0, await CountAsync(env.Tenant, "core.AiProposals"));
        Assert.Equal(cases.Length, await ResultCountAsync(env.Tenant, "invalid-argument"));
        string audit = await AuditAsync(env.Tenant);
        Assert.DoesNotContain(Marker, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("crm.company", audit, StringComparison.Ordinal);

        for (int i = 0; i < 20; i++)
        {
            var ok = await ProposeAsync(env, env.Key, Arguments("crm.lead", env.Lead.Id));
            Assert.False(ok.IsError, ok.Text);
        }

        var full = await ProposeAsync(env, env.Key, Arguments("crm.lead", env.Lead.Id));
        Assert.True(full.IsError);
        Assert.Contains("bekleyen öneri", full.Text, StringComparison.Ordinal);
        Assert.Equal(1, await ResultCountAsync(env.Tenant, "limit-reached"));
    }

    // ---- Tenant izolasyonu ve bağlam ----

    [Fact]
    public async Task Another_tenants_record_is_not_found_and_alternating_calls_stay_in_their_own_tenant()
    {
        var a = await StartAsync();
        var b = await StartAsync(leadSubject: "BFIRMA-KONUSU");

        var foreign = await ProposeAsync(a, a.Key, Arguments("crm.lead", b.Lead.Id));
        Assert.True(foreign.IsError);
        Assert.Contains("Hedef kayıt bulunamadı.", foreign.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("BFIRMA-KONUSU", foreign.Text, StringComparison.Ordinal);
        var missing = await ProposeAsync(a, a.Key, Arguments("crm.lead", Guid.NewGuid()));
        Assert.Equal(missing.Text, foreign.Text);
        Assert.Equal(0, await CountAsync(a.Tenant, "core.AiProposals"));
        Assert.Equal(0, await CountAsync(b.Tenant, "core.AiProposals"));

        for (int i = 0; i < 3; i++)
        {
            Assert.False((await ProposeAsync(a, a.Key, Arguments("crm.lead", a.Lead.Id))).IsError);
            Assert.False((await ProposeAsync(b, b.Key, Arguments("crm.lead", b.Lead.Id))).IsError);
        }

        Assert.All((await a.Client.GetFromJsonAsync<List<AiProposalDto>>(Proposals))!, p => Assert.Equal(a.Lead.Id, p.TargetRecordId));
        Assert.Equal(3, await CountAsync(a.Tenant, "core.AiProposals"));
        Assert.Equal(3, await CountAsync(b.Tenant, "core.AiProposals"));
    }

    // ---- Yetki ----

    [Fact]
    public async Task Read_key_does_not_list_the_tool_and_a_direct_call_is_forbidden()
    {
        var env = await StartAsync();
        string readKey = await CreateKeyAsync(env.Client, null);

        Assert.Contains(Tool, await ListToolsAsync(env, env.Key), StringComparison.Ordinal);
        string readTools = await ListToolsAsync(env, readKey);
        Assert.DoesNotContain(Tool, readTools, StringComparison.Ordinal);
        Assert.Contains("search_records", readTools, StringComparison.Ordinal);

        var reply = await ProposeAsync(env, readKey, Arguments("crm.lead", env.Lead.Id));
        Assert.True(reply.IsError);
        Assert.Equal(1, await ResultCountAsync(env.Tenant, "forbidden"));
        Assert.Equal(0, await CountAsync(env.Tenant, "core.AiProposals"));
    }

    [Fact]
    public async Task Disabled_settings_block_the_tool()
    {
        var env = await StartAsync();
        await SetSettingAsync(env.Client, Suggestions, "false");

        Assert.Contains(Tool, await ListToolsAsync(env, env.Key), StringComparison.Ordinal);
        var reply = await ProposeAsync(env, env.Key, Arguments("crm.lead", env.Lead.Id));
        Assert.True(reply.IsError);
        Assert.Contains("kapalı", reply.Text, StringComparison.Ordinal);
        Assert.Equal(1, await ResultCountAsync(env.Tenant, "disabled"));

        // Bağlayıcı kapalıysa uç bütünüyle reddeder.
        await SetSettingAsync(env.Client, Suggestions, "true");
        await SetSettingAsync(env.Client, Connector, "false");
        using var response = await SendAsync(env.Keyed, env.Key, "tools/call", ToolCall(Arguments("crm.lead", env.Lead.Id)));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountAsync(env.Tenant, "core.AiProposals"));
    }

    [Fact]
    public async Task Missing_permission_out_of_scope_record_and_support_membership_cannot_propose()
    {
        var env = await StartAsync();

        var (_, readerKey) = await MemberKeyAsync(env, [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.ActivitiesRead], Scope.All);
        var noWrite = await ProposeAsync(env, readerKey, Arguments("crm.lead", env.Lead.Id));
        Assert.True(noWrite.IsError);
        Assert.Contains("yetkiniz yok", noWrite.Text, StringComparison.Ordinal);

        var (_, ownKey) = await MemberKeyAsync(
            env, [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.ActivitiesRead, CrmModule.Permissions.ActivitiesWrite], Scope.Own);
        var outOfScope = await ProposeAsync(env, ownKey, Arguments("crm.lead", env.Lead.Id));
        Assert.True(outOfScope.IsError);
        Assert.Contains("Hedef kayıt bulunamadı.", outOfScope.Text, StringComparison.Ordinal);

        var support = await factory.CreateUserAsync(env.Tenant);
        await factory.MakeAdministratorAsync(env.Tenant.Id, support);
        string supportKey;
        using (var scope = factory.OpenScope(env.Tenant.Id))
        {
            supportKey = (await scope.ServiceProvider.GetRequiredService<PersonalAccessKeys>()
                .IssueAsync(support.Id, env.Tenant.Id, "Destek", 30, AccessKeyScopes.McpPropose, CancellationToken.None)).RawKey;
            Guid membershipId = await factory.GetMembershipIdAsync(support.Id, env.Tenant.Id);
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Memberships.Where(m => m.Id == membershipId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        using var response = await SendAsync(env.Keyed, supportKey, "tools/call", ToolCall(Arguments("crm.lead", env.Lead.Id)));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountAsync(env.Tenant, "core.AiProposals"));
    }

    // ---- Anahtar uçları ----

    [Fact]
    public async Task Key_scope_is_validated_gated_by_the_setting_and_shown_in_lists_mail_and_audit()
    {
        var env = await StartAsync(suggestions: false);

        foreach (string invalid in new[] { "mcp.write", "MCP.PROPOSE", "" })
        {
            var response = await env.Client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("Geçersiz", 30, invalid));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }

        Assert.False((await env.Client.GetFromJsonAsync<AccessKeyStatusDto>($"{Keys}/status"))!.ProposalsEnabled);
        var closed = await env.Client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("Öneri", 30, AccessKeyScopeNames.Propose));
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);

        await SetSettingAsync(env.Client, Suggestions, "true");
        Assert.True((await env.Client.GetFromJsonAsync<AccessKeyStatusDto>($"{Keys}/status"))!.ProposalsEnabled);
        string readKey = await CreateKeyAsync(env.Client, null);
        string proposeKey = await CreateKeyAsync(env.Client, AccessKeyScopeNames.Propose);

        var own = (await env.Client.GetFromJsonAsync<List<AccessKeyDto>>(Keys))!;
        Assert.Equal(AccessKeyScopeNames.Read, own.Single(k => readKey.EndsWith(k.Hint, StringComparison.Ordinal)).Scope);
        Assert.Equal(AccessKeyScopeNames.Propose, own.Single(k => proposeKey.EndsWith(k.Hint, StringComparison.Ordinal)).Scope);
        var all = (await env.Client.GetFromJsonAsync<List<TenantAccessKeyDto>>("/api/tenant/access-keys"))!;
        Assert.Equal(AccessKeyScopeNames.Propose, all.Single(k => proposeKey.EndsWith(k.Hint, StringComparison.Ordinal)).Scope);

        using (var scope = factory.Services.CreateScope())
        {
            var mails = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
                .Where(e => e.ToAddress == env.User.Email && e.Reference == $"core.access-key-created:{env.User.Id:N}")
                .Select(e => e.HtmlBody)
                .ToListAsync();
            // HtmlEncode "ö" harfini sayısal yazar, "ı" harfini olduğu gibi bırakır.
            Assert.Contains(mails, body => body.Contains("Kapsam: yalnız okuma.", StringComparison.Ordinal));
            Assert.Contains(mails, body => body.Contains("Kapsam: okuma ve &#246;neri.", StringComparison.Ordinal));
            Assert.All(mails, body => Assert.DoesNotContain("mxk_", body, StringComparison.Ordinal));
        }

        Assert.True(await factory.ScalarAsync<int>(
            env.Tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Changes LIKE '%mcp.propose%'", ("@t", env.Tenant.Id)) >= 1);
        Assert.Equal(0, await factory.ScalarAsync<int>(
            env.Tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE TenantId = @t AND Changes LIKE '%mxk_%'", ("@t", env.Tenant.Id)));
    }

    // ---- Yardımcılar ----

    private async Task<Env> StartAsync(bool suggestions = true, string leadSubject = "Teklif isteği")
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        var client = await LoginAsync(user.Email!);
        await SetSettingAsync(client, Connector, "true");
        if (suggestions)
        {
            await SetSettingAsync(client, Suggestions, "true");
        }

        var created = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest(leadSubject, LastName: "Kaya"));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var lead = (await created.Content.ReadFromJsonAsync<LeadDto>())!;
        string key = suggestions ? await CreateKeyAsync(client, AccessKeyScopeNames.Propose) : string.Empty;
        return new Env(tenant, user, client, NewClient(cookies: false), key, lead);
    }

    private async Task<(HttpClient Client, string Key)> MemberKeyAsync(Env env, IReadOnlyCollection<string> permissions, Scope scope)
    {
        var member = await factory.CreateUserAsync(env.Tenant);
        await factory.CreateRoleAsync(env.Tenant.Id, permissions, scope, member);
        var client = await LoginAsync(member.Email!);
        return (client, await CreateKeyAsync(client, AccessKeyScopeNames.Propose));
    }

    private static async Task<OpportunityDto> CreateOpportunityAsync(HttpClient client)
    {
        var company = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..20]));
        Assert.True(company.IsSuccessStatusCode, await company.Content.ReadAsStringAsync());
        var response = await client.PostAsJsonAsync("/api/crm/opportunities",
            new SaveOpportunityRequest("Büyük iş", (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OpportunityDto>())!;
    }

    private async Task<long> VersionAsync(Env env, string type, Guid id)
    {
        var reply = await CallAsync(env.Keyed, env.Key, new JsonObject
        {
            ["name"] = "get_record",
            ["arguments"] = new JsonObject { ["type"] = type, ["id"] = id.ToString() },
        });
        Assert.False(reply.IsError, reply.Text);
        return Prop(reply.Json!, "version")!.GetValue<long>();
    }

    private static JsonObject Arguments(string type, Guid id, string subject = Marker, int dueInDays = 2) =>
        new() { ["type"] = type, ["id"] = id.ToString(), ["subject"] = subject, ["description"] = Marker, ["dueInDays"] = dueInDays };

    private static JsonObject ToolCall(JsonObject arguments) => new() { ["name"] = Tool, ["arguments"] = arguments };

    private static Task<ToolReply> ProposeAsync(Env env, string key, JsonObject arguments) => CallAsync(env.Keyed, key, ToolCall(arguments));

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = NewClient(cookies: true);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private HttpClient NewClient(bool cookies) => host.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = cookies,
        AllowAutoRedirect = false,
    });

    private static async Task<string> CreateKeyAsync(HttpClient client, string? scope)
    {
        var response = await client.PostAsJsonAsync(Keys, new CreateAccessKeyRequest("MCP öneri", 30, scope));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CreateAccessKeyResponse>())!.Key;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<int> CountAsync(Tenant tenant, string table) =>
        await factory.ScalarAsync<int>(tenant.Id, $"SELECT COUNT(*) FROM {table} WHERE TenantId = @t", ("@t", tenant.Id));

    private async Task<string> AuditAsync(Tenant tenant) => (await factory.ScalarAsync<string>(
        tenant.Id, "SELECT STRING_AGG(CAST(Changes AS nvarchar(max)), '|') FROM core.AuditLog WHERE TenantId = @t AND Action = 22", ("@t", tenant.Id)))!;

    // Yalnız araç çağrısı satırları (servisin "proposal.create" satırları sayılmaz).
    private async Task<int> ResultCountAsync(Tenant tenant, string result) =>
        (await AuditAsync(tenant)).Split('|').Count(e => e.Contains(Tool, StringComparison.Ordinal) && e.Contains($"\"{result}\"", StringComparison.Ordinal));

    private sealed record ToolReply(bool IsError, string Text, JsonNode? Json);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string key, string method, JsonObject parameters)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = method, ["params"] = parameters };
        using var request = new HttpRequestMessage(HttpMethod.Post, Mcp) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await client.SendAsync(request);
    }

    private static async Task<JsonNode> ResultAsync(HttpClient client, string key, string method, JsonObject parameters)
    {
        using var response = await SendAsync(client, key, method, parameters);
        string raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {raw}");
        string? data = raw.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal));
        JsonNode root = JsonNode.Parse(data is null ? raw : data["data:".Length..].Trim())!;
        Assert.Null(root["error"]);
        return root["result"]!;
    }

    private static async Task<string> ListToolsAsync(Env env, string key) =>
        (await ResultAsync(env.Keyed, key, "tools/list", new JsonObject()))["tools"]!.ToJsonString();

    private static async Task<ToolReply> CallAsync(HttpClient client, string key, JsonObject call)
    {
        JsonNode result = await ResultAsync(client, key, "tools/call", call);
        bool isError = result["isError"]?.GetValue<bool>() == true;
        string text = result["content"]![0]!["text"]!.GetValue<string>();
        JsonNode? json = isError ? null : result["structuredContent"] ?? JsonNode.Parse(text);
        return new ToolReply(isError, text, json);
    }

    private static JsonNode? Prop(JsonNode node, string name) =>
        node is JsonObject obj ? obj.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;
}
