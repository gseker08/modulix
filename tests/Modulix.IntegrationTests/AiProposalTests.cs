using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Tenancy;
using Modulix.Core.Ai;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Ai;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Ai;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;

namespace Modulix.IntegrationTests;

/// <summary>
/// Yapay zekâ önerisi altyapısı (ADR-0047 dilim 4): öneri iş kaydı yazmaz, yalnızca sahibi onaylar; doğrulama, tenant izolasyonu ve yetki.
/// Öneri oluşturan uç yoktur: servis, erişim anahtarı isteğine denk (salt okunur) bir kapsamla çağrılır.
/// </summary>
public sealed class AiProposalTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Proposals = "/api/account/ai-proposals";
    private const string FollowUp = "crm.follow-up.create";
    private const string Connector = "core.ai-connector.enabled";
    private const string Suggestions = "core.ai-connector.proposals.enabled";

    // ASCII: denetim JSON'unda kaçışlanmaz, "metin yazılmadı" iddiası boşa geçmez.
    private const string Marker = "GIZLI-ISARET-42";

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, Guid MembershipId, Guid KeyId, LeadDto Lead);

    // ---- Mutlu yol ----

    [Fact]
    public async Task Proposal_writes_no_business_record_until_the_owner_approves_it_once()
    {
        var env = await StartAsync();

        var proposed = await ProposeAsync(env);
        Assert.True(proposed.IsSuccess, $"{proposed.Error} {proposed.Reason}");
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));

        var listed = Assert.Single((await env.Client.GetFromJsonAsync<List<AiProposalDto>>(Proposals))!);
        Assert.Equal("Pending", listed.Status);
        Assert.Equal(Marker, listed.Changes.Single(c => c.Field == "subject").After);
        Assert.Equal(env.User.Id.ToString(), listed.Changes.Single(c => c.Field == "assigneeId").After);

        var response = await DecideAsync(env.Client, listed, "approve");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var applied = (await response.Content.ReadFromJsonAsync<AiProposalDto>())!;
        Assert.Equal("Applied", applied.Status);
        Assert.NotNull(applied.ResultRecordId);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.ActivityLinks"));
        Assert.Equal(1, await factory.ScalarAsync<int>(
            env.Tenant.Id,
            "SELECT COUNT(*) FROM crm.ActivityLinks WHERE TenantId = @t AND ActivityId = @a AND EntityKey = 'crm.lead' AND RecordId = @r",
            ("@t", env.Tenant.Id), ("@a", applied.ResultRecordId!.Value), ("@r", env.Lead.Id)));

        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, listed, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, applied, "approve")).StatusCode);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));

        // Denetim: öneri ve onay yazılır, konu metni yazılmaz.
        var audit = await factory.ScalarAsync<string>(
            env.Tenant.Id, "SELECT STRING_AGG(CAST(Changes AS nvarchar(max)), ' ') FROM core.AuditLog WHERE TenantId = @t AND Action = 22", ("@t", env.Tenant.Id));
        Assert.Contains("proposal.create", audit!, StringComparison.Ordinal);
        Assert.Contains("proposal.approve", audit!, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, audit!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retrying_an_interrupted_approval_with_the_link_in_place_reports_applied()
    {
        var env = await StartAsync();
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(env.Client, dto, "approve")).StatusCode);

        // Aktivite ve bağ kurulduktan sonra, sonuç yazılamadan kesilmiş denemeye denk durum.
        await ExecuteAsync(env.Tenant, $"UPDATE core.AiProposals SET Status = 2 WHERE Id = '{dto.Id}'");
        var response = await DecideAsync(env.Client, await DtoAsync(env, dto.Id), "approve");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var retried = (await response.Content.ReadFromJsonAsync<AiProposalDto>())!;
        Assert.Equal("Applied", retried.Status);
        Assert.Null(retried.Note);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.ActivityLinks"));
    }

    [Fact]
    public async Task A_stuck_applying_proposal_can_be_approved_again_and_a_rejected_one_cannot()
    {
        var env = await StartAsync();
        var first = (await ProposeAsync(env)).Proposal!;
        await ExecuteAsync(env.Tenant, $"UPDATE core.AiProposals SET Status = 2 WHERE Id = '{first.Id}'");
        var stuck = (await env.Client.GetFromJsonAsync<AiProposalDto>($"{Proposals}/{first.Id}"))!;
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(env.Client, stuck, "approve")).StatusCode);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));

        var second = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        var rejected = await DecideAsync(env.Client, second, "reject");
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Equal("Rejected", (await rejected.Content.ReadFromJsonAsync<AiProposalDto>())!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, await DtoAsync(env, second.Id), "approve")).StatusCode);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));

        var audit = (await factory.ScalarAsync<string>(
            env.Tenant.Id, "SELECT STRING_AGG(CAST(Changes AS nvarchar(max)), ' ') FROM core.AuditLog WHERE TenantId = @t AND Action = 22",
            ("@t", env.Tenant.Id)))!;
        Assert.Contains("proposal.reject", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retrying_an_interrupted_approval_reports_the_missing_link_as_partial()
    {
        var env = await StartAsync();
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(env.Client, dto, "approve")).StatusCode);

        // Aktivite açıldıktan sonra, bağ kurulmadan kesilmiş ilk denemeye denk durum.
        await ExecuteAsync(env.Tenant, $"DELETE FROM crm.ActivityLinks WHERE TenantId = '{env.Tenant.Id}'");
        await ExecuteAsync(env.Tenant, $"UPDATE core.AiProposals SET Status = 2 WHERE Id = '{dto.Id}'");
        var response = await DecideAsync(env.Client, await DtoAsync(env, dto.Id), "approve");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var retried = (await response.Content.ReadFromJsonAsync<AiProposalDto>())!;
        Assert.Equal("AppliedPartially", retried.Status);
        Assert.NotNull(retried.Note);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.ActivityLinks"));
    }

    [Fact]
    public async Task A_stuck_proposal_that_cannot_be_approved_is_closed_as_unknown_not_rejected()
    {
        var env = await StartAsync();
        var first = (await ProposeAsync(env)).Proposal!;
        await ExecuteAsync(env.Tenant, $"UPDATE core.AiProposals SET Status = 2, ExpiresAt = DATEADD(day, -1, SYSUTCDATETIME()) WHERE Id = '{first.Id}'");
        var stuck = await DtoAsync(env, first.Id);
        Assert.Equal("Unknown", stuck.Status);
        await SetSettingAsync(env.Client, Suggestions, "false");

        var response = await DecideAsync(env.Client, stuck, "reject");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var closed = (await response.Content.ReadFromJsonAsync<AiProposalDto>())!;
        Assert.Equal("Unknown", closed.Status);
        Assert.NotNull(closed.DecidedAt);
        Assert.NotNull(closed.Note);
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, closed, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, closed, "reject")).StatusCode);
    }

    // ---- Doğrulama ----

    [Fact]
    public async Task Actions_targets_and_parameters_outside_the_allow_list_are_rejected()
    {
        var env = await StartAsync();

        Assert.Equal(AiProposalError.Invalid, (await ProposeAsync(env, action: "core.notify")).Error);
        Assert.Equal(AiProposalError.Invalid, (await ProposeAsync(env, action: "yok.boyle")).Error);
        var wrongType = await ProposeAsync(env, target: new RecordRef(CrmModule.Entities.Company, Guid.NewGuid()));
        Assert.Equal(AiProposalError.Invalid, wrongType.Error);
        Assert.Contains("kayıt türü", wrongType.Reason!, StringComparison.Ordinal);
        Assert.Equal(AiProposalError.Invalid, (await ProposeAsync(env, target: new RecordRef(CrmModule.Entities.Lead, Guid.NewGuid()))).Error);
        foreach (var parameters in new[]
        {
            new JsonObject { ["subject"] = "Ara", ["assigneeId"] = env.User.Id.ToString() },
            new JsonObject { ["subject"] = "Ara", ["externalId"] = "x" },
            new JsonObject { ["subject"] = " " },
            new JsonObject(),
            new JsonObject { ["subject"] = new JsonObject { ["$field"] = "crm.lead.subject" } },
            new JsonObject { ["subject"] = new string('a', 201) },
            new JsonObject { ["subject"] = "Ara", ["dueInDays"] = 400 },
            new JsonObject { ["subject"] = "Ara", ["dueInDays"] = "3" },
        })
        {
            var result = await ProposeAsync(env, parameters: parameters);
            Assert.True(result.Error == AiProposalError.Invalid, $"{parameters.ToJsonString()} -> {result.Error}");
        }

        Assert.Equal(0, await CountAsync(env.Tenant, "core.AiProposals"));
    }

    [Fact]
    public async Task Both_settings_are_required_to_propose_and_to_approve()
    {
        var env = await StartAsync(suggestions: false);
        Assert.Equal(AiProposalError.Disabled, (await ProposeAsync(env)).Error);

        await SetSettingAsync(env.Client, Suggestions, "true");
        await SetSettingAsync(env.Client, Connector, "false");
        Assert.Equal(AiProposalError.Disabled, (await ProposeAsync(env)).Error);

        await SetSettingAsync(env.Client, Connector, "true");
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        await SetSettingAsync(env.Client, Suggestions, "false");
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        await SetSettingAsync(env.Client, Suggestions, "true");
        await SetSettingAsync(env.Client, Connector, "false");
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
    }

    [Fact]
    public async Task Expired_proposals_and_the_pending_limit_are_enforced_and_a_changed_target_needs_a_new_approval()
    {
        var env = await StartAsync();
        var expired = (await ProposeAsync(env)).Proposal!;
        await ExecuteAsync(env.Tenant, $"UPDATE core.AiProposals SET ExpiresAt = DATEADD(day, -1, SYSUTCDATETIME()) WHERE Id = '{expired.Id}'");
        var expiredDto = await DtoAsync(env, expired.Id);
        Assert.Equal("Expired", expiredDto.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, expiredDto, "approve")).StatusCode);

        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        var update = await env.Client.PutAsJsonAsync($"/api/crm/leads/{env.Lead.Id}",
            new SaveLeadRequest("Değişen konu", LastName: "Kaya", Version: env.Lead.Version));
        Assert.True(update.IsSuccessStatusCode, await update.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));

        // Eski sürümle tekrar onaylanamaz; güncel hali gören onaylar.
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(env.Client, await DtoAsync(env, dto.Id), "approve")).StatusCode);

        for (int i = 0; i < AiProposalService.MaxPending; i++)
        {
            Assert.True((await ProposeAsync(env)).IsSuccess);
        }

        Assert.Equal(AiProposalError.LimitReached, (await ProposeAsync(env)).Error);
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task Another_tenant_cannot_see_decide_or_target_a_proposal()
    {
        var a = await StartAsync();
        var b = await StartAsync();
        var dto = await DtoAsync(a, (await ProposeAsync(a)).Proposal!.Id);

        Assert.Empty((await b.Client.GetFromJsonAsync<List<AiProposalDto>>(Proposals))!);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Proposals}/{dto.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(b.Client, dto, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(b.Client, dto, "reject")).StatusCode);
        Assert.Equal(AiProposalError.Invalid, (await ProposeAsync(b, target: new RecordRef(CrmModule.Entities.Lead, a.Lead.Id))).Error);
        Assert.Equal(AiProposalError.Forbidden, (await ProposeAsync(b with { KeyId = a.KeyId })).Error);
        Assert.Equal(0, await CountAsync(a.Tenant, "crm.Activities"));
        Assert.Equal(0, await CountAsync(b.Tenant, "crm.Activities"));
    }

    // ---- Yetki ----

    [Fact]
    public async Task Only_the_owner_in_a_cookie_session_with_a_propose_key_can_act()
    {
        var env = await StartAsync();
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);

        var colleague = await factory.CreateUserAsync(env.Tenant);
        await factory.MakeAdministratorAsync(env.Tenant.Id, colleague);
        using var other = await LoginAsync(colleague.Email!);
        Assert.Empty((await other.GetFromJsonAsync<List<AiProposalDto>>(Proposals))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Proposals}/{dto.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(other, dto, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(other, dto, "reject")).StatusCode);

        // Erişim anahtarı onay veremez: uç anahtarı tanımaz; salt okunur bağlam serviste de reddedilir.
        var (keyId, raw) = await IssueKeyAsync(env.Tenant, env.User, AccessKeyScopes.McpPropose);
        using var keyClient = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false });
        keyClient.DefaultRequestHeaders.Authorization = new("Bearer", raw);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DecideAsync(keyClient, dto, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DecideAsync(keyClient, dto, "reject")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keyClient.GetAsync(Proposals)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keyClient.GetAsync($"{Proposals}/{dto.Id}")).StatusCode);
        using (var scope = KeyScope(env))
        {
            var service = scope.ServiceProvider.GetRequiredService<AiProposalService>();
            var version = Convert.FromBase64String(dto.Version);
            Assert.Equal(AiProposalError.Forbidden, (await service.ApproveAsync(dto.Id, version, CancellationToken.None)).Error);
            Assert.Equal(AiProposalError.Forbidden, (await service.RejectAsync(dto.Id, version, CancellationToken.None)).Error);
        }

        // Salt okuma kapsamlı anahtar öneri bırakamaz.
        var (readKey, _) = await IssueKeyAsync(env.Tenant, env.User, AccessKeyScopes.McpRead);
        Assert.Equal(AiProposalError.Forbidden, (await ProposeAsync(env with { KeyId = readKey })).Error);
        Assert.NotEqual(Guid.Empty, keyId);
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
    }

    [Fact]
    public async Task Write_and_assign_permissions_are_checked_at_proposal_and_approval()
    {
        var env = await StartAsync();
        var member = await factory.CreateUserAsync(env.Tenant);
        await factory.CreateRoleAsync(env.Tenant.Id, [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.ActivitiesRead], member);
        var reader = await ForMemberAsync(env, member);
        Assert.Equal(AiProposalError.Forbidden, (await ProposeAsync(reader)).Error);

        // Başkasının kaydında aktivite sorumluya atanır: atama izni ister.
        await factory.CreateRoleAsync(
            env.Tenant.Id, [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.ActivitiesRead, CrmModule.Permissions.ActivitiesWrite], member);
        var writer = await ForMemberAsync(env, member);
        var denied = await ProposeAsync(writer);
        Assert.Equal(AiProposalError.Invalid, denied.Error);
        Assert.Contains("atama", denied.Reason!, StringComparison.Ordinal);

        // Onaydan önce yazma izni alınırsa onay reddedilir.
        var own = (await ProposeAsync(env)).Proposal!;
        var dto = await DtoAsync(env, own.Id);
        var admin = await factory.CreateUserAsync(env.Tenant);
        await factory.MakeAdministratorAsync(env.Tenant.Id, admin);
        await factory.CreateRoleAsync(env.Tenant.Id, [CrmModule.Permissions.LeadsRead, CrmModule.Permissions.ActivitiesRead], env.User);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
    }

    [Fact]
    public async Task Support_membership_and_a_read_only_license_block_proposals_and_approvals()
    {
        var env = await StartAsync();
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);

        await factory.SetEntitlementEndAsync(env.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(AiProposalError.Forbidden, (await ProposeAsync(env)).Error);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        await factory.SetEntitlementEndAsync(env.Tenant.Id, CrmModule.ModuleKey, null);

        // Destek üyeliği: hiç etkin üye olarak okunmamış (önbellekte olmayan) bir yöneticinin üyeliği desteğe çevrilir.
        var support = await factory.CreateUserAsync(env.Tenant);
        await factory.MakeAdministratorAsync(env.Tenant.Id, support);
        var supportEnv = await ForMemberAsync(env, support);
        using (var scope = factory.OpenScope(env.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == supportEnv.MembershipId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(AiProposalError.Forbidden, (await ProposeAsync(supportEnv)).Error);
        Assert.Equal(1, await CountAsync(env.Tenant, "core.AiProposals"));
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
    }

    [Fact]
    public async Task Denied_proposals_and_approvals_are_audited_without_their_text()
    {
        var env = await StartAsync();
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        await SetSettingAsync(env.Client, Suggestions, "false");

        Assert.Equal(AiProposalError.Disabled, (await ProposeAsync(env)).Error);
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(env.Client, dto, "approve")).StatusCode);
        await SetSettingAsync(env.Client, Suggestions, "true");
        var (readKey, _) = await IssueKeyAsync(env.Tenant, env.User, AccessKeyScopes.McpRead);
        Assert.Equal(AiProposalError.Forbidden, (await ProposeAsync(env with { KeyId = readKey })).Error);

        var audit = (await factory.ScalarAsync<string>(
            env.Tenant.Id, "SELECT STRING_AGG(CAST(Changes AS nvarchar(max)), '|') FROM core.AuditLog WHERE TenantId = @t AND Action = 22",
            ("@t", env.Tenant.Id)))!;
        var entries = audit.Split('|');
        Assert.Equal(2, entries.Count(e => e.Contains("Disabled", StringComparison.Ordinal)));
        Assert.Single(entries, e => e.Contains("Forbidden", StringComparison.Ordinal));
        Assert.DoesNotContain(Marker, audit, StringComparison.Ordinal);
    }

    // ---- İptal edilen anahtar ----

    [Fact]
    public async Task A_proposal_left_by_a_revoked_key_cannot_be_approved_but_can_be_rejected()
    {
        var env = await StartAsync();
        var dto = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync($"/api/account/access-keys/{env.KeyId}")).StatusCode);

        var response = await DecideAsync(env.Client, dto, "approve");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("KeyRevoked", (string?)problem["code"]);
        Assert.Equal(0, await CountAsync(env.Tenant, "crm.Activities"));
        Assert.Equal("Pending", (await DtoAsync(env, dto.Id)).Status);

        var rejected = await DecideAsync(env.Client, await DtoAsync(env, dto.Id), "reject");
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Equal("Rejected", (await rejected.Content.ReadFromJsonAsync<AiProposalDto>())!.Status);

        var audit = (await factory.ScalarAsync<string>(
            env.Tenant.Id, "SELECT STRING_AGG(CAST(Changes AS nvarchar(max)), ' ') FROM core.AuditLog WHERE TenantId = @t AND Action = 22",
            ("@t", env.Tenant.Id)))!;
        Assert.Contains("KeyRevoked", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_expired_key_does_not_block_approval_but_a_missing_key_does()
    {
        var env = await StartAsync();
        var expired = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        var orphan = await DtoAsync(env, (await ProposeAsync(env)).Proposal!.Id);
        await ExecuteAsync(env.Tenant, $"UPDATE platform.AccessKeys SET ExpiresAt = DATEADD(day, -1, SYSUTCDATETIME()) WHERE Id = '{env.KeyId}'");

        var response = await DecideAsync(env.Client, expired, "approve");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));

        await ExecuteAsync(env.Tenant, $"DELETE FROM platform.AccessKeys WHERE Id = '{env.KeyId}'");
        var refused = await DecideAsync(env.Client, orphan, "approve");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("KeyRevoked", (string?)(await refused.Content.ReadFromJsonAsync<JsonObject>())!["code"]);
        Assert.Equal(1, await CountAsync(env.Tenant, "crm.Activities"));
    }

    // ---- Yardımcılar ----

    private async Task<Env> StartAsync(bool suggestions = true)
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

        var created = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Teklif isteği", LastName: "Kaya"));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var lead = (await created.Content.ReadFromJsonAsync<LeadDto>())!;
        var (keyId, _) = await IssueKeyAsync(tenant, user, AccessKeyScopes.McpPropose);
        return new Env(tenant, user, client, await factory.GetMembershipIdAsync(user.Id, tenant.Id), keyId, lead);
    }

    private async Task<Env> ForMemberAsync(Env env, ModulixUser member)
    {
        var (keyId, _) = await IssueKeyAsync(env.Tenant, member, AccessKeyScopes.McpPropose);
        return env with { User = member, KeyId = keyId, MembershipId = await factory.GetMembershipIdAsync(member.Id, env.Tenant.Id) };
    }

    private async Task<(Guid Id, string Raw)> IssueKeyAsync(Tenant tenant, ModulixUser user, string scope)
    {
        using var services = factory.OpenScope(tenant.Id);
        var issued = await services.ServiceProvider.GetRequiredService<PersonalAccessKeys>()
            .IssueAsync(user.Id, tenant.Id, "Öneri", 30, scope, CancellationToken.None);
        return (issued.Key.Id, issued.RawKey);
    }

    // Erişim anahtarıyla gelen isteğe denk kapsam: salt okunur tenant bağlamı.
    private IServiceScope KeyScope(Env env)
    {
        var scope = factory.OpenScope(env.Tenant.Id, (env.User.Id, env.MembershipId));
        var accessor = scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>();
        accessor.Current = accessor.Current! with { ReadOnly = true };
        return scope;
    }

    private async Task<AiProposalResult> ProposeAsync(Env env, string action = FollowUp, RecordRef? target = null, JsonObject? parameters = null)
    {
        using var scope = KeyScope(env);
        return await scope.ServiceProvider.GetRequiredService<AiProposalService>().ProposeAsync(
            new AiProposalRequest(
                env.KeyId, action, target ?? new RecordRef(CrmModule.Entities.Lead, env.Lead.Id),
                parameters ?? new JsonObject { ["subject"] = Marker, ["dueInDays"] = 2 }),
            CancellationToken.None);
    }

    private static async Task<AiProposalDto> DtoAsync(Env env, Guid id) => (await env.Client.GetFromJsonAsync<AiProposalDto>($"{Proposals}/{id}"))!;

    private static Task<HttpResponseMessage> DecideAsync(HttpClient client, AiProposalDto dto, string decision) =>
        client.PostAsJsonAsync($"{Proposals}/{dto.Id}/{decision}", new AiProposalDecisionRequest(dto.Version));

    private async Task<int> CountAsync(Tenant tenant, string table) =>
        await factory.ScalarAsync<int>(tenant.Id, $"SELECT COUNT(*) FROM {table} WHERE TenantId = @t", ("@t", tenant.Id));

    private async Task ExecuteAsync(Tenant tenant, string sql)
    {
        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(sql));
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
