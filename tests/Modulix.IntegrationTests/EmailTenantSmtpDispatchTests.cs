using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Notifications;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0067 dilim d2a-2: firmanın kendi SMTP sunucusuyla gönderim yolu (dispatcher). Sahte taşıyıcı kullanılır; ağ ve SQL dışında Mailpit gerekmez.
/// </summary>
// Aynı kuyruğu işleyen başka sınıflarla (EmailAdminTests, EmailTests, QuoteDeliveryTests) aynı koleksiyonda olmalı; yoksa paralel koşuda satır çalarlar.
[Collection("EmailDispatch")]
public sealed class EmailTenantSmtpDispatchTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Password = "p4ss-w0rd-GIZLI";

    private sealed record Firm(Guid TenantId, string AdminEmail);

    [Fact]
    public async Task Enabled_tenant_row_gets_decrypted_connection_and_others_do_not()
    {
        Firm a = await CreateFirmAsync(enabled: true);
        Firm b = await CreateFirmAsync(enabled: false);
        Guid aRow = await SeedAsync(a.TenantId);
        Guid bRow = await SeedAsync(b.TenantId);
        Guid platformRow = await SeedAsync(null);

        FakeTransport transport = new();
        await DispatchAsync(transport);

        OutgoingEmail aMail = Assert.Single(transport.Sent, m => m.Id == aRow);
        Assert.NotNull(aMail.Smtp);
        Assert.Equal(("smtp.firma-a.example", 587, Password, "noreply@firma-a.example"), (aMail.Smtp.Host, aMail.Smtp.Port, aMail.Smtp.Password, aMail.Smtp.FromAddress));
        Assert.Null(Assert.Single(transport.Sent, m => m.Id == bRow).Smtp);
        Assert.Null(Assert.Single(transport.Sent, m => m.Id == platformRow).Smtp);
    }

    [Fact]
    public async Task Rows_left_in_the_same_batch_after_the_server_trips_never_fall_back_to_the_platform_server()
    {
        Firm a = await CreateFirmAsync(enabled: true);
        Guid first = await SeedAsync(a.TenantId);
        Guid second = await SeedAsync(a.TenantId);
        Guid third = await SeedAsync(a.TenantId);
        FakeTransport transport = new() { Behavior = m => m.Smtp is not null ? new TenantSmtpFailureException("kimlik", authentication: true) : null };

        // Kimlik hatası ilk satırda sunucuyu hatalı yapar; aynı partideki öbür satırlar platform sunucusuyla gönderilmemelidir.
        await DispatchAsync(transport);

        Assert.Equal(TenantSmtpState.Error, (await ReadSettingsAsync(a.TenantId)).SmtpState);
        Assert.DoesNotContain(transport.Sent, m => m.Id == first || m.Id == second || m.Id == third);
        foreach (Guid row in new[] { first, second, third })
        {
            (_, int attempts, string status) = await ReadRowAsync(row);
            Assert.Equal(("Pending", 0), (status, attempts));
        }
    }

    [Fact]
    public async Task Server_failures_keep_the_row_pending_and_alert_exactly_once_at_the_threshold()
    {
        Firm a = await CreateFirmAsync(enabled: true);
        Guid row = await SeedAsync(a.TenantId);
        FakeTransport transport = new() { Behavior = m => m.Smtp is not null ? new TenantSmtpFailureException("bağlanılamadı", authentication: false) : null };

        for (int i = 1; i <= 3; i++)
        {
            await DispatchAsync(transport);
            (_, int attempts, string status) = await ReadRowAsync(row);
            Assert.Equal(("Pending", 0), (status, attempts));
            Assert.Equal(i, (await ReadSettingsAsync(a.TenantId)).SmtpConsecutiveFailures);
            await MakeDueAsync(row);
        }

        TenantEmailSettings settings = await ReadSettingsAsync(a.TenantId);
        Assert.Equal(TenantSmtpState.Error, settings.SmtpState);
        Assert.NotNull(settings.SmtpAlertedAt);
        QueuedEmail alert = Assert.Single(await AlertsAsync(a.TenantId));
        Assert.Null(alert.TenantId);
        Assert.Equal(a.AdminEmail, alert.ToAddress);

        // Error durumunda firma satırı talep edilmez; platform satırı ve başka firma gönderilir; ikinci uyarı yok.
        Firm other = await CreateFirmAsync(enabled: false);
        Guid platformRow = await SeedAsync(null);
        Guid otherRow = await SeedAsync(other.TenantId);
        FakeTransport second = new();
        await DispatchAsync(second);
        Assert.DoesNotContain(second.Sent, m => m.Id == row);
        Assert.Contains(second.Sent, m => m.Id == platformRow);
        Assert.Contains(second.Sent, m => m.Id == otherRow);
        (_, int finalAttempts, string finalStatus) = await ReadRowAsync(row);
        Assert.Equal(("Pending", 0), (finalStatus, finalAttempts));
        Assert.Single(await AlertsAsync(a.TenantId));
    }

    [Fact]
    public async Task Authentication_failure_trips_on_the_first_failure()
    {
        Firm a = await CreateFirmAsync(enabled: true);
        Guid row = await SeedAsync(a.TenantId);
        FakeTransport transport = new() { Behavior = m => m.Smtp is not null ? new TenantSmtpFailureException("kimlik", authentication: true) : null };

        await DispatchAsync(transport);

        Assert.Equal(TenantSmtpState.Error, (await ReadSettingsAsync(a.TenantId)).SmtpState);
        Assert.Equal("Pending", (await ReadRowAsync(row)).Status);
        Assert.Single(await AlertsAsync(a.TenantId));
    }

    [Fact]
    public async Task Success_resets_the_failure_counter()
    {
        Firm a = await CreateFirmAsync(enabled: true);
        Guid row = await SeedAsync(a.TenantId);
        FakeTransport failing = new() { Behavior = m => m.Smtp is not null ? new TenantSmtpFailureException("x", authentication: false) : null };
        await DispatchAsync(failing);
        Assert.Equal(1, (await ReadSettingsAsync(a.TenantId)).SmtpConsecutiveFailures);
        await MakeDueAsync(row);

        await DispatchAsync(new FakeTransport());

        Assert.Equal(0, (await ReadSettingsAsync(a.TenantId)).SmtpConsecutiveFailures);
        Assert.Equal("Sent", (await ReadRowAsync(row)).Status);
    }

    [Fact]
    public async Task Recipient_rejection_fails_the_row_without_touching_the_counter()
    {
        Firm a = await CreateFirmAsync(enabled: true);
        Guid row = await SeedAsync(a.TenantId);
        FakeTransport transport = new() { Behavior = m => m.Smtp is not null ? new PermanentEmailFailureException("550 alıcı yok") : null };

        await DispatchAsync(transport);

        Assert.Equal("Failed", (await ReadRowAsync(row)).Status);
        TenantEmailSettings settings = await ReadSettingsAsync(a.TenantId);
        Assert.Equal((0, TenantSmtpState.None), (settings.SmtpConsecutiveFailures, settings.SmtpState));
    }

    [Fact]
    public void Connection_to_string_never_contains_the_password()
    {
        TenantSmtpConnection connection = new("smtp.x.example", 587, TenantSmtpSecurity.StartTls, "a@x.example", "kullanici", Password);
        Assert.DoesNotContain(Password, connection.ToString());
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    public async Task Safe_connector_refuses_loopback_and_metadata_without_connecting(string host)
    {
        await Assert.ThrowsAsync<IOException>(() => SafeSocketConnector.ConnectAsync(host, 587, allowPrivateNetworks: false, TimeSpan.FromSeconds(2), CancellationToken.None));
    }

    // ---------- yardımcılar ----------

    private async Task<Firm> CreateFirmAsync(bool enabled)
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        if (enabled)
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.TenantEmailSettings.Add(new TenantEmailSettings
            {
                TenantId = tenant.Id,
                UpdatedAt = DateTimeOffset.UtcNow,
                SmtpEnabled = true,
                SmtpHost = "smtp.firma-a.example",
                SmtpPort = 587,
                SmtpSecurity = TenantSmtpSecurity.StartTls,
                SmtpFromAddress = "noreply@firma-a.example",
                SmtpUserName = "kullanici",
                SmtpPasswordProtected = scope.ServiceProvider.GetRequiredService<SmtpPasswordProtector>().Protect(Password),
                SmtpTestOk = true,
            });
            await db.SaveChangesAsync();
        }
        else
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.TenantEmailSettings.Add(new TenantEmailSettings { TenantId = tenant.Id, UpdatedAt = DateTimeOffset.UtcNow, FromName = "Firma B" });
            await db.SaveChangesAsync();
        }

        return new Firm(tenant.Id, admin.Email!);
    }

    private async Task<Guid> SeedAsync(Guid? tenantId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        QueuedEmail mail = new(new EmailMessage($"alici-{Guid.NewGuid():N}@test.modulix", "Konu", "<p>x</p>"), tenantId, DateTimeOffset.UtcNow.AddMinutes(-1));
        db.EmailMessages.Add(mail);
        await db.SaveChangesAsync();
        return mail.Id;
    }

    private async Task DispatchAsync(FakeTransport transport)
    {
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton<IEmailTransport>(transport)));
        for (int i = 0; i < 50; i++)
        {
            using IServiceScope scope = host.Services.CreateScope();
            if (await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().DispatchPendingAsync(CancellationToken.None) == 0)
            {
                break;
            }
        }
    }

    private async Task MakeDueAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        DateTimeOffset past = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.EmailMessages.Where(e => e.Id == id).ExecuteUpdateAsync(set => set.SetProperty(e => e.NextAttemptAt, past));
    }

    private async Task<(Guid Id, int Attempts, string Status)> ReadRowAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        QueuedEmail mail = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking().SingleAsync(e => e.Id == id);
        return (mail.Id, mail.AttemptCount, mail.Status.ToString());
    }

    private async Task<TenantEmailSettings> ReadSettingsAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().TenantEmailSettings.AsNoTracking().SingleAsync(s => s.TenantId == tenantId);
    }

    private async Task<List<QueuedEmail>> AlertsAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        string reference = $"core.email-smtp-error:{tenantId:N}";
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
            .Where(e => e.Reference == reference && e.TenantId == null).ToListAsync();
    }

    private sealed class FakeTransport : IEmailTransport
    {
        public ConcurrentQueue<OutgoingEmail> Sent { get; } = new();

        public Func<OutgoingEmail, Exception?>? Behavior { get; init; }

        public Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
        {
            if (Behavior?.Invoke(email) is { } failure)
            {
                throw failure;
            }

            Sent.Enqueue(email);
            return Task.CompletedTask;
        }
    }
}
