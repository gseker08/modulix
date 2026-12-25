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
using Modulix.Shared.Auth;
using Modulix.Shared.Email;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0067 d2a-3: firmaya özel SMTP yönetimi (/api/email/smtp). Taşıyıcı sahtedir (ağ yok): kaydet, sına, etkinleştir, parolanın
/// hiçbir yanıtta ve denetim kaydında olmaması, hız sınırı, tenant izolasyonu ve yetki.
/// </summary>
[Collection("EmailDispatch")]
public sealed class EmailSmtpAdminTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/email/smtp";
    private const string Secret = "GIZLI-PAROLA-7731";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, HttpClient Client);

    // Sunucu sınıf başına bir kez kurulur (SharedHost); sahte gönderici bu yüzden sınıf düzeyindedir ve her testin başında boşaltılır.
    private static readonly FakeSender SharedSender = new();

    private readonly FakeSender sender = SharedSender.Reset();

    private WebApplicationFactory<Program> Host => factory.SharedHost(
        "email-smtp-admin",
        b =>
        {
            b.UseSetting("Email:FromAddress", PlatformFrom);
            b.ConfigureTestServices(services => services.AddSingleton<ITenantSmtpSender>(SharedSender));
        });

    private const string PlatformFrom = "platform@modulix-platform.example";

    private static SaveSmtpRequest Save(string host = "smtp.musteri.example", string? password = Secret, long version = 0, int port = 587, string from = "gonderen@musteri.example", bool clear = false) =>
        new(host, port, "StartTls", from, "kullanici", password, clear, version);

    private static TestSmtpRequest Test(string host = "smtp.musteri.example", string? password = Secret, string from = "gonderen@musteri.example", bool clear = false) =>
        new(host, 587, "StartTls", from, "kullanici", password, clear);

    [Fact]
    public async Task Save_test_enable_flow_reaches_enabled_and_ok_without_leaking_the_password()
    {
        Setup s = await SetUpAsync();
        HttpResponseMessage saveResponse = await s.Client.PutAsJsonAsync(Api, Save());
        string saveText = await saveResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);
        SmtpSettingsDto saved = (await saveResponse.Content.ReadFromJsonAsync<SmtpSettingsDto>())!;
        Assert.True(saved.HasPassword);
        Assert.False(saved.Enabled);
        Assert.True(saved.NeedsTest);
        Assert.Equal("None", saved.State);

        HttpResponseMessage testResponse = await s.Client.PostAsJsonAsync($"{Api}/test", Test(password: null));
        string testText = await testResponse.Content.ReadAsStringAsync();
        SmtpTestResultDto result = await ReadAsync<SmtpTestResultDto>(testResponse, HttpStatusCode.OK);
        Assert.True(result.Ok);
        Assert.True(result.SavedMatches);
        Assert.Equal(s.Admin.Email, result.SentTo);
        // Boş parola: kayıtlı parola çözülüp bağlantıda kullanılır.
        Assert.Equal(Secret, Assert.Single(sender.Sent, c => c.To == s.Admin.Email).Password);

        SmtpSettingsDto afterTest = await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.True(afterTest.TestOk);
        Assert.False(afterTest.NeedsTest);

        HttpResponseMessage enableResponse = await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(afterTest.Version));
        string enableText = await enableResponse.Content.ReadAsStringAsync();
        SmtpSettingsDto enabled = await ReadAsync<SmtpSettingsDto>(enableResponse, HttpStatusCode.OK);
        Assert.True(enabled.Enabled);
        Assert.Equal("Ok", enabled.State);

        string getText = await (await s.Client.GetAsync(Api)).Content.ReadAsStringAsync();
        SmtpSettingsDto read = await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.True(read.Enabled);
        Assert.Equal("Ok", read.State);
        Assert.All(new[] { saveText, testText, enableText, getText }, t => Assert.DoesNotContain(Secret, t));

        // Disable: bekleyen ileti ayrımı dispatcher'dadır; burada yalnızca durum.
        SmtpSettingsDto disabled = await ReadAsync<SmtpSettingsDto>(await s.Client.PostAsJsonAsync($"{Api}/disable", new VersionRequest(read.Version)), HttpStatusCode.OK);
        Assert.False(disabled.Enabled);
        Assert.Equal("None", disabled.State);
    }

    [Fact]
    public async Task Password_is_encrypted_at_rest_and_absent_from_audit_and_empty_password_keeps_it_and_clear_removes_it()
    {
        Setup s = await SetUpAsync();
        SmtpSettingsDto first = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save()), HttpStatusCode.OK);

        TenantEmailSettings row = await LoadRowAsync(s.TenantId);
        Assert.NotNull(row.SmtpPasswordProtected);
        Assert.DoesNotContain(Secret, row.SmtpPasswordProtected);
        string protectedBefore = row.SmtpPasswordProtected!;

        // Boş parola mevcut parolayı korur (bilgi aynı: sınama sıfırlanmaz).
        SmtpSettingsDto kept = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save(password: "", version: first.Version)), HttpStatusCode.OK);
        Assert.True(kept.HasPassword);
        Assert.Equal(protectedBefore, (await LoadRowAsync(s.TenantId)).SmtpPasswordProtected);

        SmtpSettingsDto cleared = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save(password: null, version: kept.Version, clear: true)), HttpStatusCode.OK);
        Assert.False(cleared.HasPassword);
        Assert.Null((await LoadRowAsync(s.TenantId)).SmtpPasswordProtected);

        using IServiceScope scope = TenantScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var audit = await db.AuditLog.Where(a => a.EntityKey == "core.email-smtp").ToListAsync();
        Assert.NotEmpty(audit);
        Assert.All(audit, a =>
        {
            Assert.DoesNotContain(Secret, a.Changes);
            Assert.DoesNotContain(protectedBefore, a.Changes);
        });
        Assert.Contains(audit, a => a.Changes.Contains("smtpPasswordChanged"));
    }

    [Fact]
    public async Task Testing_without_saving_leaves_the_row_untouched_and_reports_saved_matches_false()
    {
        Setup s = await SetUpAsync();
        SmtpSettingsDto saved = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save()), HttpStatusCode.OK);

        SmtpTestResultDto result = await ReadAsync<SmtpTestResultDto>(await s.Client.PostAsJsonAsync($"{Api}/test", Test(host: "smtp.baska.example")), HttpStatusCode.OK);
        Assert.True(result.Ok);
        Assert.False(result.SavedMatches);

        SmtpSettingsDto after = await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.Equal(saved.Version, after.Version);
        Assert.Null(after.TestedAt);
        Assert.False(after.TestOk);

        // Aynı bilgi ama farklı parola da kayda işlenmez.
        SmtpTestResultDto otherPassword = await ReadAsync<SmtpTestResultDto>(await s.Client.PostAsJsonAsync($"{Api}/test", Test(password: "baska-parola")), HttpStatusCode.OK);
        Assert.False(otherPassword.SavedMatches);
    }

    [Fact]
    public async Task Failed_test_is_reported_with_a_masked_error_and_recorded_when_it_matches_the_saved_row()
    {
        Setup s = await SetUpAsync();
        await s.Client.PutAsJsonAsync(Api, Save(host: "fail.musteri.example"));

        HttpResponseMessage response = await s.Client.PostAsJsonAsync($"{Api}/test", Test(host: "fail.musteri.example"));
        string text = await response.Content.ReadAsStringAsync();
        SmtpTestResultDto result = await ReadAsync<SmtpTestResultDto>(response, HttpStatusCode.OK);
        Assert.False(result.Ok);
        Assert.True(result.SavedMatches);
        Assert.Null(result.SentTo);
        // Firmaya yalnız sınıflandırılmış ileti döner; ham sunucu iletisi (adres, parola) dönmez.
        Assert.Equal("Sunucu kullanıcı adını ya da parolayı kabul etmedi.", result.Error);
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain("10.9.8.7", text);

        SmtpSettingsDto after = await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.NotNull(after.TestedAt);
        Assert.False(after.TestOk);
        Assert.True(after.NeedsTest);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(after.Version))).StatusCode);
    }

    [Fact]
    public async Task Test_mail_goes_only_to_the_callers_own_account_address()
    {
        Setup s = await SetUpAsync();
        (ModulixUser other, HttpClient otherClient) = await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ManageEmail]);

        await s.Client.PostAsJsonAsync($"{Api}/test", Test());
        await otherClient.PostAsJsonAsync($"{Api}/test", Test());

        Assert.Single(sender.Sent, c => c.To == s.Admin.Email);
        Assert.Single(sender.Sent, c => c.To == other.Email);
    }

    [Theory]
    [InlineData("localhost", 587, "gonderen@musteri.example", "host")]
    [InlineData("10.0.0.5", 587, "gonderen@musteri.example", "host")]
    [InlineData("smtp.musteri.example", 26, "gonderen@musteri.example", "port")]
    [InlineData("smtp.musteri.example", 587, "gecersiz", "fromAddress")]
    [InlineData("smtp.musteri.example", 587, "bilgi@modulix-platform.example", "fromAddress")]
    public async Task Invalid_input_is_rejected_with_a_field_error_on_save_and_test(string host, int port, string from, string field)
    {
        Setup s = await SetUpAsync();
        await AssertFieldErrorAsync(await s.Client.PutAsJsonAsync(Api, Save(host: host, port: port, from: from)), field);
        await AssertFieldErrorAsync(await s.Client.PostAsJsonAsync($"{Api}/test", new TestSmtpRequest(host, port, "StartTls", from, null, null, false)), field);
        Assert.DoesNotContain(sender.Sent, c => c.To == s.Admin.Email);
        Assert.Equal(0, (await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK)).Version);
    }

    [Fact]
    public async Task Enable_without_a_matching_successful_test_is_a_conflict_and_changing_details_disables_and_needs_a_new_test()
    {
        Setup s = await SetUpAsync();
        SmtpSettingsDto saved = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save()), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(saved.Version))).StatusCode);

        await s.Client.PostAsJsonAsync($"{Api}/test", Test());
        SmtpSettingsDto tested = await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK);
        SmtpSettingsDto enabled = await ReadAsync<SmtpSettingsDto>(await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(tested.Version)), HttpStatusCode.OK);
        Assert.True(enabled.Enabled);

        // Sunucu adı değişti: etkinlik kapanır, sınama sıfırlanır.
        SmtpSettingsDto changed = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save(host: "smtp.yeni.example", password: "", version: enabled.Version)), HttpStatusCode.OK);
        Assert.False(changed.Enabled);
        Assert.False(changed.TestOk);
        Assert.True(changed.NeedsTest);
        Assert.Equal("None", changed.State);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(changed.Version))).StatusCode);

        // Parola değişimi de aynı etkiyi yapar; Save etkin durumu kendiliğinden açmaz.
        await s.Client.PostAsJsonAsync($"{Api}/test", Test(host: "smtp.yeni.example", password: null));
        SmtpSettingsDto retested = await ReadAsync<SmtpSettingsDto>(await s.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.False(retested.NeedsTest);
        SmtpSettingsDto reEnabled = await ReadAsync<SmtpSettingsDto>(await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(retested.Version)), HttpStatusCode.OK);
        SmtpSettingsDto passwordChanged = await ReadAsync<SmtpSettingsDto>(
            await s.Client.PutAsJsonAsync(Api, Save(host: "smtp.yeni.example", password: "yeni-parola", version: reEnabled.Version)), HttpStatusCode.OK);
        Assert.False(passwordChanged.Enabled);
        Assert.True(passwordChanged.NeedsTest);
    }

    [Fact]
    public async Task Stale_version_is_a_conflict_on_save_enable_and_disable()
    {
        Setup s = await SetUpAsync();
        SmtpSettingsDto saved = await ReadAsync<SmtpSettingsDto>(await s.Client.PutAsJsonAsync(Api, Save()), HttpStatusCode.OK);
        await s.Client.PostAsJsonAsync($"{Api}/test", Test());

        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PutAsJsonAsync(Api, Save(version: 0))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(saved.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsJsonAsync($"{Api}/disable", new VersionRequest(saved.Version))).StatusCode);
    }

    [Fact]
    public async Task Fourth_test_within_a_minute_is_rate_limited_with_429_and_sends_nothing()
    {
        Setup s = await SetUpAsync();
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsJsonAsync($"{Api}/test", Test())).StatusCode);
        }

        int before = sender.Sent.Count(c => c.To == s.Admin.Email);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await s.Client.PostAsJsonAsync($"{Api}/test", Test())).StatusCode);
        Assert.Equal(before, sender.Sent.Count(c => c.To == s.Admin.Email));

        // Başka firmanın sayacı etkilenmez.
        Setup other = await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, (await other.Client.PostAsJsonAsync($"{Api}/test", Test())).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_or_change_the_smtp_settings()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        SmtpSettingsDto savedA = await ReadAsync<SmtpSettingsDto>(await a.Client.PutAsJsonAsync(Api, Save()), HttpStatusCode.OK);

        SmtpSettingsDto seenByB = await ReadAsync<SmtpSettingsDto>(await b.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.Null(seenByB.Host);
        Assert.False(seenByB.HasPassword);

        SmtpSettingsDto savedB = await ReadAsync<SmtpSettingsDto>(await b.Client.PutAsJsonAsync(Api, Save(host: "smtp.b-firma.example", password: "b-parola")), HttpStatusCode.OK);
        Assert.Equal("smtp.b-firma.example", savedB.Host);
        SmtpSettingsDto afterA = await ReadAsync<SmtpSettingsDto>(await a.Client.GetAsync(Api), HttpStatusCode.OK);
        Assert.Equal(("smtp.musteri.example", savedA.Version), (afterA.Host, afterA.Version));
        Assert.Equal(HttpStatusCode.Conflict, (await b.Client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(savedB.Version))).StatusCode);
    }

    [Fact]
    public async Task Read_and_manage_permissions_are_separate_for_smtp()
    {
        Setup s = await SetUpAsync();
        HttpClient none = (await AddMemberAsync(s.TenantId, [])).Client;
        HttpClient reader = (await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ReadEmail])).Client;
        HttpClient manager = (await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ManageEmail])).Client;

        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Api)).StatusCode);
        foreach (HttpClient client in new[] { none, reader })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Api, Save())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/test", Test())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(0))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/disable", new VersionRequest(0))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync(Api, Save())).StatusCode);
        Assert.DoesNotContain(sender.Sent, c => c.Host == "smtp.musteri.example" && c.To != s.Admin.Email);
    }

    [Fact]
    public async Task Support_membership_cannot_write_smtp_settings()
    {
        Setup s = await SetUpAsync();
        (ModulixUser user, HttpClient client) = await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ReadEmail, CoreModule.Permissions.ManageEmail]);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == user.Id && m.TenantId == s.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Api, Save())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/test", Test())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/enable", new VersionRequest(0))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{Api}/disable", new VersionRequest(0))).StatusCode);
        Assert.DoesNotContain(sender.Sent, c => c.To == user.Email);
    }

    // ---------- yardımcılar ----------

    private sealed record SentMail(string To, string Host, string? Password);

    private sealed class FakeSender : ITenantSmtpSender
    {
        public ConcurrentQueue<SentMail> Sent { get; } = new();

        public FakeSender Reset()
        {
            Sent.Clear();
            return this;
        }

        public Task SendAsync(OutgoingEmail email, TenantSmtpConnection smtp, CancellationToken cancellationToken)
        {
            if (smtp.Host.StartsWith("fail.", StringComparison.Ordinal))
            {
                throw new TenantSmtpFailureException($"Kimlik reddedildi: 10.9.8.7 {smtp.Password}", authentication: true);
            }

            Sent.Enqueue(new SentMail(email.ToAddress, smtp.Host, smtp.Password));
            return Task.CompletedTask;
        }
    }

    private async Task<TenantEmailSettings> LoadRowAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().TenantEmailSettings.AsNoTracking().SingleAsync(x => x.TenantId == tenantId);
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
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, admin, await LoginAsync(admin));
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
