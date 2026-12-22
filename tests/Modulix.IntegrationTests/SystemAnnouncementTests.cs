using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Announcements;
using Modulix.Shared.Auth;
using Modulix.Shared.Platform;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0073: platform sistem duyuruları. Testler duyuruları yalnızca kendi açtıkları firmalara hedefler (veritabanı bütün test
/// sınıflarınca paylaşılır) ve sonunda yazdıkları duyuruları kaldırır.
/// </summary>
[Collection("EmailDispatch")]
public class SystemAnnouncementTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>, IAsyncLifetime
{
    private const string Platform = "/api/platform/system-announcements";
    private const string Inbox = "/api/system-announcements";

    private readonly List<Tenant> tenants = [];
    private readonly List<Guid> announcements = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (Tenant tenant in tenants)
        {
            using IServiceScope tenantScope = factory.OpenScope(tenant.Id);
            ModulixDbContext tenantDb = tenantScope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await tenantDb.SystemAnnouncementReads.ExecuteDeleteAsync();
        }

        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        List<string> references = [.. announcements.Select(id => $"core.system-announcement:{id:N}")];
        await db.EmailMessages.Where(e => references.Contains(e.Reference!)).ExecuteDeleteAsync();
        await db.SystemAnnouncements.Where(a => announcements.Contains(a.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Published_announcement_is_listed_read_and_moves_to_history_when_it_ends()
    {
        Tenant tenant = await CreateTenantAsync();
        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);
        using HttpClient admin = await LoginAdministratorAsync(tenant);
        using HttpClient otherAdmin = await LoginAdministratorAsync(tenant);

        PlatformSystemAnnouncementDto first = await PublishAsync(platform, Request(tenant) with { StartsAt = DateTimeOffset.UtcNow.AddHours(-2) });
        PlatformSystemAnnouncementDto second = await PublishAsync(platform, Request(tenant));

        SystemAnnouncementPageResponse page = await ListAsync(admin);
        Assert.Equal([second.Id, first.Id], Mine(page).Select(i => i.Id));
        Assert.All(Mine(page), i => Assert.False(i.IsRead));
        SystemAnnouncementDetailDto detail = (await admin.GetFromJsonAsync<SystemAnnouncementDetailDto>($"{Inbox}/{first.Id}"))!;
        Assert.Equal(("Metin", false), (detail.Body, detail.IsRead));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Inbox}/{first.Id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Inbox}/{first.Id}/read", null)).StatusCode);
        page = await ListAsync(admin);
        Assert.True(page.Items.Single(i => i.Id == first.Id).IsRead);
        Assert.False(page.Items.Single(i => i.Id == second.Id).IsRead);

        // "Tümünü okundu say" yalnız o üyeyi etkiler.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Inbox}/read-all", null)).StatusCode);
        Assert.Equal(0, (await ListAsync(admin)).UnreadCount);
        Assert.All(Mine(await ListAsync(otherAdmin)), i => Assert.False(i.IsRead));

        // Bitiş geçmişe çekilince duyuru güncelden geçmişe geçer; okundu bilgisi korunur.
        PlatformSystemAnnouncementDto ended = await OkAsync(await platform.PutAsJsonAsync(
            $"{Platform}/{first.Id}",
            Request(tenant) with { Title = "Bitti", StartsAt = null, EndsAt = DateTimeOffset.UtcNow.AddMinutes(-5), Version = first.Version }));
        Assert.Equal(first.StartsAt, ended.StartsAt);
        Assert.DoesNotContain((await ListAsync(admin)).Items, i => i.Id == first.Id);
        SystemAnnouncementListItemDto past = Assert.Single(Mine(await ListAsync(admin, "?view=past")));
        Assert.Equal((first.Id, "Bitti", true), (past.Id, past.Title, past.IsRead));
    }

    [Fact]
    public async Task Banner_orders_by_severity_limits_to_three_respects_audience_and_keeps_dismissals()
    {
        Tenant tenant = await CreateTenantAsync();
        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);
        using HttpClient admin = await LoginAdministratorAsync(tenant);
        using HttpClient member = await LoginAsync(await factory.CreateUserAsync(tenant));

        PlatformSystemAnnouncementDto info = await PublishAsync(platform, Request(tenant) with { Kind = SystemAnnouncementKindDto.Info });
        PlatformSystemAnnouncementDto release = await PublishAsync(platform, Request(tenant) with { Kind = SystemAnnouncementKindDto.Release });
        PlatformSystemAnnouncementDto outage = await PublishAsync(
            platform, Request(tenant) with { Kind = SystemAnnouncementKindDto.Outage, IsDismissible = false });
        PlatformSystemAnnouncementDto administratorsOnly = await PublishAsync(
            platform, Request(tenant) with { Kind = SystemAnnouncementKindDto.Maintenance, Audience = SystemAnnouncementAudienceDto.Administrators });
        PlatformSystemAnnouncementDto withoutBanner = await PublishAsync(
            platform, Request(tenant) with { Kind = SystemAnnouncementKindDto.Outage, ShowBanner = false });

        Assert.Equal([outage.Id, administratorsOnly.Id, release.Id], await BannerAsync(admin));
        Assert.Equal([outage.Id, release.Id, info.Id], await BannerAsync(member));

        Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsync($"{Inbox}/{outage.Id}/dismiss", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync($"{Inbox}/{release.Id}/dismiss", null)).StatusCode);
        Assert.Equal([outage.Id, info.Id], await BannerAsync(member));
        Assert.Contains(release.Id, await BannerAsync(admin));

        // Kapatma okundu saymaz.
        Assert.False((await ListAsync(admin)).Items.Single(i => i.Id == release.Id).IsRead);
        Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync($"{Inbox}/{info.Id}/read", null)).StatusCode);

        // Yönetim izni olmayan üye: liste, ayrıntı ve tümünü okundu 403; bantta görmediği duyuru 404.
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(Inbox)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"{Inbox}/{info.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"{Inbox}/read-all", null)).StatusCode);
        foreach (Guid hidden in new[] { administratorsOnly.Id, withoutBanner.Id })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsync($"{Inbox}/{hidden}/read", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsync($"{Inbox}/{hidden}/dismiss", null)).StatusCode);
        }
    }

    [Fact]
    public async Task Publish_queues_one_email_per_active_administrator_of_targeted_operational_tenants()
    {
        Tenant a = await CreateTenantAsync();
        Tenant b = await CreateTenantAsync();
        Tenant closed = await CreateTenantAsync();
        Tenant outside = await CreateTenantAsync();
        ModulixUser admin = await factory.CreateUserAsync(a, b);
        ModulixUser secondAdmin = await factory.CreateUserAsync(b);
        ModulixUser disabled = await factory.CreateUserAsync(a);
        ModulixUser member = await factory.CreateUserAsync(a);
        ModulixUser closedAdmin = await factory.CreateUserAsync(closed);
        ModulixUser outsideAdmin = await factory.CreateUserAsync(outside);
        await factory.MakeAdministratorAsync(a.Id, admin, disabled);
        await factory.MakeAdministratorAsync(b.Id, admin, secondAdmin);
        await factory.MakeAdministratorAsync(closed.Id, closedAdmin);
        await factory.MakeAdministratorAsync(outside.Id, outsideAdmin);
        await factory.CreateRoleAsync(a.Id, [Modulix.Core.Modules.CoreModule.Permissions.ManageUsers], member);
        await factory.DisableMembershipAsync(disabled.Id, a.Id);
        await factory.CloseTenantAsync(closed.Id);
        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);

        PlatformSystemAnnouncementDto draft = await CreateAsync(platform, Request(a, b, closed) with
        {
            Title = "Bakım <b>",
            Body = "Satır 1\n<script>",
            SendEmail = true,
        });
        Assert.Empty(await EmailsAsync(draft.Id));
        PlatformSystemAnnouncementDto published = await OkAsync(await platform.PostAsJsonAsync(
            $"{Platform}/{draft.Id}/publish", new SystemAnnouncementVersionRequest(draft.Version)));
        Assert.NotNull(published.EmailQueuedAt);

        List<QueuedEmail> emails = await EmailsAsync(draft.Id);
        Assert.Equal(new[] { admin.Email!, secondAdmin.Email! }.Order(), emails.Select(e => e.ToAddress).Order());
        Assert.All(emails, e =>
        {
            Assert.Null(e.TenantId);
            Assert.Contains("Bakım <b>", e.Subject);
            Assert.DoesNotContain("<script>", e.HtmlBody);
            Assert.Contains("&lt;script&gt;", e.HtmlBody);
            Assert.Contains("<br>", e.HtmlBody);
        });

        // Tekrar yayın ve düzenleme ikinci e-posta üretmez.
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PostAsJsonAsync(
            $"{Platform}/{draft.Id}/publish", new SystemAnnouncementVersionRequest(published.Version))).StatusCode);
        await OkAsync(await platform.PutAsJsonAsync(
            $"{Platform}/{draft.Id}", Request(a, b, closed) with { Title = "Yeni", SendEmail = true, StartsAt = null, Version = published.Version }));
        Assert.Equal(2, (await EmailsAsync(draft.Id)).Count);
    }

    [Fact]
    public async Task Email_skips_invited_and_support_memberships_and_includes_trial_tenants()
    {
        Tenant tenant = await CreateTenantAsync();
        ModulixUser active = await factory.CreateUserAsync(tenant);
        ModulixUser invited = await factory.CreateUserAsync(tenant);
        ModulixUser support = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, active, invited, support);

        // Üçünde de "Yönetici" rolü vardır; yalnız üyelik durumu ayırır.
        await SetMembershipStatusAsync(tenant.Id, invited.Id, MembershipStatus.Invited);
        await SetMembershipStatusAsync(tenant.Id, support.Id, MembershipStatus.Support);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.Tenants.Where(t => t.Id == tenant.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TenantStatus.Trial)));
        }

        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);
        PlatformSystemAnnouncementDto published = await PublishAsync(platform, Request(tenant) with { SendEmail = true });

        Assert.Equal([active.Email!], (await EmailsAsync(published.Id)).Select(e => e.ToAddress));
    }

    [Fact]
    public async Task Module_target_follows_the_entitlement_for_reading_and_email()
    {
        Tenant with = await CreateTenantAsync();
        Tenant without = await CreateTenantAsync();
        await factory.SetModuleAsync(with.Id, "crm", enabled: true);
        await factory.SetModuleAsync(without.Id, "crm", enabled: false);
        ModulixUser withAdmin = await factory.CreateUserAsync(with);
        ModulixUser withoutAdmin = await factory.CreateUserAsync(without);
        await factory.MakeAdministratorAsync(with.Id, withAdmin);
        await factory.MakeAdministratorAsync(without.Id, withoutAdmin);
        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);

        PlatformSystemAnnouncementDto published = await PublishAsync(platform, Request() with
        {
            TargetKind = SystemAnnouncementTargetKindDto.Module,
            ModuleKey = "crm",
            SendEmail = true,
        });

        List<string> recipients = [.. (await EmailsAsync(published.Id)).Select(e => e.ToAddress)];
        Assert.Contains(withAdmin.Email!, recipients);
        Assert.DoesNotContain(withoutAdmin.Email!, recipients);
        using HttpClient withClient = await LoginAsync(withAdmin);
        using HttpClient withoutClient = await LoginAsync(withoutAdmin);
        Assert.Equal(HttpStatusCode.OK, (await withClient.GetAsync($"{Inbox}/{published.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await withoutClient.GetAsync($"{Inbox}/{published.Id}")).StatusCode);

        // Hedef okuma anında değerlendirilir: modül sonradan açılınca görünür.
        await factory.SetModuleAsync(without.Id, "crm", enabled: true);
        using HttpClient again = await LoginAsync(withoutAdmin);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync($"{Inbox}/{published.Id}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_locked_fields_stale_versions_and_invisible_announcements_are_rejected()
    {
        Tenant tenant = await CreateTenantAsync();
        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);
        using HttpClient admin = await LoginAdministratorAsync(tenant);

        await AssertFieldsAsync(
            await platform.PostAsJsonAsync(Platform, Request() with { Title = "", Body = " " }), "body", "targetTenantIds", "title");
        await AssertFieldsAsync(await platform.PostAsJsonAsync(Platform, Request() with { TargetTenantIds = [Guid.NewGuid()] }), "targetTenantIds");
        foreach (string module in new[] { "core", "yok" })
        {
            await AssertFieldsAsync(
                await platform.PostAsJsonAsync(Platform, Request() with { TargetKind = SystemAnnouncementTargetKindDto.Module, ModuleKey = module }),
                "moduleKey");
        }

        await AssertFieldsAsync(
            await platform.PostAsJsonAsync(Platform, Request(tenant) with { StartsAt = DateTimeOffset.UtcNow, EndsAt = DateTimeOffset.UtcNow.AddHours(-1) }),
            "endsAt");

        // Taslak, ileri tarihli ve geri çekilen: listede ve bantta yok, kimlikle 404.
        PlatformSystemAnnouncementDto draft = await CreateAsync(platform, Request(tenant));
        PlatformSystemAnnouncementDto future = await PublishAsync(platform, Request(tenant) with { StartsAt = DateTimeOffset.UtcNow.AddDays(1) });
        PlatformSystemAnnouncementDto withdrawn = await PublishAsync(platform, Request(tenant));
        await OkAsync(await platform.PostAsJsonAsync($"{Platform}/{withdrawn.Id}/withdraw", new SystemAnnouncementVersionRequest(withdrawn.Version)));
        Assert.Empty(Mine(await ListAsync(admin)));
        Assert.Empty(Mine(await ListAsync(admin, "?view=past")));
        Assert.DoesNotContain(await BannerAsync(admin), announcements.Contains);
        foreach (Guid id in new[] { draft.Id, future.Id, withdrawn.Id, Guid.NewGuid() })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Inbox}/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"{Inbox}/{id}/read", null)).StatusCode);
        }

        // Kilitli alan, sürüm ve durum kuralları.
        await AssertFieldsAsync(
            await platform.PutAsJsonAsync($"{Platform}/{future.Id}", Request() with { TargetKind = SystemAnnouncementTargetKindDto.All, Version = future.Version }),
            "targetKind");
        await AssertFieldsAsync(await platform.PutAsJsonAsync($"{Platform}/{draft.Id}", Request(tenant)), "version");
        PlatformSystemAnnouncementDto updated = await OkAsync(
            await platform.PutAsJsonAsync($"{Platform}/{draft.Id}", Request(tenant) with { Title = "Güncel", Version = draft.Version }));
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PutAsJsonAsync($"{Platform}/{draft.Id}", Request(tenant) with { Version = draft.Version })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await platform.DeleteAsync($"{Platform}/{draft.Id}?version={draft.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await platform.DeleteAsync($"{Platform}/{future.Id}?version={future.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PostAsJsonAsync(
            $"{Platform}/{draft.Id}/withdraw", new SystemAnnouncementVersionRequest(updated.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PutAsJsonAsync(
            $"{Platform}/{withdrawn.Id}", Request(tenant) with { Version = withdrawn.Version + 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await platform.DeleteAsync($"{Platform}/{draft.Id}?version={updated.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync($"{Platform}/{draft.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_sees_nothing_state_is_per_tenant_and_export_and_delete_cover_the_rows()
    {
        Tenant a = await CreateTenantAsync();
        Tenant b = await CreateTenantAsync();
        ModulixUser both = await factory.CreateUserAsync(a, b);
        await factory.MakeAdministratorAsync(a.Id, both);
        await factory.MakeAdministratorAsync(b.Id, both);
        using HttpClient platform = await LoginPlatformAsync(PlatformRole.Operations);
        using HttpClient otherAdmin = await LoginAdministratorAsync(b);

        PlatformSystemAnnouncementDto onlyA = await PublishAsync(platform, Request(a));
        PlatformSystemAnnouncementDto shared = await PublishAsync(platform, Request(a, b));

        Assert.Equal([shared.Id], Mine(await ListAsync(otherAdmin)).Select(i => i.Id));
        Assert.DoesNotContain(onlyA.Id, await BannerAsync(otherAdmin));
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"{Inbox}/{onlyA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.PostAsync($"{Inbox}/{onlyA.Id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.PostAsync($"{Inbox}/{onlyA.Id}/dismiss", null)).StatusCode);

        // Firma yanıtında hedef firma bilgisi yoktur.
        string json = await otherAdmin.GetStringAsync($"{Inbox}/{shared.Id}");
        Assert.DoesNotContain("target", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(a.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);

        // İki firmada üye olan kişide durum firma başınadır.
        using HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(both.Email!, ModulixApiFactory.Password))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(a.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Inbox}/{shared.Id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(b.Id))).StatusCode);
        Assert.False(Assert.Single(Mine(await ListAsync(client))).IsRead);

        // Kapatma ve "tümünü okundu say" da firma başınadır: B'de yapılan A'ya, A'da okunan B'ye geçmez.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Inbox}/{shared.Id}/dismiss", null)).StatusCode);
        Assert.DoesNotContain(shared.Id, await BannerAsync(client));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(a.Id))).StatusCode);
        Assert.Contains(shared.Id, await BannerAsync(client));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Inbox}/read-all", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(b.Id))).StatusCode);
        Assert.False(Assert.Single(Mine(await ListAsync(client))).IsRead);

        // Okundu satırı RLS altındadır.
        const string Count = "SELECT COUNT(*) FROM [core].[SystemAnnouncementReads] WHERE [AnnouncementId] = @a";
        Assert.Equal(1, await factory.ScalarAsync<int>(a.Id, Count, ("@a", shared.Id)));
        // B'nin kendi satırı (kapatma) yalnız B oturumunda görünür.
        Assert.Equal(1, await factory.ScalarAsync<int>(b.Id, Count, ("@a", shared.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, Count, ("@a", shared.Id)));

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(a.Id, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "SystemAnnouncementReads", Rows: 2 });
            Assert.Contains(export.Tables, t => t is { Schema: "platform", Table: "SystemAnnouncementTargets", Rows: 2 });

            await transfer.DeleteAsync(a.Id, CancellationToken.None);
            Assert.Equal(0, await factory.ScalarAsync<int>(a.Id, Count, ("@a", shared.Id)));
            Assert.Equal(0, await factory.ScalarAsync<int>(
                null, "SELECT COUNT(*) FROM [platform].[SystemAnnouncementTargets] WHERE [TenantId] = @t", ("@t", a.Id)));

            // A'nın silinmesi B'nin hedef ve okundu satırlarına dokunmaz.
            Assert.Equal(1, await factory.ScalarAsync<int>(b.Id, Count, ("@a", shared.Id)));
            Assert.Equal(1, await factory.ScalarAsync<int>(
                null, "SELECT COUNT(*) FROM [platform].[SystemAnnouncementTargets] WHERE [TenantId] = @t", ("@t", b.Id)));
        }
        finally
        {
            tenants.Remove(a);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        // Hedefi silinen "seçili firmalar" duyurusu kimseye açılmaz.
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"{Inbox}/{onlyA.Id}")).StatusCode);
    }

    [Fact]
    public async Task Platform_roles_tenant_users_and_anonymous_are_limited_and_platform_actions_are_audited()
    {
        Tenant tenant = await CreateTenantAsync();
        using HttpClient operations = await LoginPlatformAsync(PlatformRole.Operations);
        using HttpClient support = await LoginPlatformAsync(PlatformRole.Support);
        using HttpClient finance = await LoginPlatformAsync(PlatformRole.Finance);
        using HttpClient admin = await LoginAdministratorAsync(tenant);
        using HttpClient anonymous = factory.CreateBrowserClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Platform)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Inbox)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Inbox}/banner")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Platform)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(Platform, Request(tenant))).StatusCode);

        PlatformSystemAnnouncementDto draft = await CreateAsync(operations, Request(tenant));
        foreach (HttpClient readOnly in new[] { support, finance })
        {
            Assert.Equal(HttpStatusCode.OK, (await readOnly.GetAsync(Platform)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsJsonAsync(Platform, Request(tenant))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsJsonAsync(
                $"{Platform}/{draft.Id}/publish", new SystemAnnouncementVersionRequest(draft.Version))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.DeleteAsync($"{Platform}/{draft.Id}?version=1")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PutAsJsonAsync(
                $"{Platform}/{draft.Id}", Request(tenant) with { Version = draft.Version })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsJsonAsync(
                $"{Platform}/{draft.Id}/withdraw", new SystemAnnouncementVersionRequest(draft.Version))).StatusCode);
        }

        PlatformSystemAnnouncementDto published = await OkAsync(await operations.PostAsJsonAsync(
            $"{Platform}/{draft.Id}/publish", new SystemAnnouncementVersionRequest(draft.Version)));
        PlatformSystemAnnouncementDto updated = await OkAsync(await operations.PutAsJsonAsync(
            $"{Platform}/{draft.Id}", Request(tenant) with { Title = "Yeni", Version = published.Version }));
        await OkAsync(await operations.PostAsJsonAsync($"{Platform}/{draft.Id}/withdraw", new SystemAnnouncementVersionRequest(updated.Version)));
        PlatformSystemAnnouncementDto removed = await CreateAsync(operations, Request(tenant));
        Assert.Equal(HttpStatusCode.NoContent, (await operations.DeleteAsync($"{Platform}/{removed.Id}?version={removed.Version}")).StatusCode);

        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string first = draft.Id.ToString();
        string second = removed.Id.ToString();
        List<string> actions = await db.PlatformAuditLog.AsNoTracking()
            .Where(e => e.Details!.Contains(first) || e.Details!.Contains(second))
            .OrderBy(e => e.OccurredAt)
            .Select(e => e.Action)
            .ToListAsync();
        Assert.Equal(
            [
                PlatformAuditActions.SystemAnnouncementCreated, PlatformAuditActions.SystemAnnouncementPublished,
                PlatformAuditActions.SystemAnnouncementUpdated, PlatformAuditActions.SystemAnnouncementWithdrawn,
                PlatformAuditActions.SystemAnnouncementCreated, PlatformAuditActions.SystemAnnouncementDeleted,
            ],
            actions);
    }

    [Fact]
    public async Task Support_session_reads_without_writing_a_row()
    {
        Tenant tenant = await CreateTenantAsync();
        using HttpClient operations = await LoginPlatformAsync(PlatformRole.Operations);
        using HttpClient support = await LoginPlatformAsync(PlatformRole.Support);
        PlatformSystemAnnouncementDto published = await PublishAsync(operations, Request(tenant));
        Assert.Equal(HttpStatusCode.Created, (await support.PostAsJsonAsync(
            $"/api/platform/tenants/{tenant.Id}/support-access", new GrantSupportAccessRequest("Duyuru sınaması", 15))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(tenant.Id))).StatusCode);

        Assert.Contains(published.Id, await BannerAsync(support));
        Assert.Equal(HttpStatusCode.NoContent, (await support.PostAsync($"{Inbox}/{published.Id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await support.PostAsync($"{Inbox}/{published.Id}/dismiss", null)).StatusCode);

        HttpStatusCode readAll = (await support.PostAsync($"{Inbox}/read-all", null)).StatusCode;
        Assert.True(readAll is HttpStatusCode.NoContent or HttpStatusCode.Forbidden, readAll.ToString());

        Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [core].[SystemAnnouncementReads]"));
    }

    private static SaveSystemAnnouncementRequest Request(params Tenant[] targets) => new(
        "Duyuru", "Metin", SystemAnnouncementKindDto.Info, SystemAnnouncementTargetKindDto.Selected, null, [.. targets.Select(t => t.Id)],
        SystemAnnouncementAudienceDto.AllUsers, null, null, ShowBanner: true, IsDismissible: true, SendEmail: false);

    private async Task SetMembershipStatusAsync(Guid tenantId, Guid userId, MembershipStatus status)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Memberships.Where(m => m.TenantId == tenantId && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, status)));
    }

    private async Task<Tenant> CreateTenantAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        tenants.Add(tenant);
        return tenant;
    }

    private async Task<PlatformSystemAnnouncementDto> CreateAsync(HttpClient platform, SaveSystemAnnouncementRequest request)
    {
        HttpResponseMessage response = await platform.PostAsJsonAsync(Platform, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        PlatformSystemAnnouncementDto created = (await response.Content.ReadFromJsonAsync<PlatformSystemAnnouncementDto>())!;
        announcements.Add(created.Id);
        return created;
    }

    private async Task<PlatformSystemAnnouncementDto> PublishAsync(HttpClient platform, SaveSystemAnnouncementRequest request)
    {
        PlatformSystemAnnouncementDto draft = await CreateAsync(platform, request);
        return await OkAsync(await platform.PostAsJsonAsync($"{Platform}/{draft.Id}/publish", new SystemAnnouncementVersionRequest(draft.Version)));
    }

    private static async Task<PlatformSystemAnnouncementDto> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PlatformSystemAnnouncementDto>())!;
    }

    private static async Task AssertFieldsAsync(HttpResponseMessage response, params string[] fields)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, body);
        using JsonDocument document = JsonDocument.Parse(body);
        List<string> actual = [.. document.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(fields.Distinct().Order(StringComparer.Ordinal), actual);
    }

    private static async Task<SystemAnnouncementPageResponse> ListAsync(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<SystemAnnouncementPageResponse>($"{Inbox}{query}{(query.Length == 0 ? "?" : "&")}pageSize=100"))!;

    /// <summary>Paylaşılan veritabanında başka bir şeyin "bütün firmalar" duyurusu olabilir; yalnız testin yazdıkları.</summary>
    private IEnumerable<SystemAnnouncementListItemDto> Mine(SystemAnnouncementPageResponse page) => page.Items.Where(i => announcements.Contains(i.Id));

    private static async Task<List<Guid>> BannerAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<List<SystemAnnouncementBannerDto>>($"{Inbox}/banner"))!.Select(b => b.Id)];

    private async Task<List<QueuedEmail>> EmailsAsync(Guid announcementId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string reference = $"core.system-announcement:{announcementId:N}";
        return await db.EmailMessages.AsNoTracking().Where(e => e.Reference == reference).ToListAsync();
    }

    private async Task<HttpClient> LoginPlatformAsync(PlatformRole role)
    {
        ModulixUser user = await factory.CreateUserAsync();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            UserManager<ModulixUser> users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
            ModulixUser stored = (await users.FindByIdAsync(user.Id.ToString()))!;
            stored.IsPlatformAdministrator = true;
            stored.PlatformRoles = role;
            Assert.True((await users.UpdateAsync(stored)).Succeeded);
        }

        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAdministratorAsync(Tenant tenant)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
