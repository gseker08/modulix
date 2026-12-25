using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Email;

namespace Modulix.IntegrationTests;

/// <summary>
/// Gelen posta kutusu yönetimi (/api/email/mailboxes): IMAP sınaması sahtedir (ağ yok). Ekle, sına, etkinleştir; doğrulama; tenant
/// izolasyonu; yetki; parolanın yanıt, denetim, veritabanı ve dışa aktarımda düz yazı olmaması; sınama hız sınırı.
/// </summary>
[Collection("EmailDispatch")]
public sealed class InboundMailboxAdminTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/email/mailboxes";
    private const string Secret = "IMAP-GIZLI-4417";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, Guid MembershipId, HttpClient Client);

    // Sunucu sınıf başına bir kez kurulur (SharedHost); sahte sınayıcı bu yüzden sınıf düzeyindedir ve her testin başında boşaltılır.
    private static readonly FakeProbe SharedProbe = new();

    private readonly FakeProbe probe = SharedProbe.Reset();

    private WebApplicationFactory<Program> Host => factory.SharedHost(
        "inbound-mailbox-admin", b => b.ConfigureTestServices(services => services.AddSingleton<IImapProbe>(SharedProbe)));

    private static SaveInboundMailboxRequest Save(
        Guid responsible, string address = "destek@musteri.example", string host = "imap.musteri.example", int port = 993,
        string? password = Secret, long version = 0, string name = "Destek", string security = "Ssl") =>
        new(name, address, host, port, security, "kullanici", password, "support.ticket", null, responsible, version);

    [Fact]
    public async Task Create_test_enable_flow_reaches_active_without_leaking_the_password()
    {
        Setup s = await SetUpAsync();
        HttpResponseMessage createResponse = await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId));
        string createText = await createResponse.Content.ReadAsStringAsync();
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(createResponse, HttpStatusCode.Created);
        Assert.True(created.HasPassword);
        Assert.Equal("Draft", created.State);
        Assert.True(created.NeedsTest);

        HttpResponseMessage testResponse = await s.Client.PostAsync($"{Api}/{created.Id}/test", null);
        string testText = await testResponse.Content.ReadAsStringAsync();
        Assert.True((await ReadAsync<InboundMailboxTestResultDto>(testResponse, HttpStatusCode.OK)).Ok);
        Assert.Equal(Secret, Assert.Single(probe.Probed).Password);

        InboundMailboxDto tested = await ReadAsync<InboundMailboxDto>(await s.Client.GetAsync($"{Api}/{created.Id}"), HttpStatusCode.OK);
        Assert.True(tested.TestOk);
        Assert.False(tested.NeedsTest);

        HttpResponseMessage enableResponse = await s.Client.PostAsJsonAsync($"{Api}/{created.Id}/enable", new VersionRequest(tested.Version));
        string enableText = await enableResponse.Content.ReadAsStringAsync();
        InboundMailboxDto enabled = await ReadAsync<InboundMailboxDto>(enableResponse, HttpStatusCode.OK);
        Assert.Equal("Active", enabled.State);

        string listText = await (await s.Client.GetAsync(Api)).Content.ReadAsStringAsync();
        Assert.Contains(created.Id.ToString(), listText);
        Assert.All(new[] { createText, testText, enableText, listText }, t => Assert.DoesNotContain(Secret, t));

        InboundMailboxDto disabled = await ReadAsync<InboundMailboxDto>(
            await s.Client.PostAsJsonAsync($"{Api}/{created.Id}/disable", new VersionRequest(enabled.Version)), HttpStatusCode.OK);
        Assert.Equal("Disabled", disabled.State);

        Assert.Equal(HttpStatusCode.NoContent, (await s.Client.DeleteAsync($"{Api}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Client.GetAsync($"{Api}/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Targets_list_contains_the_licensed_support_target_and_unknown_target_is_rejected()
    {
        Setup s = await SetUpAsync();
        HttpResponseMessage response = await s.Client.GetAsync($"{Api}/targets");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains((await response.Content.ReadFromJsonAsync<List<InboundMailboxTargetDto>>())!, t => t.Key == "support.ticket");

        HttpResponseMessage unknown = await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId) with { TargetKey = "yok.hedef" });
        await AssertFieldErrorAsync(unknown, "targetKey");
    }

    [Fact]
    public async Task Targets_list_is_in_the_users_language()
    {
        Setup s = await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, (await s.Client.PutAsJsonAsync("/api/account/language", new UpdateLanguageRequest("en"))).StatusCode);

        var targets = (await s.Client.GetFromJsonAsync<List<InboundMailboxTargetDto>>($"{Api}/targets"))!;

        Assert.Equal("Support ticket", targets.Single(t => t.Key == "support.ticket").Label);
    }

    [Fact]
    public async Task Password_is_encrypted_at_rest_and_absent_from_audit_and_export()
    {
        Setup s = await SetUpAsync();
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId)), HttpStatusCode.Created);

        using (IServiceScope scope = TenantScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            InboundMailbox row = await db.InboundMailboxes.AsNoTracking().SingleAsync(m => m.Id == created.Id);
            Assert.False(string.IsNullOrEmpty(row.PasswordProtected));
            Assert.DoesNotContain(Secret, row.PasswordProtected);
            var audit = await db.AuditLog.Where(a => a.EntityKey == "core.inbound-mailbox").ToListAsync();
            Assert.NotEmpty(audit);
            Assert.All(audit, a =>
            {
                Assert.DoesNotContain(Secret, a.Changes);
                Assert.DoesNotContain(row.PasswordProtected, a.Changes);
            });
            Assert.Contains(audit, a => a.Changes.Contains("passwordChanged"));
        }

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>().ExportAsync(s.TenantId, directory, CancellationToken.None);
            string json = await File.ReadAllTextAsync(Path.Combine(directory, "core.InboundMailboxes.json"));
            Assert.Contains("destek@musteri.example", json);
            Assert.DoesNotContain("PasswordProtected", json);
            Assert.DoesNotContain(Secret, json);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Validation_rejects_bad_port_private_host_and_missing_password_and_sixth_mailbox()
    {
        Setup s = await SetUpAsync();
        await AssertFieldErrorAsync(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, port: 25)), "imapPort");
        await AssertFieldErrorAsync(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, host: "192.168.1.10")), "imapHost");
        await AssertFieldErrorAsync(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, host: "localhost")), "imapHost");
        await AssertFieldErrorAsync(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, password: null)), "password");
        await AssertFieldErrorAsync(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, security: "Yok")), "security");

        for (int i = 0; i < 5; i++)
        {
            await ReadAsync<InboundMailboxDto>(
                await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, address: $"kutu{i}@musteri.example", name: $"Kutu {i}")), HttpStatusCode.Created);
            if (i == 0)
            {
                // Aynı adres ve sunucu ikinci kez tanımlanamaz.
                Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, address: "kutu0@musteri.example"))).StatusCode);
            }
        }

        HttpResponseMessage sixth = await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, address: "kutu5@musteri.example"));
        Assert.Equal(HttpStatusCode.BadRequest, sixth.StatusCode);
    }

    [Fact]
    public async Task Enabling_without_a_successful_test_is_409_and_failed_test_does_not_enable()
    {
        Setup s = await SetUpAsync();
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId)), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/{created.Id}/enable", new VersionRequest(created.Version))).StatusCode);

        InboundMailboxDto failing = await ReadAsync<InboundMailboxDto>(
            await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId, address: "hatali@musteri.example", host: "fail.musteri.example")), HttpStatusCode.Created);
        HttpResponseMessage testResponse = await s.Client.PostAsync($"{Api}/{failing.Id}/test", null);
        string testText = await testResponse.Content.ReadAsStringAsync();
        InboundMailboxTestResultDto result = await ReadAsync<InboundMailboxTestResultDto>(testResponse, HttpStatusCode.OK);
        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
        // Ham sunucu iletisi (iç adres, parola) firmaya gitmez.
        Assert.DoesNotContain("10.9.8.7", testText);
        Assert.DoesNotContain(Secret, testText);
        InboundMailboxDto after = await ReadAsync<InboundMailboxDto>(await s.Client.GetAsync($"{Api}/{failing.Id}"), HttpStatusCode.OK);
        Assert.False(after.TestOk);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/{failing.Id}/enable", new VersionRequest(after.Version))).StatusCode);
    }

    [Fact]
    public async Task Changing_connection_details_disables_an_active_mailbox_and_invalidates_the_test()
    {
        Setup s = await SetUpAsync();
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId)), HttpStatusCode.Created);
        await s.Client.PostAsync($"{Api}/{created.Id}/test", null);
        InboundMailboxDto tested = await ReadAsync<InboundMailboxDto>(await s.Client.GetAsync($"{Api}/{created.Id}"), HttpStatusCode.OK);
        InboundMailboxDto active = await ReadAsync<InboundMailboxDto>(
            await s.Client.PostAsJsonAsync($"{Api}/{created.Id}/enable", new VersionRequest(tested.Version)), HttpStatusCode.OK);
        Assert.Equal("Active", active.State);

        // Bağlantıyı etkilemeyen değişiklik (ad): etkin kalır.
        InboundMailboxDto renamed = await ReadAsync<InboundMailboxDto>(
            await s.Client.PutAsJsonAsync($"{Api}/{created.Id}", Save(s.MembershipId, name: "Yeni ad", version: active.Version)), HttpStatusCode.OK);
        Assert.Equal("Active", renamed.State);
        Assert.True(renamed.TestOk);

        // Bağlantı bilgisi (sunucu) değişti: devre dışı ve sınama geçersiz.
        InboundMailboxDto changed = await ReadAsync<InboundMailboxDto>(
            await s.Client.PutAsJsonAsync($"{Api}/{created.Id}", Save(s.MembershipId, host: "imap2.musteri.example", name: "Yeni ad", version: renamed.Version)), HttpStatusCode.OK);
        Assert.Equal("Disabled", changed.State);
        Assert.False(changed.TestOk);
        Assert.True(changed.NeedsTest);

        // Eski sürümle güncelleme çakışır.
        Assert.Equal(HttpStatusCode.Conflict,
            (await s.Client.PutAsJsonAsync($"{Api}/{created.Id}", Save(s.MembershipId, version: active.Version))).StatusCode);

        // Yalnız parola değişimi de bağlantı bilgisi sayılır.
        await s.Client.PostAsync($"{Api}/{created.Id}/test", null);
        InboundMailboxDto retested = await ReadAsync<InboundMailboxDto>(await s.Client.GetAsync($"{Api}/{created.Id}"), HttpStatusCode.OK);
        Assert.True(retested.TestOk);
        InboundMailboxDto newPassword = await ReadAsync<InboundMailboxDto>(
            await s.Client.PutAsJsonAsync($"{Api}/{created.Id}", Save(s.MembershipId, host: "imap2.musteri.example", name: "Yeni ad", password: "baska-parola", version: retested.Version)),
            HttpStatusCode.OK);
        Assert.False(newPassword.TestOk);
    }

    [Fact]
    public async Task Responsible_must_be_an_active_member_of_the_same_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        // Başka tenant'ın üyeliği.
        await AssertFieldErrorAsync(await a.Client.PostAsJsonAsync(Api, Save(b.MembershipId)), "responsibleMembershipId");
        await AssertFieldErrorAsync(await a.Client.PostAsJsonAsync(Api, Save(Guid.NewGuid())), "responsibleMembershipId");

        // Pasif ve destek üyeliği.
        (ModulixUser user, _) = await AddMemberAsync(a.TenantId, []);
        Guid memberId = await factory.GetMembershipIdAsync(user.Id, a.TenantId);
        Assert.Equal(HttpStatusCode.Created, (await a.Client.PostAsJsonAsync(Api, Save(memberId))).StatusCode);
        foreach (MembershipStatus status in new[] { MembershipStatus.Support, MembershipStatus.Disabled })
        {
            await SetStatusAsync(memberId, status);
            await AssertFieldErrorAsync(await a.Client.PostAsJsonAsync(Api, Save(memberId, address: $"x-{status}@musteri.example")), "responsibleMembershipId");
        }
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_change_the_mailbox()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await a.Client.PostAsJsonAsync(Api, Save(a.MembershipId)), HttpStatusCode.Created);

        Assert.DoesNotContain(created.Id.ToString(), await (await b.Client.GetAsync(Api)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Api}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PutAsJsonAsync($"{Api}/{created.Id}", Save(b.MembershipId, version: created.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"{Api}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsync($"{Api}/{created.Id}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{Api}/{created.Id}/enable", new VersionRequest(created.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{Api}/{created.Id}/disable", new VersionRequest(created.Version))).StatusCode);
        Assert.Empty(probe.Probed);

        // Aynı adres ve sunucu başka firmada tanımlanabilir.
        Assert.Equal(HttpStatusCode.Created, (await b.Client.PostAsJsonAsync(Api, Save(b.MembershipId))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.Client.GetAsync($"{Api}/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Read_and_manage_permissions_are_separate()
    {
        Setup s = await SetUpAsync();
        HttpClient none = (await AddMemberAsync(s.TenantId, [])).Client;
        HttpClient reader = (await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ReadEmail])).Client;
        HttpClient manager = (await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ManageEmail])).Client;
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId)), HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Api}/targets")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Api}/{created.Id}")).StatusCode);
        foreach (HttpClient client in new[] { none, reader })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Api, Save(s.MembershipId, address: "z@musteri.example"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"{Api}/{created.Id}", Save(s.MembershipId, version: created.Version))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{Api}/{created.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Api}/{created.Id}/test", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/{created.Id}/enable", new VersionRequest(0))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/{created.Id}/disable", new VersionRequest(0))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(Api)).StatusCode);
        Assert.Empty(probe.Probed);
    }

    [Fact]
    public async Task Support_membership_cannot_write()
    {
        Setup s = await SetUpAsync();
        (ModulixUser user, HttpClient client) = await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ReadEmail, CoreModule.Permissions.ManageEmail]);
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId)), HttpStatusCode.Created);
        await SetStatusAsync(await factory.GetMembershipIdAsync(user.Id, s.TenantId), MembershipStatus.Support);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Api, Save(s.MembershipId, address: "z@musteri.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"{Api}/{created.Id}", Save(s.MembershipId, version: created.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{Api}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Api}/{created.Id}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/{created.Id}/enable", new VersionRequest(created.Version))).StatusCode);
        Assert.Empty(probe.Probed);
    }

    [Fact]
    public async Task Fourth_test_within_a_minute_is_rate_limited_with_429()
    {
        Setup s = await SetUpAsync();
        InboundMailboxDto created = await ReadAsync<InboundMailboxDto>(await s.Client.PostAsJsonAsync(Api, Save(s.MembershipId)), HttpStatusCode.Created);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsync($"{Api}/{created.Id}/test", null)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await s.Client.PostAsync($"{Api}/{created.Id}/test", null)).StatusCode);
        Assert.Equal(3, probe.Probed.Count);
    }

    // ---------- yardımcılar ----------

    private sealed record Probed(string Host, string Password);

    private sealed class FakeProbe : IImapProbe
    {
        public ConcurrentQueue<Probed> Probed { get; } = new();

        public FakeProbe Reset()
        {
            Probed.Clear();
            return this;
        }

        public Task ProbeAsync(ImapConnection connection, CancellationToken cancellationToken)
        {
            if (connection.Host.StartsWith("fail.", StringComparison.Ordinal))
            {
                throw new ImapProbeException($"Kimlik reddedildi: 10.9.8.7 {connection.Password}", ImapFailureKind.Authentication);
            }

            Probed.Enqueue(new Probed(connection.Host, connection.Password));
            return Task.CompletedTask;
        }
    }

    private async Task SetStatusAsync(Guid membershipId, MembershipStatus status)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Memberships.Where(m => m.Id == membershipId).ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, status));
    }

    private IServiceScope TenantScope(Guid tenantId)
    {
        IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current =
            new Modulix.Core.Contracts.Tenancy.TenantContext(tenantId, Guid.Empty, Guid.Empty);
        return scope;
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        Assert.Contains($"\"{field}\"", text);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, admin, await factory.GetMembershipIdAsync(admin.Id, tenant.Id), await LoginAsync(admin));
    }

    private async Task<(ModulixUser User, HttpClient Client)> AddMemberAsync(Guid tenantId, IReadOnlyCollection<string> permissions)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        if (permissions.Count > 0)
        {
            await factory.CreateRoleAsync(tenantId, permissions, user);
        }

        return (user, await LoginAsync(user));
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = Host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
