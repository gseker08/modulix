using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Email;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Email;

namespace Modulix.IntegrationTests;

/// <summary>
/// Gelen posta hedefi "crm.lead" (ADR-0067): IMAP okuyucusu sahtedir. Yeni ileti müşteri adayı açar (kayıt boru hattı, denetim kaydı, sorumlu üye sahip),
/// aynı e-postalı açık aday varken ikinci ileti aday açmaz, CRM lisansı kapalıyken kontrol noktası ilerlemez, tenant izolasyonu, hedef listesi.
/// </summary>
[Collection("EmailDispatch")]
public sealed class InboundMailLeadTargetTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Own = "firsat@musteri.example";

    // Sunucu sınıf başına bir kez kurulur (SharedHost); okuyucu bu yüzden sınıf düzeyindedir. Senaryolar her testte yeni üretilen IMAP sunucu adıyla ayrışır.
    private static readonly FakeReader SharedReader = new();

    private readonly FakeReader reader = SharedReader;

    private WebApplicationFactory<Program> Host => factory.SharedHost(
        "inbound-mail-lead-target", b => b.ConfigureTestServices(services => services.AddSingleton<IImapReader>(SharedReader)));

    private sealed record Box(Guid TenantId, Guid MailboxId, string Host, Guid MembershipId);

    [Fact]
    public async Task New_message_opens_a_lead_through_the_pipeline_owned_by_the_responsible_member()
    {
        Box box = await NewBoxAsync();
        reader.Script(box.Host, validity: 7).Add(1, Mail("l-1", "ali.veli@firma.example", "Teklif isteği", "Ali Veli"));

        await RunAsync(box.TenantId);

        Assert.Equal(1, await CountAsync(box.TenantId, "crm.Leads"));
        using IServiceScope scope = factory.OpenScope(box.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal("Teklif isteği", await Scalar(db, "Subject"));
        Assert.Equal("Ali", await Scalar(db, "FirstName"));
        Assert.Equal("Veli", await Scalar(db, "LastName"));
        Assert.Equal("ali.veli@firma.example", await Scalar(db, "Email"));
        Assert.Equal("Email", await Scalar(db, "Source"));
        Assert.Equal("New", await Scalar(db, "Status"));
        // Aday, kutunun sorumlu üyesine atanır.
        Guid responsibleUserId = await db.Memberships.IgnoreQueryFilters().Where(m => m.Id == box.MembershipId).Select(m => m.UserId).SingleAsync();
        Assert.Equal(responsibleUserId.ToString(), await Scalar(db, "OwnerId"), ignoreCase: true);
        Assert.NotEmpty(await db.AuditLog.Where(a => a.EntityKey == "crm.lead").ToListAsync());
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(1, row.ProcessedCount);
        Assert.Equal(1, row.LastUid);
    }

    [Fact]
    public async Task Second_message_from_the_same_sender_with_an_open_lead_opens_no_lead_and_counts_as_skipped()
    {
        Box box = await NewBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Add(1, Mail("s-1", "ayse@firma.example", "İlk", "Ayşe"));
        script.Add(2, Mail("s-2", "AYSE@firma.example", "İkinci", "Ayşe"));
        script.Add(3, Mail("s-1", "baska@firma.example", "Aynı kimlik", "Başka"));

        await RunAsync(box.TenantId);

        Assert.Equal(1, await CountAsync(box.TenantId, "crm.Leads"));
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(3, row.LastUid);
        Assert.Equal(1, row.ProcessedCount);
        Assert.Equal(2, row.SkippedCount);
    }

    [Fact]
    public async Task Closed_crm_license_keeps_the_checkpoint()
    {
        Box box = await NewBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Add(1, Mail("c-1", "can@firma.example", "Lisanssız", "Can"));
        await factory.SetModuleAsync(box.TenantId, "crm", enabled: false);
        await RunAsync(box.TenantId);
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(0, row.LastUid);
        Assert.Equal("TargetUnavailable", row.LastErrorKind);
        Assert.Equal(0, script.Calls);

        await factory.SetModuleAsync(box.TenantId, "crm", enabled: true);
        await RunAsync(box.TenantId);
        Assert.Equal(1, await CountAsync(box.TenantId, "crm.Leads"));
    }

    [Fact]
    public async Task Tenant_isolation_a_mailbox_opens_leads_only_in_its_own_tenant()
    {
        Box a = await NewBoxAsync();
        Box b = await NewBoxAsync();
        reader.Script(a.Host, validity: 7).Add(1, Mail("i-1", "ortak@firma.example", "Yalnız A", "Ortak"));
        reader.Script(b.Host, validity: 7);
        await RunAsync(a.TenantId);
        await RunAsync(b.TenantId);
        Assert.Equal(1, await CountAsync(a.TenantId, "crm.Leads"));
        Assert.Equal(0, await CountAsync(b.TenantId, "crm.Leads"));
    }

    [Fact]
    public async Task Targets_list_contains_crm_lead_only_while_crm_is_licensed_and_a_mailbox_cannot_target_it_otherwise()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        Guid membershipId = await factory.GetMembershipIdAsync(admin.Id, tenant.Id);
        HttpClient client = Host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(admin.Email!, ModulixApiFactory.Password));
        Assert.True(login.IsSuccessStatusCode);

        var open = (await client.GetFromJsonAsync<List<InboundMailboxTargetDto>>("/api/email/mailboxes/targets"))!;
        Assert.Contains(open, t => t.Key == "crm.lead");
        Assert.Contains(open, t => t.Key == "support.ticket");

        await factory.SetModuleAsync(tenant.Id, "crm", enabled: false);
        var closed = (await client.GetFromJsonAsync<List<InboundMailboxTargetDto>>("/api/email/mailboxes/targets"))!;
        Assert.DoesNotContain(closed, t => t.Key == "crm.lead");
        HttpResponseMessage rejected = await client.PostAsJsonAsync("/api/email/mailboxes",
            new SaveInboundMailboxRequest("Aday", "aday@musteri.example", "imap.musteri.example", 993, "Ssl", "kullanici", "gizli", "crm.lead", null, membershipId, 0));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    // ---------- yardımcılar ----------

    private static async Task<string?> Scalar(ModulixDbContext db, string column) =>
        await db.Database.SqlQueryRaw<string>($"SELECT TOP 1 CAST([{column}] AS nvarchar(450)) AS [Value] FROM crm.Leads").SingleOrDefaultAsync();

    private async Task RunAsync(Guid tenantId)
    {
        ModuleJobRun run = await Host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(InboundMailJob.JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private async Task<Box> NewBoxAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        Guid membershipId = await factory.GetMembershipIdAsync(user.Id, tenant.Id);
        string imapHost = $"imap-{Guid.NewGuid():N}.musteri.example";
        using IServiceScope scope = factory.OpenScope(tenant.Id);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        SmtpPasswordProtector protector = scope.ServiceProvider.GetRequiredService<SmtpPasswordProtector>();
        InboundMailbox row = new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Adaylar",
            Address = Own,
            ImapHost = imapHost,
            ImapPort = 993,
            Security = InboundMailboxSecurity.Ssl,
            UserName = "kullanici",
            PasswordProtected = protector.ProtectImap("gizli"),
            TargetKey = "crm.lead",
            ResponsibleMembershipId = membershipId,
            State = InboundMailboxState.Active,
            TestOk = true,
            UidValidity = 7,
            LastUid = 0,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.InboundMailboxes.Add(row);
        await db.SaveChangesAsync();
        return new Box(tenant.Id, row.Id, imapHost, membershipId);
    }

    private async Task<InboundMailbox> ReadAsync(Box box)
    {
        using IServiceScope scope = factory.OpenScope(box.TenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().InboundMailboxes.AsNoTracking().SingleAsync(m => m.Id == box.MailboxId);
    }

    private async Task<int> CountAsync(Guid tenantId, string table)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS [Value] FROM {table}").SingleAsync();
    }

    private static InboundMailItem Mail(string id, string from, string subject, string name) =>
        new(id, from, name, Own, subject, "Merhaba, fiyat bilgisi rica ederim.", null, [], DateTimeOffset.UtcNow, null, null, false, false);

    private sealed class FakeScript(long validity)
    {
        private readonly List<ImapFetchedMessage> messages = [];
        private int calls;

        public long Validity { get; } = validity;

        public ImapFailureKind? Failure { get; set; }

        public int Calls => Volatile.Read(ref calls);

        public void Add(long uid, InboundMailItem item) => messages.Add(new ImapFetchedMessage(uid, item));

        public ImapFetchResult Fetch(long? knownValidity, long? lastUid)
        {
            Interlocked.Increment(ref calls);
            if (Failure is { } kind)
            {
                throw new ImapProbeException("sahte hata", kind);
            }

            long next = messages.Count == 0 ? 1 : messages.Max(m => m.Uid) + 1;
            return lastUid is null || knownValidity != Validity
                ? new ImapFetchResult(Validity, next, true, [])
                : new ImapFetchResult(Validity, next, false, [.. messages.Where(m => m.Uid > lastUid).OrderBy(m => m.Uid)]);
        }
    }

    private sealed class FakeReader : IImapReader
    {
        private readonly ConcurrentDictionary<string, FakeScript> scripts = new();

        public FakeScript Script(string imapHost, long validity) => scripts.GetOrAdd(imapHost, _ => new FakeScript(validity));

        public Task<ImapFetchResult> FetchAsync(
            ImapConnection connection, string mailboxAddress, long? knownUidValidity, long? lastUid, int maxMessages, CancellationToken cancellationToken) =>
            Task.FromResult(scripts[connection.Host].Fetch(knownUidValidity, lastUid));
    }
}
