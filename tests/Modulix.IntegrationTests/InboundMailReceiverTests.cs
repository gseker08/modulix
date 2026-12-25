using System.Collections.Concurrent;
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
using Modulix.Modules.Support.Domain;

namespace Modulix.IntegrationTests;

/// <summary>
/// Gelen posta alıcı işi (ADR-0067): IMAP okuyucusu sahtedir (ağ yok), zamanlayıcı kapalıdır ve iş <see cref="ModuleJobRunner"/> ile çağrılır.
/// Yeni ileti talep açar, yanıt talebe eklenir, mükerrer ve otomatik ileti atlanır, ilk turda eski iletiler alınmaz, hata sayacı ve Hata durumu,
/// lisans, sorumlu üye ve tenant izolasyonu.
/// </summary>
[Collection("EmailDispatch")]
public sealed class InboundMailReceiverTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Own = "destek@musteri.example";

    // Sunucu sınıf başına bir kez kurulur (SharedHost); okuyucu bu yüzden sınıf düzeyindedir. Senaryolar her testte yeni üretilen IMAP sunucu adıyla ayrışır.
    private static readonly FakeReader SharedReader = new();

    private readonly FakeReader reader = SharedReader;

    private WebApplicationFactory<Program> Host => factory.SharedHost(
        "inbound-mail-receiver", b => b.ConfigureTestServices(services => services.AddSingleton<IImapReader>(SharedReader)));

    private sealed record Box(Guid TenantId, Guid MailboxId, string Host, Guid MembershipId);

    [Fact]
    public async Task First_round_skips_old_messages_then_new_message_opens_a_ticket()
    {
        Box box = await NewBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Add(1, Mail("eski-1", "eski@musteri.example", "Eski"));
        script.Add(2, Mail("eski-2", "eski2@musteri.example", "Eski 2"));

        await RunAsync(box.TenantId);
        InboundMailbox first = await ReadAsync(box);
        Assert.Equal(7, first.UidValidity);
        Assert.Equal(2, first.LastUid);
        Assert.Equal(0, await CountAsync(box.TenantId, "support.Tickets"));

        script.Add(3, Mail("yeni-3", "musteri@musteri.example", "Yazıcı çalışmıyor"));
        await RunAsync(box.TenantId);
        InboundMailbox second = await ReadAsync(box);
        Assert.Equal(1, await CountAsync(box.TenantId, "support.Tickets"));
        Assert.Equal(3, second.LastUid);
        Assert.Equal(1, second.ProcessedCount);
        Assert.Equal(0, second.ConsecutiveFailures);
        Assert.NotNull(second.LastSyncAt);
    }

    [Fact]
    public async Task The_mail_system_identity_stores_the_reporter_name_and_address()
    {
        Box box = await EstablishedBoxAsync();
        reader.Script(box.Host, validity: 7).Add(1, Mail("b-1", "basvuran@musteri.example", "Kargom gelmedi"));

        await RunAsync(box.TenantId);

        using IServiceScope scope = factory.OpenScope(box.TenantId);
        SupportTicket ticket = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<SupportTicket>().AsNoTracking().SingleAsync();
        Assert.Equal(("Müşteri", "basvuran@musteri.example"), (ticket.ReporterName, ticket.ReporterEmail));
    }

    [Fact]
    public async Task Reply_is_appended_to_the_existing_ticket_and_the_same_message_id_is_recorded_once()
    {
        Box box = await EstablishedBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Add(1, Mail("a-1", "musteri@musteri.example", "Sorun"));
        script.Add(2, Mail("a-1", "musteri@musteri.example", "Sorun"));
        await RunAsync(box.TenantId);
        Assert.Equal(1, await CountAsync(box.TenantId, "support.Tickets"));

        script.Add(3, Mail("a-3", "musteri@musteri.example", "Re: Sorun") with { InReplyTo = "a-1", References = ["a-1"] });
        await RunAsync(box.TenantId);
        Assert.Equal(1, await CountAsync(box.TenantId, "support.Tickets"));
        Assert.Equal(2, await CountAsync(box.TenantId, "support.Messages"));
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(3, row.LastUid);
        Assert.Equal(2, row.ProcessedCount);
    }

    [Fact]
    public async Task Automatic_reply_and_the_mailboxes_own_address_are_skipped()
    {
        Box box = await EstablishedBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Add(1, Mail("auto-1", "musteri@musteri.example", "Ofis dışında") with { AutoSubmitted = "auto-replied" });
        script.Add(2, Mail("own-2", Own, "Kendi iletim"));
        script.Add(3, Mail("bounce-3", "mailer-daemon@musteri.example", "Teslim edilemedi"));
        await RunAsync(box.TenantId);
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(0, await CountAsync(box.TenantId, "support.Tickets"));
        Assert.Equal(3, row.LastUid);
        Assert.Equal(3, row.SkippedCount);
        Assert.Equal(0, row.ProcessedCount);
    }

    [Fact]
    public async Task Uid_validity_change_rebuilds_the_checkpoint_without_reading_messages()
    {
        Box box = await EstablishedBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 99);
        script.Add(6, Mail("v-6", "musteri@musteri.example", "Eski doğrulama"));
        await RunAsync(box.TenantId);
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(99, row.UidValidity);
        Assert.Equal(6, row.LastUid);
        Assert.Equal(0, await CountAsync(box.TenantId, "support.Tickets"));
    }

    [Fact]
    public async Task Three_consecutive_failures_set_error_with_a_single_alert_and_success_resets_the_counter()
    {
        Box box = await EstablishedBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Failure = ImapFailureKind.Connect;
        await RunAsync(box.TenantId);
        await RunAsync(box.TenantId);
        InboundMailbox two = await ReadAsync(box);
        Assert.Equal(InboundMailboxState.Active, two.State);
        Assert.Equal(2, two.ConsecutiveFailures);
        Assert.Equal("Connect", two.LastErrorKind);

        script.Failure = null;
        await RunAsync(box.TenantId);
        InboundMailbox healed = await ReadAsync(box);
        Assert.Equal(0, healed.ConsecutiveFailures);
        Assert.Null(healed.LastErrorKind);

        script.Failure = ImapFailureKind.Connect;
        await RunAsync(box.TenantId);
        await RunAsync(box.TenantId);
        await RunAsync(box.TenantId);
        InboundMailbox error = await ReadAsync(box);
        Assert.Equal(InboundMailboxState.Error, error.State);
        Assert.NotNull(error.AlertedAt);

        int calls = script.Calls;
        await RunAsync(box.TenantId);
        Assert.Equal(calls, script.Calls);
        Assert.Equal(error.AlertedAt, (await ReadAsync(box)).AlertedAt);
    }

    [Fact]
    public async Task Authentication_failure_sets_error_immediately()
    {
        Box box = await EstablishedBoxAsync();
        reader.Script(box.Host, validity: 7).Failure = ImapFailureKind.Authentication;
        await RunAsync(box.TenantId);
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(InboundMailboxState.Error, row.State);
        Assert.Equal("Authentication", row.LastErrorKind);
        Assert.NotNull(row.AlertedAt);
    }

    [Fact]
    public async Task Closed_support_license_keeps_the_checkpoint_and_shows_a_warning()
    {
        Box box = await EstablishedBoxAsync();
        FakeScript script = reader.Script(box.Host, validity: 7);
        script.Add(1, Mail("l-1", "musteri@musteri.example", "Lisanssız"));
        await factory.SetModuleAsync(box.TenantId, "support", enabled: false);
        await RunAsync(box.TenantId);
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(0, row.LastUid);
        Assert.Equal("TargetUnavailable", row.LastErrorKind);
        Assert.Equal(InboundMailboxState.Active, row.State);
        Assert.Equal(0, script.Calls);

        await factory.SetModuleAsync(box.TenantId, "support", enabled: true);
        await RunAsync(box.TenantId);
        Assert.Equal(1, await CountAsync(box.TenantId, "support.Tickets"));
    }

    [Fact]
    public async Task Inactive_responsible_member_sets_error()
    {
        Box box = await EstablishedBoxAsync();
        using (IServiceScope scope = factory.OpenScope(box.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == box.MembershipId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MembershipStatus.Disabled));
        }

        await RunAsync(box.TenantId);
        InboundMailbox row = await ReadAsync(box);
        Assert.Equal(InboundMailboxState.Error, row.State);
        Assert.Equal("Responsible", row.LastErrorKind);
    }

    [Fact]
    public async Task Tenant_isolation_a_mailbox_opens_tickets_only_in_its_own_tenant()
    {
        Box a = await EstablishedBoxAsync();
        Box b = await EstablishedBoxAsync();
        reader.Script(a.Host, validity: 7).Add(1, Mail("iz-1", "musteri@musteri.example", "Yalnız A"));
        reader.Script(b.Host, validity: 7);

        await RunAsync(a.TenantId);
        await RunAsync(b.TenantId);
        Assert.Equal(1, await CountAsync(a.TenantId, "support.Tickets"));
        Assert.Equal(0, await CountAsync(b.TenantId, "support.Tickets"));
        using IServiceScope scopeB = factory.OpenScope(b.TenantId);
        Assert.DoesNotContain(
            await scopeB.ServiceProvider.GetRequiredService<ModulixDbContext>().InboundMailboxes.AsNoTracking().ToListAsync(), m => m.Id == a.MailboxId);
    }

    [Fact]
    public async Task Draft_and_disabled_mailboxes_are_not_polled()
    {
        Box draft = await NewBoxAsync(InboundMailboxState.Draft);
        Box disabled = await NewBoxAsync(InboundMailboxState.Disabled);
        FakeScript draftScript = reader.Script(draft.Host, validity: 7);
        FakeScript disabledScript = reader.Script(disabled.Host, validity: 7);
        await RunAsync(draft.TenantId);
        await RunAsync(disabled.TenantId);
        Assert.Equal(0, draftScript.Calls);
        Assert.Equal(0, disabledScript.Calls);
    }

    // ---------- yardımcılar ----------

    private async Task RunAsync(Guid tenantId)
    {
        ModuleJobRun run = await Host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(InboundMailJob.JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private async Task<Box> EstablishedBoxAsync()
    {
        Box box = await NewBoxAsync();
        // Kontrol noktası kurulmuş kutu: ilk tur davranışı ayrı sınanır.
        using IServiceScope scope = factory.OpenScope(box.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.InboundMailboxes.Where(m => m.Id == box.MailboxId).ExecuteUpdateAsync(s => s.SetProperty(m => m.UidValidity, 7L).SetProperty(m => m.LastUid, 0L));
        return box;
    }

    private async Task<Box> NewBoxAsync(InboundMailboxState state = InboundMailboxState.Active)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);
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
            Name = "Destek",
            Address = Own,
            ImapHost = imapHost,
            ImapPort = 993,
            Security = InboundMailboxSecurity.Ssl,
            UserName = "kullanici",
            PasswordProtected = protector.ProtectImap("gizli"),
            TargetKey = "support.ticket",
            ResponsibleMembershipId = membershipId,
            State = state,
            TestOk = true,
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

    private static InboundMailItem Mail(string id, string from, string subject) =>
        new(id, from, "Müşteri", Own, subject, "Merhaba, yardım rica ederim.", null, [], DateTimeOffset.UtcNow, null, null, false, false);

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
