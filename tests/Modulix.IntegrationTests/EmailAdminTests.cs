using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Email;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Email;
using Modulix.Shared.Records;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0067 dilim d1a: firma e-posta yönetimi (/api/email). Ayar, liste, özet, yeniden deneme, doğrulama, tenant izolasyonu
/// (kuyruk ve ayar tabloları RLS dışıdır), yetki ve gövdenin hiçbir yanıtta olmaması. Mailpit gerekmez.
/// </summary>
[Collection("EmailDispatch")]
public sealed class EmailAdminTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/email";
    private const string BodyMarker = "GOVDE-ISARETI-5521";
    private const string RawError = "PermanentEmailFailureException: SMTP sunucusu e-postayı reddetti (550): mx.ic-ag.example 10.0.0.5 " + "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, HttpClient Client);

    // ---------- (a) mutlu yol ----------

    [Fact]
    public async Task Settings_are_saved_read_updated_and_cleared()
    {
        Setup s = await SetUpAsync();
        EmailSettingsDto empty = await ReadAsync<EmailSettingsDto>(await s.Client.GetAsync($"{Api}/settings"), HttpStatusCode.OK);
        Assert.Null(empty.FromName);
        Assert.Equal(0, empty.Version);

        EmailSettingsDto saved = await ReadAsync<EmailSettingsDto>(
            await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("Acme Ltd.", "destek@acme.example", 0)), HttpStatusCode.OK);
        Assert.Equal(("Acme Ltd.", "destek@acme.example"), (saved.FromName, saved.ReplyTo));
        Assert.NotEqual(0, saved.Version);
        Assert.Equal("Acme Ltd.", (await ReadAsync<EmailSettingsDto>(await s.Client.GetAsync($"{Api}/settings"), HttpStatusCode.OK)).FromName);

        EmailSettingsDto cleared = await ReadAsync<EmailSettingsDto>(
            await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("  ", "", saved.Version)), HttpStatusCode.OK);
        Assert.Null(cleared.FromName);
        Assert.Null(cleared.ReplyTo);

        // Eski sürümle yazmak 409 verir.
        Assert.Equal(HttpStatusCode.Conflict,
            (await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("X", null, saved.Version))).StatusCode);
    }

    [Fact]
    public async Task List_and_summary_show_own_rows_without_body_and_filter_and_sort()
    {
        Setup s = await SetUpAsync();
        Guid pending = await SeedAsync(s.TenantId, "p");
        Guid failed = await SeedAsync(s.TenantId, "f", failed: true, error: RawError);
        Guid sent = await SeedAsync(s.TenantId, "s", sent: true);

        string json = await (await s.Client.GetAsync($"{Api}/messages?pageSize=100")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("htmlBody", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("textBody", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(BodyMarker, json);

        PagedResult<EmailMessageDto> all = await ReadAsync<PagedResult<EmailMessageDto>>(await s.Client.GetAsync($"{Api}/messages?pageSize=100"), HttpStatusCode.OK);
        Assert.Equal(3, all.TotalCount);
        EmailMessageDto failedRow = Assert.Single(all.Items, i => i.Id == failed);
        // Ham hata (sunucu adı, iç adres, özel durum adı) firmaya dönmez; yalnızca genel kategori ve SMTP kodu döner.
        Assert.Equal("Alıcı sunucusu iletiyi reddetti (550)", failedRow.LastError);
        Assert.DoesNotContain("mx.ic-ag.example", json + await (await s.Client.GetAsync($"{Api}/messages?pageSize=100")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("PermanentEmailFailureException", failedRow.LastError);
        Assert.True(failedRow.CanRetry);
        Assert.False(Assert.Single(all.Items, i => i.Id == sent).CanRetry);

        var failedOnly = await ReadAsync<PagedResult<EmailMessageDto>>(await s.Client.GetAsync($"{Api}/messages?view=failed"), HttpStatusCode.OK);
        Assert.Equal(failed, Assert.Single(failedOnly.Items).Id);
        var pendingOnly = await ReadAsync<PagedResult<EmailMessageDto>>(await s.Client.GetAsync($"{Api}/messages?view=pending"), HttpStatusCode.OK);
        Assert.Equal(pending, Assert.Single(pendingOnly.Items).Id);
        var searched = await ReadAsync<PagedResult<EmailMessageDto>>(await s.Client.GetAsync($"{Api}/messages?search=-s-"), HttpStatusCode.OK);
        Assert.Equal(sent, Assert.Single(searched.Items).Id);
        var byAttempts = await ReadAsync<PagedResult<EmailMessageDto>>(await s.Client.GetAsync($"{Api}/messages?sort=-attempts&pageSize=1&page=1"), HttpStatusCode.OK);
        Assert.Equal(3, byAttempts.TotalCount);
        Assert.Single(byAttempts.Items);

        EmailSummaryDto summary = await ReadAsync<EmailSummaryDto>(await s.Client.GetAsync($"{Api}/summary"), HttpStatusCode.OK);
        Assert.Equal(new EmailSummaryDto(1, 1, 1), summary);
    }

    [Fact]
    public async Task Retry_moves_a_failed_message_back_to_pending()
    {
        Setup s = await SetUpAsync();
        Guid failed = await SeedAsync(s.TenantId, "r", failed: true);

        EmailMessageDto result = await ReadAsync<EmailMessageDto>(await s.Client.PostAsync($"{Api}/messages/{failed}/retry", null), HttpStatusCode.OK);
        Assert.Equal("Pending", result.Status);
        Assert.Equal(1, result.ManualRetryCount);
        Assert.Equal(0, result.AttemptCount);

        QueuedEmail row = await LoadAsync(failed);
        Assert.Equal(EmailStatus.Pending, row.Status);
        Assert.Equal(1, row.ManualRetryCount);
        Assert.Equal(0, row.AttemptCount);
    }

    // ---------- (b) doğrulama ----------

    [Theory]
    [InlineData("a@b.com\r\nBcc: x@y.com")]
    [InlineData("Ad <a@b.com>")]
    [InlineData("a@b.com, c@d.com")]
    [InlineData("a@b.com\nx")]
    public async Task Invalid_reply_to_is_rejected_with_a_field_error(string replyTo)
    {
        Setup s = await SetUpAsync();
        await AssertFieldErrorAsync(await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("Acme", replyTo, 0)), "replyTo");
    }

    [Fact]
    public async Task Too_long_reply_to_is_rejected()
    {
        Setup s = await SetUpAsync();
        string longAddress = new string('a', 320) + "@b.com";
        await AssertFieldErrorAsync(await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest(null, longAddress, 0)), "replyTo");
    }

    [Theory]
    [InlineData("Acme\r\nBcc: x@y.com")]
    [InlineData("Acme\nLtd")]
    public async Task From_name_with_line_break_is_rejected(string fromName)
    {
        Setup s = await SetUpAsync();
        await AssertFieldErrorAsync(await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest(fromName, null, 0)), "fromName");
    }

    [Fact]
    public async Task From_name_longer_than_200_is_rejected_and_exactly_200_is_accepted()
    {
        Setup s = await SetUpAsync();
        await AssertFieldErrorAsync(await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest(new string('a', 201), null, 0)), "fromName");
        Assert.Equal(HttpStatusCode.OK, (await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest(new string('a', 200), null, 0))).StatusCode);
    }

    [Fact]
    public async Task Retry_of_a_sent_message_and_after_three_manual_retries_is_a_conflict_and_unknown_id_is_404()
    {
        Setup s = await SetUpAsync();
        Guid sent = await SeedAsync(s.TenantId, "x", sent: true);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsync($"{Api}/messages/{sent}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Client.PostAsync($"{Api}/messages/{Guid.NewGuid()}/retry", null)).StatusCode);

        Guid failed = await SeedAsync(s.TenantId, "y", failed: true);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsync($"{Api}/messages/{failed}/retry", null)).StatusCode);
            await MarkFailedAsync(failed);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await s.Client.PostAsync($"{Api}/messages/{failed}/retry", null)).StatusCode);
        Assert.Equal(3, (await LoadAsync(failed)).ManualRetryCount);
    }

    // ---------- (c) tenant izolasyonu ----------

    [Fact]
    public async Task Another_tenants_rows_settings_and_platform_rows_are_invisible()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        Guid ownA = await SeedAsync(a.TenantId, "a");
        Guid rowB = await SeedAsync(b.TenantId, "b", failed: true);
        Guid platformRow = await SeedAsync(null, "plat", failed: true);
        await b.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("B Firması", "b@b.example", 0));

        var listA = await ReadAsync<PagedResult<EmailMessageDto>>(await a.Client.GetAsync($"{Api}/messages?pageSize=100"), HttpStatusCode.OK);
        Assert.Equal(ownA, Assert.Single(listA.Items).Id);
        Assert.DoesNotContain(listA.Items, i => i.Id == rowB || i.Id == platformRow);
        Assert.Equal(new EmailSummaryDto(0, 1, 0), await ReadAsync<EmailSummaryDto>(await a.Client.GetAsync($"{Api}/summary"), HttpStatusCode.OK));

        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.PostAsync($"{Api}/messages/{rowB}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.PostAsync($"{Api}/messages/{platformRow}/retry", null)).StatusCode);
        Assert.Equal(EmailStatus.Failed, (await LoadAsync(rowB)).Status);
        Assert.Equal(EmailStatus.Failed, (await LoadAsync(platformRow)).Status);

        EmailSettingsDto settingsA = await ReadAsync<EmailSettingsDto>(await a.Client.GetAsync($"{Api}/settings"), HttpStatusCode.OK);
        Assert.Null(settingsA.FromName);
        Assert.Null(settingsA.ReplyTo);
    }

    // ---------- (d) yetki ----------

    [Fact]
    public async Task Read_and_manage_permissions_are_separate()
    {
        Setup s = await SetUpAsync();
        Guid failed = await SeedAsync(s.TenantId, "z", failed: true);
        HttpClient none = (await AddMemberAsync(s.TenantId, [])).Client;
        HttpClient reader = (await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ReadEmail])).Client;
        HttpClient manager = (await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ManageEmail])).Client;

        foreach (string path in new[] { "settings", "messages", "summary" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Api}/{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Api}/{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"{Api}/{path}")).StatusCode);
        }

        SaveEmailSettingsRequest body = new("Acme", null, 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.PutAsJsonAsync($"{Api}/settings", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Api}/settings", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Api}/messages/{failed}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync($"{Api}/settings", body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsync($"{Api}/messages/{failed}/retry", null)).StatusCode);
    }

    // ---------- (e) dispatcher ----------

    [Fact]
    public async Task Tenant_export_includes_email_settings_and_tenant_delete_removes_them()
    {
        Setup s = await SetUpAsync();
        Setup other = await SetUpAsync();
        await ReadAsync<EmailSettingsDto>(
            await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("Acme Ltd.", "destek@acme.example", 0)), HttpStatusCode.OK);
        await ReadAsync<EmailSettingsDto>(
            await other.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("Diger Ltd.", null, 0)), HttpStatusCode.OK);
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            Modulix.Infrastructure.Tenancy.ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Tenancy.ITenantDataTransfer>();
            var export = await transfer.ExportAsync(s.TenantId, directory, CancellationToken.None);
            Assert.Contains(export.Tables, t => t is { Schema: "platform", Table: "TenantEmailSettings", Rows: 1 });
            string json = await File.ReadAllTextAsync(Path.Combine(directory, "platform.TenantEmailSettings.json"));
            Assert.Contains("Acme Ltd.", json);
            Assert.DoesNotContain("Diger Ltd.", json);
            Assert.DoesNotContain("SmtpPasswordProtected", json);
            Assert.Contains("SmtpHost", json);

            await transfer.DeleteAsync(s.TenantId, CancellationToken.None);
            using IServiceScope check = factory.Services.CreateScope();
            ModulixDbContext db = check.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.False(await db.TenantEmailSettings.AsNoTracking().AnyAsync(x => x.TenantId == s.TenantId));
            Assert.True(await db.TenantEmailSettings.AsNoTracking().AnyAsync(x => x.TenantId == other.TenantId));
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
    public async Task Dispatcher_applies_the_tenant_identity_but_never_to_platform_rows()
    {
        Setup s = await SetUpAsync();
        await s.Client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("Acme Ltd.", "destek@acme.example", 0));
        Guid tenantRow = await SeedAsync(s.TenantId, "d1");
        Guid platformRow = await SeedAsync(null, "d2");

        CapturingTransport transport = new();
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton<IEmailTransport>(transport)));
        for (int i = 0; i < 50; i++)
        {
            using IServiceScope scope = host.Services.CreateScope();
            if (await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().DispatchPendingAsync(CancellationToken.None) == 0)
            {
                break;
            }
        }

        OutgoingEmail tenantMail = Assert.Single(transport.Sent, m => m.Id == tenantRow);
        Assert.Equal(("Acme Ltd.", "destek@acme.example"), (tenantMail.FromName, tenantMail.ReplyTo));
        OutgoingEmail platformMail = Assert.Single(transport.Sent, m => m.Id == platformRow);
        Assert.Null(platformMail.FromName);
        Assert.Null(platformMail.ReplyTo);
    }

    private sealed class CapturingTransport : IEmailTransport
    {
        public ConcurrentQueue<OutgoingEmail> Sent { get; } = new();

        public Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
        {
            Sent.Enqueue(email);
            return Task.CompletedTask;
        }
    }

    // ---------- yardımcılar ----------

    private async Task<Guid> SeedAsync(Guid? tenantId, string tag, bool failed = false, bool sent = false, string? error = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        QueuedEmail mail = new(new EmailMessage($"{tag}-{Guid.NewGuid():N}@test.modulix", $"Konu-{tag}-s", $"<p>{BodyMarker}</p>") { TextBody = BodyMarker, Reference = $"admin-test:{tag}" }, tenantId, now);
        if (sent)
        {
            mail.MarkSent(now);
        }
        else if (failed)
        {
            mail.MarkAttemptFailed(error ?? "hata", permanent: true, now, 3);
        }

        db.EmailMessages.Add(mail);
        await db.SaveChangesAsync();
        return mail.Id;
    }

    // ---------- yetki: destek erişimi ve salt okunur oturum yazamaz ----------

    [Fact]
    public async Task Support_membership_cannot_save_settings_or_retry()
    {
        Setup s = await SetUpAsync();
        Guid failed = await SeedAsync(s.TenantId, "f", failed: true, error: RawError);
        (ModulixUser user, HttpClient client) = await AddMemberAsync(s.TenantId, [CoreModule.Permissions.ReadEmail, CoreModule.Permissions.ManageEmail]);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.UserId == user.Id && m.TenantId == s.TenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync($"{Api}/settings", new SaveEmailSettingsRequest("Destek", null, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Api}/messages/{failed}/retry", null)).StatusCode);
        Assert.Equal(EmailStatus.Failed, (await LoadAsync(failed)).Status);
    }

    [Fact]
    public async Task Read_only_session_cannot_save_settings_or_retry()
    {
        // Salt okunur bağlam yalnızca kişisel erişim anahtarıyla oluşur ve anahtar /api/email'e girmez; kural servis düzeyinde sınanır.
        Setup s = await SetUpAsync();
        Guid failed = await SeedAsync(s.TenantId, "f", failed: true);

        using IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current =
            new Modulix.Core.Contracts.Tenancy.TenantContext(s.TenantId, s.Admin.Id, Guid.NewGuid()) { ReadOnly = true };
        ITenantEmailAdministration admin = scope.ServiceProvider.GetRequiredService<ITenantEmailAdministration>();

        await Assert.ThrowsAsync<EmailAdminForbiddenException>(() => admin.SaveSettingsAsync("X", null, 0, CancellationToken.None));
        await Assert.ThrowsAsync<EmailAdminForbiddenException>(() => admin.RetryAsync(failed, CancellationToken.None));
        Assert.Equal(EmailStatus.Failed, (await LoadAsync(failed)).Status);
    }

    private async Task MarkFailedAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.EmailMessages.Where(e => e.Id == id).ExecuteUpdateAsync(set => set.SetProperty(e => e.Status, EmailStatus.Failed));
    }

    private async Task<QueuedEmail> LoadAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().SingleAsync(e => e.Id == id);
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
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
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
