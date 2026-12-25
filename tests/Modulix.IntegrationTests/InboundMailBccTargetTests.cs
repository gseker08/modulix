using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Email;
using Modulix.Core.Platform;
using Modulix.Core.Settings;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Gelen posta hedefi "crm.email-bcc": BCC adresine gelen ileti sahibinin firma/kişi kayıtlarına bağlanır. IMAP okuyucusu sahtedir.
/// Mutlu yol, geçersiz jeton, gönderen uyuşmazlığı, mükerrer, ayar kapalı, tenant izolasyonu, kapsam dışı kayıt.
/// </summary>
[Collection("EmailDispatch")]
public sealed class InboundMailBccTargetTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Box = "eposta@kutu.example";

    // Sunucu sınıf başına bir kez kurulur (SharedHost); okuyucu bu yüzden sınıf düzeyindedir. Senaryolar her testte yeni üretilen IMAP sunucu adıyla ayrışır.
    private static readonly BccReader SharedReader = new();

    private readonly BccReader reader = SharedReader;

    private WebApplicationFactory<Program> Host => factory.SharedHost(
        "inbound-mail-bcc-target", b => b.ConfigureTestServices(services => services.AddSingleton<IImapReader>(SharedReader)));

    private sealed record Env(Guid TenantId, Guid MailboxId, string ImapHost, ModulixUser Owner, string Token, Scope Scope);

    [Fact]
    public async Task Mail_from_the_owner_links_to_matching_company_and_contact_by_exact_address()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        (Guid companyId, Guid contactId) = await SeedAsync(env, "musteri@firma.example", "kisi@firma.example");
        await AddAsync(env, 1, Mail(env, "b-1", env.Owner.Email!, ["musteri@firma.example", "kisi@firma.example", "diger@firma.example", Box]));

        await RunAsync(env.TenantId);

        using IServiceScope scope = factory.OpenScope(env.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        EmailBccMessage message = await db.Set<EmailBccMessage>().AsNoTracking().SingleAsync();
        Assert.Equal(EmailBccStatus.Matched, message.Status);
        Assert.Null(message.ExpiresAt);
        Assert.Equal(env.Owner.Id, message.UserId);
        List<EmailBccLink> links = await db.Set<EmailBccLink>().AsNoTracking().ToListAsync();
        Assert.Equal(2, links.Count);
        Assert.Contains(links, l => l.CompanyId == companyId);
        Assert.Contains(links, l => l.ContactId == contactId);
        Assert.NotEmpty(await db.AuditLog.Where(a => a.EntityKey == "crm.email-bcc-message").ToListAsync());
    }

    [Fact]
    public async Task Mail_without_a_match_is_stored_unmatched_with_a_thirty_day_expiry()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        await AddAsync(env, 1, Mail(env, "u-1", env.Owner.Email!, ["tanimsiz@baska.example"]));

        await RunAsync(env.TenantId);

        using IServiceScope scope = factory.OpenScope(env.TenantId);
        EmailBccMessage message = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<EmailBccMessage>().AsNoTracking().SingleAsync();
        Assert.Equal(EmailBccStatus.Unmatched, message.Status);
        Assert.Equal(message.ReceivedAt.AddDays(30), message.ExpiresAt);
        Assert.Equal(EmailBccAuthState.Unverified, message.AuthState);
    }

    [Fact]
    public async Task Invalid_token_is_ignored_without_trace()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        string wrong = EmailBccRules.NewToken();
        InboundMailItem item = Mail(env, "x-1", env.Owner.Email!, []) with { RecipientHints = [$"eposta+{wrong}@kutu.example"] };
        await AddAsync(env, 1, item);

        await RunAsync(env.TenantId);

        Assert.Equal(0, await CountAsync(env.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Sender_other_than_the_owner_is_skipped()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        await AddAsync(env, 1, Mail(env, "s-1", "baskasi@firma.example", ["musteri@firma.example"]));

        await RunAsync(env.TenantId);

        Assert.Equal(0, await CountAsync(env.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Failed_authentication_is_skipped()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        InboundMailItem item = Mail(env, "a-1", env.Owner.Email!, ["musteri@firma.example"]) with { AuthenticationResults = "mx.example; dmarc=fail; spf=pass" };
        await AddAsync(env, 1, item);

        await RunAsync(env.TenantId);

        Assert.Equal(0, await CountAsync(env.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Mail_of_an_owner_without_the_use_permission_is_not_stored()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        await factory.CreateRoleAsync(env.TenantId, ["crm.companies.read", "crm.contacts.read"], env.Scope, env.Owner);
        await AddAsync(env, 1, Mail(env, "i-1", env.Owner.Email!, ["a@x.example"]));

        await RunAsync(env.TenantId);

        Assert.Equal(0, await CountAsync(env.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Same_message_id_is_stored_once()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        await AddAsync(env, 1, Mail(env, "d-1", env.Owner.Email!, ["a@x.example"]));
        await AddAsync(env, 2, Mail(env, "d-1", env.Owner.Email!, ["a@x.example"]));

        await RunAsync(env.TenantId);

        Assert.Equal(1, await CountAsync(env.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Disabled_setting_ignores_the_mail()
    {
        Env env = await NewEnvAsync(enabled: false, Scope.All);
        await AddAsync(env, 1, Mail(env, "o-1", env.Owner.Email!, ["a@x.example"]));

        await RunAsync(env.TenantId);

        Assert.Equal(0, await CountAsync(env.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Token_of_tenant_a_never_resolves_in_tenant_b()
    {
        Env a = await NewEnvAsync(enabled: true, Scope.All);
        Env b = await NewEnvAsync(enabled: true, Scope.All);
        // A'nın jetonu B'nin kutusuna gelir: B'de böyle bir adres yoktur.
        InboundMailItem foreign = Mail(a, "t-1", b.Owner.Email!, ["a@x.example"]);
        await AddAsync(b, 1, foreign);

        await RunAsync(b.TenantId);

        Assert.Equal(0, await CountAsync(b.TenantId, "crm.EmailBccMessages"));
        Assert.Equal(0, await CountAsync(a.TenantId, "crm.EmailBccMessages"));
    }

    [Fact]
    public async Task Company_outside_the_owner_scope_stays_unmatched()
    {
        Env env = await NewEnvAsync(enabled: true, Scope.Own);
        // Firma başka bir kullanıcıya aittir; sahibin kapsamı yalnız kendi kayıtlarıdır.
        await SeedAsync(env, "gizli@firma.example", null);
        await AddAsync(env, 1, Mail(env, "k-1", env.Owner.Email!, ["gizli@firma.example"]));

        await RunAsync(env.TenantId);

        using IServiceScope scope = factory.OpenScope(env.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(EmailBccStatus.Unmatched, (await db.Set<EmailBccMessage>().AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await db.Set<EmailBccLink>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Message_store_is_visible_only_to_the_owner_read_only_and_without_the_body()
    {
        // Genel kayıt uçları: yalnız sahibi kendi iletisini görür, gövde/alıcı/Message-ID dönmez, yazma uçları 409 verir.
        Env env = await NewEnvAsync(enabled: true, Scope.All);
        await AddAsync(env, 1, Mail(env, "g-1", env.Owner.Email!, ["a@x.example"]));
        await RunAsync(env.TenantId);
        const string Messages = "/api/records/crm.email-bcc-message";

        HttpClient owner = factory.CreateBrowserClient();
        Assert.True((await owner.PostAsJsonAsync("/api/auth/login", new LoginRequest(env.Owner.Email!, ModulixApiFactory.Password))).IsSuccessStatusCode);
        string listRaw = await (await owner.GetAsync(Messages)).Content.ReadAsStringAsync();
        JsonNode list = JsonNode.Parse(listRaw)!;
        Assert.Single(list["items"]!.AsArray());
        string id = list["items"]![0]!["id"]!.GetValue<string>();
        Assert.DoesNotContain("Merhaba, görüşme notu.", listRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("g-1", listRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("a@x.example", listRaw, StringComparison.Ordinal);

        long version = list["items"]![0]!["version"]!.GetValue<long>();
        Assert.False((await owner.PostAsJsonAsync(Messages, new RecordWriteRequest(new JsonObject { ["subject"] = "x" }, null))).IsSuccessStatusCode);
        Assert.False((await owner.PutAsJsonAsync($"{Messages}/{id}", new RecordWriteRequest(new JsonObject { ["subject"] = "x" }, version))).IsSuccessStatusCode);
        Assert.False((await owner.DeleteAsync($"{Messages}/{id}")).IsSuccessStatusCode);

        Assert.Equal(1, await CountAsync(env.TenantId, "crm.EmailBccMessages"));

        // Aynı firmada başka bir kullanıcı (yönetici dahil) liste göremez, kimlikle de bulamaz.
        ModulixUser admin = await factory.CreateUserAsync(await TenantAsync(env.TenantId));
        await factory.MakeAdministratorAsync(env.TenantId, admin);
        HttpClient other = factory.CreateBrowserClient();
        Assert.True((await other.PostAsJsonAsync("/api/auth/login", new LoginRequest(admin.Email!, ModulixApiFactory.Password))).IsSuccessStatusCode);
        JsonNode otherList = JsonNode.Parse(await (await other.GetAsync(Messages)).Content.ReadAsStringAsync())!;
        Assert.Empty(otherList["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Messages}/{id}")).StatusCode);
    }

    // ---------- yardımcılar ----------

    private async Task<(Guid CompanyId, Guid ContactId)> SeedAsync(Env env, string? companyEmail, string? contactEmail)
    {
        // Yönetici firmayı oluşturur (sahip yönetici); sahibe All kapsamı verilmişse görür, Own ise görmez.
        ModulixUser admin = await factory.CreateUserAsync(await TenantAsync(env.TenantId));
        await factory.MakeAdministratorAsync(env.TenantId, admin);
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(admin.Email!, ModulixApiFactory.Password));
        Assert.True(login.IsSuccessStatusCode);
        Guid companyId = Guid.Empty;
        if (companyEmail is not null)
        {
            HttpResponseMessage created = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Firma", Email: companyEmail));
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            companyId = (await created.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
        }

        Guid contactId = Guid.Empty;
        if (contactEmail is not null)
        {
            HttpResponseMessage created = await client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Kişi", "Soyad", Email: contactEmail));
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            contactId = (await created.Content.ReadFromJsonAsync<ContactDto>())!.Id;
        }

        return (companyId, contactId);
    }

    private async Task<Tenant> TenantAsync(Guid tenantId)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId);
    }

    private Task AddAsync(Env env, long uid, InboundMailItem item)
    {
        reader.Script(env.ImapHost, 7).Add(uid, item);
        return Task.CompletedTask;
    }

    private async Task RunAsync(Guid tenantId)
    {
        ModuleJobRun run = await Host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(InboundMailJob.JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private async Task<Env> NewEnvAsync(bool enabled, Scope scope)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        ModulixUser owner = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, ["crm.companies.read", "crm.contacts.read", "crm.email-bcc.use"], scope, owner);
        Guid membershipId = await factory.GetMembershipIdAsync(owner.Id, tenant.Id);
        string token = EmailBccRules.NewToken();
        string imapHost = $"imap-{Guid.NewGuid():N}.kutu.example";
        using IServiceScope s = factory.OpenScope(tenant.Id);
        ModulixDbContext db = s.ServiceProvider.GetRequiredService<ModulixDbContext>();
        SmtpPasswordProtector protector = s.ServiceProvider.GetRequiredService<SmtpPasswordProtector>();
        var mailbox = new InboundMailbox
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Eşitleme",
            Address = Box,
            ImapHost = imapHost,
            ImapPort = 993,
            Security = InboundMailboxSecurity.Ssl,
            UserName = "kullanici",
            PasswordProtected = protector.ProtectImap("gizli"),
            TargetKey = "crm.email-bcc",
            ResponsibleMembershipId = membershipId,
            State = InboundMailboxState.Active,
            TestOk = true,
            UidValidity = 7,
            LastUid = 0,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.InboundMailboxes.Add(mailbox);
        db.Set<EmailBccAddress>().Add(EmailBccAddress.Issue(owner.Id, membershipId, EmailBccRules.Hash(token), EmailBccRules.Hint(token), null));
        if (enabled)
        {
            db.TenantSettings.Add(new TenantSetting("crm.email-bcc.enabled", "true"));
        }

        await db.SaveChangesAsync();
        return new Env(tenant.Id, mailbox.Id, imapHost, owner, token, scope);
    }

    private async Task<int> CountAsync(Guid tenantId, string table)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS [Value] FROM {table}").SingleAsync();
    }

    private static InboundMailItem Mail(Env env, string id, string from, string[] to) =>
        new(id, from, "Sahip", to.Length > 0 ? to[0] : Box, "Konu", "Merhaba, görüşme notu.", null, [], DateTimeOffset.UtcNow, null, null, false, false,
            RecipientHints: [$"eposta+{env.Token}@kutu.example"], ToAddresses: to, CcAddresses: []);

    private sealed class BccScript(long validity)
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

    private sealed class BccReader : IImapReader
    {
        private readonly ConcurrentDictionary<string, BccScript> scripts = new();

        public BccScript Script(string imapHost, long validity) => scripts.GetOrAdd(imapHost, _ => new BccScript(validity));

        public Task<ImapFetchResult> FetchAsync(
            ImapConnection connection, string mailboxAddress, long? knownUidValidity, long? lastUid, int maxMessages, CancellationToken cancellationToken) =>
            Task.FromResult(scripts[connection.Host].Fetch(knownUidValidity, lastUid));
    }
}
