using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Numbering;
using Modulix.Shared.Settings;
using Modulix.Shared.Support;
using static Modulix.Modules.Support.SupportModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0024 dilim 4: mesaj ekleri (tür/imza doğrulaması, iç not görünürlüğü), gelen kanal girişi (tekrar, eşleştirme, otomatik yanıt, gönderen doğrulaması, sel sınırı),
/// memnuniyet anketi (süreli tek kullanımlık bağlantı, düşük puan, yeni döngü), CSV dışa aktarma ve toplu işlem. Her özellik mutlu yol, doğrulama, yetki ve tenant izolasyonuyla sınanır.
/// </summary>
public class SupportChannelTests : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] AgentPermissions = [TicketsRead, TicketReportersRead, TicketsCreate, TicketsWrite, TicketsTake, TicketsResolve, MessagesReply, NotesWrite, InternalRead];
    private static readonly string[] LeadPermissions = [.. AgentPermissions, TicketsAssign, TicketsClose, TicketsReopen, TicketsCancel, PriorityOverride, SlaRecalculate, TicketsMerge];
    private static readonly string[] ManagerPermissions = [.. LeadPermissions, SettingsManage, SlaManage, TicketsExport, "core.settings.manage"];
    private static readonly string[] IntegrationPermissions = [TicketsRead, TicketReportersRead, TicketsCreate, MessagesReply, InboundIngest];

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public SupportChannelTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        // Anket bağlantısı genel adresle kurulur; testte adres ayarlıdır.
        host = factory.SharedHost("public-url", builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    private sealed record Setup(Tenant Tenant, Guid PartyId, ModulixUser Manager, ModulixUser Lead, ModulixUser Agent, ModulixUser Agent2, ModulixUser Viewer, ModulixUser Integration, ModulixUser Writer);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "support", enabled: true);
        var manager = await factory.CreateUserAsync(tenant);
        var lead = await factory.CreateUserAsync(tenant);
        var agent = await factory.CreateUserAsync(tenant);
        var agent2 = await factory.CreateUserAsync(tenant);
        var viewer = await factory.CreateUserAsync(tenant);
        var integration = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, ManagerPermissions, Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, LeadPermissions, Scope.All, lead);
        await factory.CreateRoleAsync(tenant.Id, AgentPermissions, Scope.Own, agent);
        await factory.CreateRoleAsync(tenant.Id, AgentPermissions, Scope.Own, agent2);
        await factory.CreateRoleAsync(tenant.Id, [TicketsRead], Scope.All, viewer);
        await factory.CreateRoleAsync(tenant.Id, IntegrationPermissions, Scope.All, integration);
        // Giriş ve yanıt izni var, talep oluşturma izni yok.
        await factory.CreateRoleAsync(tenant.Id, [TicketsRead, MessagesReply, InboundIngest], Scope.All, writer);

        Guid partyId;
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var party = new Party { Name = "Kanal Müşterisi A.Ş.", Email = "kanal@musteri.example.test" };
            db.Set<Party>().Add(party);
            await db.SaveChangesAsync();
            partyId = party.Id;
        }

        return new Setup(tenant, partyId, manager, lead, agent, agent2, viewer, integration, writer);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private HttpClient Anonymous() => host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false });

    private static async Task<T> CreateAsync<T>(HttpClient client, string path, object request)
    {
        var response = await client.PostAsJsonAsync($"/api/support/{path}", request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static Task<TicketDto> TicketAsync(HttpClient client, Setup s, string subject = "Talep", string? reporterEmail = null, string? clientKey = null) =>
        CreateAsync<TicketDto>(client, "tickets", new SaveTicketRequest(Subject: subject, PartyId: s.PartyId, ReporterEmail: reporterEmail, ClientKey: clientKey));

    private static async Task<TicketDto> GetAsync(HttpClient client, Guid id) => (await client.GetFromJsonAsync<TicketDto>($"/api/support/tickets/{id}"))!;

    private static Task<HttpResponseMessage> ActAsync(HttpClient client, Guid id, string action, TicketActionRequest request) => client.PostAsJsonAsync($"/api/support/tickets/{id}/{action}", request);

    private static async Task<TicketDto> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TicketDto>())!;
    }

    private static async Task<TicketDto> TakeAsync(HttpClient client, TicketDto t) => await OkAsync(await ActAsync(client, t.Id, "take", new TicketActionRequest(t.Version)));

    private static async Task<TicketDto> StartAsync(HttpClient client, TicketDto t) => await OkAsync(await ActAsync(client, t.Id, "start", new TicketActionRequest((await GetAsync(client, t.Id)).Version)));

    private static async Task<TicketDto> ResolveAsync(HttpClient client, TicketDto t) =>
        await OkAsync(await ActAsync(client, t.Id, "resolve", new TicketActionRequest((await GetAsync(client, t.Id)).Version, ResolutionCode: "Resolved", ResolutionNote: "Çözüldü.")));

    private static async Task<List<TicketHistoryDto>> HistoryAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<List<TicketHistoryDto>>($"/api/support/tickets/{id}/history"))!;

    private static async Task<List<TicketMessageDto>> MessagesAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<List<TicketMessageDto>>($"/api/support/tickets/{id}/messages"))!;

    private static async Task<TicketMessageDto> MessageAsync(HttpClient client, Guid ticketId, string kind, string body)
    {
        var response = await client.PostAsJsonAsync($"/api/support/tickets/{ticketId}/messages", new AddTicketMessageRequest(kind, body));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TicketMessageDto>())!;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        var current = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!;
        var version = current.Settings.FirstOrDefault(x => x.Key == key)?.Version ?? 0;
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [key] = new(value, version) }));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task SqlAsync(Guid tenantId, string sql, params object[] args)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.True(await db.Database.ExecuteSqlRawAsync(sql, args) >= 1);
    }

    // ---- Ekler

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF");

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid ticketId, Guid messageId, string fileName, byte[] content)
    {
        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await client.PostAsync($"/api/support/tickets/{ticketId}/messages/{messageId}/attachments?fileName={Uri.EscapeDataString(fileName)}", body);
    }

    private static async Task<AttachmentDto> UploadOkAsync(HttpClient client, Guid ticketId, Guid messageId, string fileName, byte[] content)
    {
        var response = await UploadAsync(client, ticketId, messageId, fileName, content);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AttachmentDto>())!;
    }

    private static async Task<List<AttachmentDto>> AttachmentsAsync(HttpClient client, Guid ticketId) =>
        (await client.GetFromJsonAsync<List<AttachmentDto>>($"/api/support/tickets/{ticketId}/attachments"))!;

    [Fact]
    public async Task Attachments_are_validated_by_extension_and_signature_and_downloaded_as_safe_attachments()
    {
        var s = await SetUpAsync();
        using var lead = await LoginAsync(s.Lead);
        var ticket = await TakeAsync(lead, await TicketAsync(lead, s, "Ekli talep"));
        var reply = await MessageAsync(lead, ticket.Id, "reply", "Belgeyi ekte bulabilirsiniz.");

        var added = await UploadOkAsync(lead, ticket.Id, reply.Id, "..\\..\\Fatura 2026.pdf", Pdf);
        Assert.Equal("Fatura 2026.pdf", added.FileName); // yol parçaları atılır
        Assert.Equal(("application/pdf", Pdf.Length, "NotScanned", false), (added.ContentType, added.SizeBytes, added.ScanStatus, added.IsInternal));
        Assert.Equal(64, added.Sha256.Length);
        Assert.Contains(await HistoryAsync(lead, ticket.Id), h => h.Kind == "AttachmentAdded" && h.Reason == "Fatura 2026.pdf");

        var download = await lead.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{added.Id}/file");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("no-store", download.Headers.CacheControl!.ToString());

        // Doğrulama: tür izni, imza uyuşması, boş dosya, çalıştırılabilir ad, tekrar, sınırlar.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(lead, ticket.Id, reply.Id, "program.exe", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(lead, ticket.Id, reply.Id, "sayfa.html", "<script>alert(1)</script>"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(lead, ticket.Id, reply.Id, "sahte.pdf", "MZ-calistirilabilir"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(lead, ticket.Id, reply.Id, "bos.txt", [])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(lead, ticket.Id, reply.Id, "fatura.exe.pdf", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await UploadAsync(lead, ticket.Id, reply.Id, "kopya.pdf", Pdf)).StatusCode);
        var tooBig = new byte[5 * 1024 * 1024 + 1];
        Encoding.ASCII.GetBytes("%PDF").CopyTo(tooBig, 0);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await UploadAsync(lead, ticket.Id, reply.Id, "buyuk.pdf", tooBig)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(lead, ticket.Id, Guid.NewGuid(), "x.txt", "metin"u8.ToArray())).StatusCode);
        for (var i = 1; i < 5; i++)
        {
            await UploadOkAsync(lead, ticket.Id, reply.Id, $"not{i}.txt", Encoding.UTF8.GetBytes($"içerik {i}"));
        }

        var sixth = await UploadAsync(lead, ticket.Id, reply.Id, "altinci.txt", "altı"u8.ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sixth.StatusCode);
        Assert.Equal(5, (await AttachmentsAsync(lead, ticket.Id)).Count);

        // Kapalı talebe ek eklenmez.
        var done = await ResolveAsync(lead, await StartAsync(lead, ticket));
        await OkAsync(await ActAsync(lead, done.Id, "close", new TicketActionRequest((await GetAsync(lead, done.Id)).Version)));
        Assert.Equal(HttpStatusCode.Conflict, (await UploadAsync(lead, ticket.Id, reply.Id, "gec.txt", "geç"u8.ToArray())).StatusCode);
    }

    [Fact]
    public async Task Attachments_follow_message_visibility_permissions_and_tenant_isolation()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var lead = await LoginAsync(s.Lead);
        using var viewer = await LoginAsync(s.Viewer);
        using var foreign = await LoginAsync(other.Lead);
        using var agent2 = await LoginAsync(s.Agent2);
        var ticket = await TakeAsync(lead, await TicketAsync(lead, s));
        var reply = await MessageAsync(lead, ticket.Id, "reply", "Genel yanıt");
        var note = await MessageAsync(lead, ticket.Id, "note", "İç değerlendirme");
        var publicFile = await UploadOkAsync(lead, ticket.Id, reply.Id, "genel.txt", "genel"u8.ToArray());
        var internalFile = await UploadOkAsync(lead, ticket.Id, note.Id, "ic-not.txt", "gizli iç not eki"u8.ToArray());
        Assert.True(internalFile.IsInternal);
        Assert.Contains(await HistoryAsync(lead, ticket.Id), h => h.Kind == "InternalAttachmentAdded");

        // İç not izni olmayan okuyucu genel eki görür, iç not ekini ne listede ne tarihçede görür ne indirir.
        Assert.Equal(["genel.txt"], (await AttachmentsAsync(viewer, ticket.Id)).Select(a => a.FileName));
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{publicFile.Id}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{internalFile.Id}/file")).StatusCode);
        Assert.DoesNotContain(await HistoryAsync(viewer, ticket.Id), h => h.Kind == "InternalAttachmentAdded");
        Assert.Equal(2, (await AttachmentsAsync(lead, ticket.Id)).Count);

        // Yetki: yalnızca okuyabilen kişi ek yükleyemez; iç not ekine ulaşamayan, iç nota ek de ekleyemez.
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(viewer, ticket.Id, reply.Id, "izin.txt", "x"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(viewer, ticket.Id, note.Id, "ic.txt", "x"u8.ToArray())).StatusCode);

        // Veri kapsamı: başkasının talebinin ekleri 404 (var olup olmadığı sızmaz).
        Assert.Equal(HttpStatusCode.NotFound, (await agent2.GetAsync($"/api/support/tickets/{ticket.Id}/attachments")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agent2.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{publicFile.Id}/file")).StatusCode);

        // Tenant izolasyonu.
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"/api/support/tickets/{ticket.Id}/attachments")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{publicFile.Id}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(foreign, ticket.Id, reply.Id, "sizinti.txt", "x"u8.ToArray())).StatusCode);

        // Oturumsuz erişim yok.
        using var anonymous = Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{publicFile.Id}/file")).StatusCode);
    }

    // ---- Eklerin zararlı içerik taraması (ADR-0040 K3)

    private static readonly FakeClamd Clamd = FakeClamd.Start();

    private static byte[] Marked(string marker = "") => Encoding.ASCII.GetBytes($"%PDF-1.4\n{marker} {Guid.NewGuid():N}\n%%EOF");

    private Task<int> RejectionCountAsync(Guid tenantId) =>
        factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.AuditLog WHERE EntityKey = 'core.file' AND Action = 24");

    [Fact]
    public async Task Scanned_attachments_are_marked_clean_and_infected_ones_leave_no_trace_on_the_ticket()
    {
        var s = await SetUpAsync();
        var scanning = FakeClamd.Host(factory, "scan", Clamd.Port);
        using var lead = await FakeClamd.LoginAsync(scanning, s.Lead.Email!);
        using var viewer = await FakeClamd.LoginAsync(scanning, s.Viewer.Email!);
        var ticket = await TakeAsync(lead, await TicketAsync(lead, s));
        var reply = await MessageAsync(lead, ticket.Id, "reply", "Ektedir.");
        var note = await MessageAsync(lead, ticket.Id, "note", "İç not.");

        var clean = Marked();
        var added = await UploadOkAsync(lead, ticket.Id, reply.Id, "temiz.pdf", clean);
        Assert.Equal("Clean", added.ScanStatus);
        Assert.Equal("Clean", Assert.Single(await AttachmentsAsync(lead, ticket.Id)).ScanStatus);
        Assert.Equal(clean, await DownloadAsync(lead, ticket.Id, added.Id));

        var before = await GetAsync(lead, ticket.Id);
        var history = await HistoryAsync(lead, ticket.Id);
        var rejected = await UploadAsync(lead, ticket.Id, reply.Id, "zararli.pdf", Marked(FakeClamd.Infected));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var body = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("\"file\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeClamd.Signature, body, StringComparison.Ordinal);
        Assert.Equal(before.Version, (await GetAsync(lead, ticket.Id)).Version);
        Assert.Equal(history.Count, (await HistoryAsync(lead, ticket.Id)).Count);
        Assert.Single(await AttachmentsAsync(lead, ticket.Id));
        Assert.Equal(1, await factory.ScalarAsync<int>(s.Tenant.Id, "SELECT COUNT(*) FROM core.StoredFiles"));
        Assert.Equal(1, await RejectionCountAsync(s.Tenant.Id));

        // Yetki: ekleyemeyenin isteği tarayıcıya gitmez.
        var unseen = Marked();
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(viewer, ticket.Id, reply.Id, "izin.pdf", unseen)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(viewer, ticket.Id, note.Id, "ic.pdf", unseen)).StatusCode);
        Assert.DoesNotContain(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(unseen));
    }

    [Fact]
    public async Task Rejected_attachment_requests_from_a_read_only_license_another_tenant_or_no_session_never_reach_the_scanner()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var setup = await LoginAsync(s.Lead);
        using var otherSetup = await LoginAsync(other.Lead);
        var ticket = await TakeAsync(setup, await TicketAsync(setup, s));
        var reply = await MessageAsync(setup, ticket.Id, "reply", "Ek bekleniyor.");
        var otherTicket = await TakeAsync(otherSetup, await TicketAsync(otherSetup, other));
        var otherReply = await MessageAsync(otherSetup, otherTicket.Id, "reply", "Ek bekleniyor.");

        // Yalnız bu teste ait sahte sunucu: bağlantı sayacı başka testlerden etkilenmez.
        var clamd = FakeClamd.Start();
        var scanning = FakeClamd.Host(factory, "scan-count", clamd.Port);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "support", DateTimeOffset.UtcNow.AddDays(-400));
        using var readOnly = await FakeClamd.LoginAsync(scanning, s.Lead.Email!);
        using var foreign = await FakeClamd.LoginAsync(scanning, other.Lead.Email!);
        using var anonymous = scanning.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });

        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(readOnly, ticket.Id, reply.Id, "salt-okunur.pdf", Marked())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(foreign, ticket.Id, reply.Id, "sizinti.pdf", Marked())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(foreign, otherTicket.Id, reply.Id, "sizinti.pdf", Marked())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UploadAsync(anonymous, ticket.Id, reply.Id, "oturumsuz.pdf", Marked())).StatusCode);
        Assert.Equal(0, clamd.Connections);

        // Sayaç gerçekten bağlı: izinli istek tarayıcıya bir kez gider.
        await UploadOkAsync(foreign, otherTicket.Id, otherReply.Id, "izinli.pdf", Marked());
        Assert.Equal(1, clamd.Connections);
    }

    [Fact]
    public async Task The_legacy_attachment_move_does_not_scan_and_runs_while_the_scanner_is_unreachable()
    {
        var s = await SetUpAsync();
        using var lead = await LoginAsync(s.Lead);
        var ticket = await TicketAsync(lead, s);
        var reply = await MessageAsync(lead, ticket.Id, "reply", "Eski ek.");
        var attachment = await UploadOkAsync(lead, ticket.Id, reply.Id, "eski.pdf", Pdf);
        await MakeLegacyAsync(s.Tenant.Id, attachment.Id, Pdf);
        var down = FakeClamd.Host(factory, "scan-down", FakeClamd.ClosedPort());

        var (run, skipped) = await new SupportJobsRunner(down.Services).RunTenantAsync(s.Tenant.Id, CancellationToken.None);

        Assert.False(skipped);
        Assert.Equal(1, run!.AttachmentsMoved);
        Assert.Equal("NotScanned", Assert.Single(await AttachmentsAsync(lead, ticket.Id)).ScanStatus);
        Assert.Equal(Pdf, await DownloadAsync(lead, ticket.Id, attachment.Id));
    }

    // ---- Gelen kanal

    private static InboundMessageRequest Email(string id, string from, string subject = "Faturam hatalı", string body = "Merhaba, faturamda hata var.", string? inReplyTo = null,
        string? autoSubmitted = null, bool nullReturnPath = false) =>
        new("Email", id, inReplyTo, null, from, "Müşteri Kişi", subject, body, autoSubmitted, null, false, nullReturnPath);

    private static async Task<InboundResultDto> IngestAsync(HttpClient client, InboundMessageRequest request, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PostAsJsonAsync("/api/support/inbound", request);
        Assert.True(response.StatusCode == expected || (expected == HttpStatusCode.OK && response.StatusCode == HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<InboundResultDto>())!;
    }

    [Fact]
    public async Task Inbound_email_creates_threads_and_deduplicates_and_only_the_known_sender_can_join_a_ticket()
    {
        var s = await SetUpAsync();
        using var integration = await LoginAsync(s.Integration);
        using var lead = await LoginAsync(s.Lead);
        var from = "Musteri@Firma.Example.Test";

        var first = await IngestAsync(integration, Email("<m1@mail.firma.test>", from, "Re: Fwd: Faturam hatalı"), HttpStatusCode.Created);
        Assert.Equal("Created", first.Outcome);
        var ticket = await GetAsync(lead, first.TicketId!.Value);
        Assert.Equal(("Faturam hatalı", "Email", "musteri@firma.example.test", "Müşteri Kişi"), (ticket.Subject, ticket.Channel, ticket.ReporterEmail, ticket.ReporterName));
        var message = Assert.Single(await MessagesAsync(lead, ticket.Id));
        Assert.Equal(("Inbound", "Public", "Email"), (message.Direction, message.Visibility, message.Channel));
        Assert.Equal(message.Id, first.MessageId);

        // Tekrar: aynı kanal ve mesaj kimliği hiçbir şey yazmaz.
        var again = await IngestAsync(integration, Email("<m1@mail.firma.test>", from));
        Assert.Equal(("Duplicate", ticket.Id, first.MessageId), (again.Outcome, again.TicketId, again.MessageId));
        Assert.Single(await MessagesAsync(lead, ticket.Id));

        // Zincir: In-Reply-To ile eşleşir (adres büyük/küçük harf fark etmez).
        var reply = await IngestAsync(integration, Email("<m2@mail.firma.test>", "MUSTERI@firma.example.test", "Re: Faturam hatalı", "Ek bilgi.", inReplyTo: "<m1@mail.firma.test>"));
        Assert.Equal(("Appended", ticket.Id), (reply.Outcome, reply.TicketId));

        // Konudaki talep numarası ile eşleşir.
        var byNumber = await IngestAsync(integration, Email("<m3@mail.firma.test>", from, $"Re: [{ticket.Number}] Faturam hatalı", "Numara ile."));
        Assert.Equal(("Appended", ticket.Id), (byNumber.Outcome, byNumber.TicketId));
        Assert.Equal(3, (await MessagesAsync(lead, ticket.Id)).Count);

        // Talep numarasını bilen ama başvuran olmayan gönderen talebe mesaj sokamaz: yeni talep açılır, özgün talep değişmez.
        var intruder = await IngestAsync(integration, Email("<x1@baska.test>", "saldirgan@baska.example.test", $"[{ticket.Number}] Benim de talebim", "Sızma denemesi."), HttpStatusCode.Created);
        Assert.Equal("Created", intruder.Outcome);
        Assert.NotEqual(ticket.Id, intruder.TicketId);
        Assert.Equal("Benim de talebim", (await GetAsync(lead, intruder.TicketId!.Value)).Subject);
        Assert.Equal(3, (await MessagesAsync(lead, ticket.Id)).Count);
        var chain = await IngestAsync(integration, Email("<x2@baska.test>", "saldirgan@baska.example.test", "Re: konu", "Zincir tahmini.", inReplyTo: "<m1@mail.firma.test>"), HttpStatusCode.Created);
        Assert.NotEqual(ticket.Id, chain.TicketId);

        // Kapalı talebe gelen yanıt ilişkili yeni talep açar.
        var taken = await TakeAsync(lead, await GetAsync(lead, ticket.Id));
        var resolved = await ResolveAsync(lead, await StartAsync(lead, taken));
        await OkAsync(await ActAsync(lead, resolved.Id, "close", new TicketActionRequest((await GetAsync(lead, resolved.Id)).Version)));
        var late = await IngestAsync(integration, Email("<m4@mail.firma.test>", from, "Re: Faturam hatalı", "Hâlâ çözülmedi.", inReplyTo: "<m3@mail.firma.test>"), HttpStatusCode.Created);
        Assert.Equal("Created", late.Outcome);
        Assert.Equal(ticket.Id, (await GetAsync(lead, late.TicketId!.Value)).ParentTicketId);
    }

    [Fact]
    public async Task Automatic_replies_never_create_or_extend_tickets_and_invalid_input_and_missing_permissions_are_rejected()
    {
        var s = await SetUpAsync();
        using var integration = await LoginAsync(s.Integration);
        using var lead = await LoginAsync(s.Lead);
        using var writer = await LoginAsync(s.Writer);
        var from = "otomatik@firma.example.test";
        var first = await IngestAsync(integration, Email("<a1@mail.firma.test>", from), HttpStatusCode.Created);
        var before = (await lead.GetFromJsonAsync<RecordPage>("/api/support/tickets?pageSize=100"))!.TotalCount;

        foreach (var automatic in new[]
        {
            Email("<a2@mail.firma.test>", from, "Out of office", "Ofis dışındayım.", inReplyTo: "<a1@mail.firma.test>", autoSubmitted: "auto-replied"),
            Email("<a3@mail.firma.test>", "mailer-daemon@firma.example.test", "Undeliverable", "Teslim edilemedi.", inReplyTo: "<a1@mail.firma.test>"),
            Email("<a4@mail.firma.test>", from, "Bounce", "Geri döndü.", nullReturnPath: true),
            Email("<a5@mail.firma.test>", "noreply@firma.example.test", "Bilgilendirme", "Otomatik."),
        })
        {
            var result = await IngestAsync(integration, automatic);
            Assert.Equal(("IgnoredAutomatic", null), (result.Outcome, result.TicketId));
        }

        Assert.Equal(before, (await lead.GetFromJsonAsync<RecordPage>("/api/support/tickets?pageSize=100"))!.TotalCount);
        Assert.Single(await MessagesAsync(lead, first.TicketId!.Value));

        // Doğrulama.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await integration.PostAsJsonAsync("/api/support/inbound", new InboundMessageRequest("Fax", "<v1>", FromAddress: from, Body: "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await integration.PostAsJsonAsync("/api/support/inbound", new InboundMessageRequest("Email", "", FromAddress: from, Body: "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await integration.PostAsJsonAsync("/api/support/inbound", new InboundMessageRequest("Email", "<v2>", FromAddress: from, Body: "  "))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await integration.PostAsJsonAsync("/api/support/inbound", new InboundMessageRequest("Email", "<v3>", Body: "gövde"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await integration.PostAsJsonAsync("/api/support/inbound", new InboundMessageRequest("Email", "<v4>", FromAddress: "adres-degil", Body: "gövde"))).StatusCode);

        // Yetki: giriş izni olmayan 403 (lead dahil); izni olup oluşturma/yanıt izinlerinden biri eksikse servis reddeder.
        Assert.Equal(HttpStatusCode.Forbidden, (await lead.PostAsJsonAsync("/api/support/inbound", Email("<p1>", from))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PostAsJsonAsync("/api/support/inbound", Email("<p2>", from))).StatusCode);
        using var anonymous = Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/support/inbound", Email("<p3>", from))).StatusCode);
    }

    /// <summary>
    /// ADR-0049 dilim 3b: konudaki numara önekten bağımsız eşleşir. Seriye geçişten önce açılmış talep rastgele sonekli <c>TK-…</c> numarasını korur,
    /// firma öneki ekrandan değiştirebilir; ikisinde de yanıt talebine bağlanır ve gönderen denetimi sürer.
    /// </summary>
    [Fact]
    public async Task Inbound_matches_legacy_and_tenant_configured_ticket_numbers_in_the_subject()
    {
        var s = await SetUpAsync();
        var admin = await factory.CreateUserAsync(s.Tenant);
        await factory.MakeAdministratorAsync(s.Tenant.Id, admin);
        using var integration = await LoginAsync(s.Integration);
        using var lead = await LoginAsync(s.Lead);
        using var numbering = await LoginAsync(admin);
        const string from = "musteri@firma.example.test";
        const string legacyNumber = "TK-20261101-AB12CD";
        const string series = "/api/numbering/series";

        // Geçişten önce açılmış talep: numarası eski biçimde durur.
        var legacy = await IngestAsync(integration, Email("<e1@mail.firma.test>", from, "Eski talep"), HttpStatusCode.Created);
        Assert.Matches(@"^DT-\d{4}-00001$", legacy.TicketNumber);
        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE support.Tickets SET Number = {legacyNumber} WHERE Id = {legacy.TicketId!.Value}"));
        }

        var legacyReply = await IngestAsync(integration, Email("<e2@mail.firma.test>", from, $"Re: [{legacyNumber}] Eski talep", "Eski numarayla yanıt."));
        Assert.Equal(("Appended", legacy.TicketId), (legacyReply.Outcome, legacyReply.TicketId));

        // Firma öneki değiştirir: yeni talep o önekle numaralanır ve yanıtı yine eşleşir.
        var current = Assert.Single((await numbering.GetFromJsonAsync<List<NumberSeriesDto>>(series))!, x => x.Key == "support.ticket");
        var configured = await numbering.PutAsJsonAsync($"{series}/support.ticket", new ConfigureNumberSeriesRequest("DESTEK", 4, "Never", current.Version));
        Assert.True(configured.StatusCode == HttpStatusCode.OK, await configured.Content.ReadAsStringAsync());

        var custom = await IngestAsync(integration, Email("<e3@mail.firma.test>", from, "Yeni talep"), HttpStatusCode.Created);
        Assert.Equal("DESTEK-0001", custom.TicketNumber);
        var customReply = await IngestAsync(integration, Email("<e4@mail.firma.test>", from, "Ynt: [acil] [DESTEK-0001] Yeni talep", "Yeni numarayla yanıt."));
        Assert.Equal(("Appended", custom.TicketId), (customReply.Outcome, customReply.TicketId));

        // Numarayı bilen yabancı gönderen yine giremez; açılan talebin konusundan numara etiketi atılır, başka etiket kalır.
        var intruder = await IngestAsync(integration, Email("<e5@baska.test>", "saldirgan@baska.example.test", "[acil] [DESTEK-0001] Benim talebim", "Sızma denemesi."), HttpStatusCode.Created);
        Assert.NotEqual(custom.TicketId, intruder.TicketId);
        Assert.Equal("[acil] Benim talebim", (await GetAsync(lead, intruder.TicketId!.Value)).Subject);
        Assert.Equal(2, (await MessagesAsync(lead, custom.TicketId!.Value)).Count);
    }

    [Fact]
    public async Task Inbound_is_tenant_isolated_and_a_sender_flood_is_throttled()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var integration = await LoginAsync(s.Integration);
        using var foreign = await LoginAsync(other.Integration);
        using var foreignLead = await LoginAsync(other.Lead);
        using var lead = await LoginAsync(s.Lead);
        var from = "musteri@ortak.example.test";
        var mine = await IngestAsync(integration, Email("<t1@mail.test>", from), HttpStatusCode.Created);

        // Aynı gönderen, aynı Message-Id ve başka tenant'ın zinciri: başka tenant'ta kendi talebini açar, ilk tenant'a hiçbir şey sızmaz ve tekrar sayılmaz.
        var theirs = await IngestAsync(foreign, Email("<t1@mail.test>", from, inReplyTo: "<t1@mail.test>"), HttpStatusCode.Created);
        Assert.Equal("Created", theirs.Outcome);
        Assert.NotEqual(mine.TicketId, theirs.TicketId);
        Assert.Single(await MessagesAsync(lead, mine.TicketId!.Value));
        Assert.Equal(HttpStatusCode.NotFound, (await foreignLead.GetAsync($"/api/support/tickets/{mine.TicketId}")).StatusCode);

        // Sel: aynı gönderenden saatte en çok 30 mesaj.
        for (var i = 0; i < 29; i++)
        {
            await IngestAsync(integration, Email($"<f{i}@mail.test>", from, "Re: spam", $"Mesaj {i}", inReplyTo: "<t1@mail.test>"));
        }

        var throttled = await integration.PostAsJsonAsync("/api/support/inbound", Email("<f-last@mail.test>", from, "Re: spam", "Fazla", inReplyTo: "<t1@mail.test>"));
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(30, (await MessagesAsync(lead, mine.TicketId!.Value)).Count);
    }

    // ---- Memnuniyet anketi

    private static readonly Regex SurveyLink = new(@"anket/(?<tenant>[0-9a-f]{32})#t=(?<token>[A-Za-z0-9_-]+)", RegexOptions.Compiled);

    private async Task<(string Tenant, string Token)> SurveyLinkAsync(Guid tenantId, string address)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var mail = await db.EmailMessages.AsNoTracking().Where(e => e.TenantId == tenantId && e.ToAddress == address).OrderByDescending(e => e.CreatedAt).FirstAsync();
        var match = SurveyLink.Match(mail.TextBody!);
        Assert.True(match.Success, mail.TextBody);
        return (match.Groups["tenant"].Value, match.Groups["token"].Value);
    }

    private static async Task<HttpResponseMessage> SurveyAsync(HttpClient anonymous, string tenant, string action, object body) =>
        await anonymous.PostAsJsonAsync($"/api/public/support-survey/{tenant}/{action}", body);

    private async Task<List<SurveyDto>> SurveysAsync(HttpClient client, Guid ticketId) =>
        (await client.GetFromJsonAsync<List<SurveyDto>>($"/api/support/tickets/{ticketId}/surveys"))!;

    [Fact]
    public async Task A_survey_is_sent_on_resolution_when_enabled_answered_once_with_a_valid_link_and_low_scores_are_flagged()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var viewer = await LoginAsync(s.Viewer);
        using var anonymous = Anonymous();
        var address = $"anket-{Guid.NewGuid():N}@musteri.example.test";

        // Ayar kapalıyken (varsayılan) anket açılmaz.
        var quiet = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Sessiz", address))));
        Assert.Empty(await SurveysAsync(lead, quiet.Id));

        await SetSettingAsync(manager, "support.survey.enabled", "true");
        var ticket = await TakeAsync(lead, await TicketAsync(lead, s, "Anketli", address));
        var resolved = await ResolveAsync(lead, await StartAsync(lead, ticket));
        var survey = Assert.Single(await SurveysAsync(viewer, resolved.Id));
        Assert.Equal(("Sent", 1, null, null), (survey.State, survey.Cycle, survey.Rating, survey.Comment));
        Assert.NotNull(survey.QueuedAt);

        var (tenantKey, token) = await SurveyLinkAsync(s.Tenant.Id, address);
        Assert.Equal(s.Tenant.Id.ToString("N"), tenantKey);

        // Geçersiz bağlantılar tek tip 404 verir: yanlış belirteç, yanlış tenant, biçimi bozuk belirteç.
        Assert.Equal(HttpStatusCode.NotFound, (await SurveyAsync(anonymous, tenantKey, "view", new PublicSurveyTokenRequest(new string('a', 43)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SurveyAsync(anonymous, tenantKey, "view", new PublicSurveyTokenRequest("kisa"))).StatusCode);
        var otherTenant = await factory.CreateTenantAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await SurveyAsync(anonymous, otherTenant.Id.ToString("N"), "view", new PublicSurveyTokenRequest(token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SurveyAsync(anonymous, Guid.NewGuid().ToString("N"), "view", new PublicSurveyTokenRequest(token))).StatusCode);

        var view = await (await SurveyAsync(anonymous, tenantKey, "view", new PublicSurveyTokenRequest(token))).Content.ReadFromJsonAsync<PublicSurveyView>();
        Assert.Equal(("open", true, resolved.Number), (view!.State, view.CanAnswer, view.TicketNumber));

        // Doğrulama: puan aralığı ve yorum uzunluğu.
        Assert.Equal(HttpStatusCode.BadRequest, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 6))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 4, new string('x', 1001)))).StatusCode);
        Assert.Equal("Sent", Assert.Single(await SurveysAsync(lead, resolved.Id)).State);

        var answered = await (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 5, "Çok teşekkürler"))).Content.ReadFromJsonAsync<PublicSurveyView>();
        Assert.Equal(("answered", 5), (answered!.State, answered.Rating));

        // Tek kullanım: ikinci yanıt reddedilir ve ilk yanıt değişmez.
        Assert.Equal(HttpStatusCode.Conflict, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 1, "Fikir değiştirdim"))).StatusCode);
        var stored = Assert.Single(await SurveysAsync(lead, resolved.Id));
        Assert.Equal(("Answered", 5, "Çok teşekkürler"), (stored.State, stored.Rating, stored.Comment));
        var history = await HistoryAsync(lead, resolved.Id);
        Assert.Contains(history, h => h.Kind == "SurveyAnswered" && h.Reason == "Puan: 5/5");
        Assert.DoesNotContain(history, h => h.Kind == "LowSatisfaction");

        // Düşük puan ayrı tarihçe olayıdır (takip için).
        var lowAddress = $"dusuk-{Guid.NewGuid():N}@musteri.example.test";
        var low = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Düşük puan", lowAddress))));
        var (lowTenant, lowToken) = await SurveyLinkAsync(s.Tenant.Id, lowAddress);
        Assert.Equal(HttpStatusCode.OK, (await SurveyAsync(anonymous, lowTenant, "answer", new PublicSurveyAnswerRequest(lowToken, 1))).StatusCode);
        Assert.Contains(await HistoryAsync(lead, low.Id), h => h.Kind == "LowSatisfaction");

        // Süresi dolan bağlantı yanıtlanamaz.
        var lateAddress = $"gec-{Guid.NewGuid():N}@musteri.example.test";
        var late = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Geç anket", lateAddress))));
        var (lateTenant, lateToken) = await SurveyLinkAsync(s.Tenant.Id, lateAddress);
        await SqlAsync(s.Tenant.Id, "UPDATE support.Surveys SET ExpiresAt = DATEADD(DAY, -1, SYSDATETIMEOFFSET()) WHERE TicketId = {0}", late.Id);
        var expired = await (await SurveyAsync(anonymous, lateTenant, "view", new PublicSurveyTokenRequest(lateToken))).Content.ReadFromJsonAsync<PublicSurveyView>();
        Assert.Equal(("expired", false), (expired!.State, expired.CanAnswer));
        Assert.Equal(HttpStatusCode.Conflict, (await SurveyAsync(anonymous, lateTenant, "answer", new PublicSurveyAnswerRequest(lateToken, 3))).StatusCode);
        Assert.Equal("Expired", Assert.Single(await SurveysAsync(lead, late.Id)).State);
    }

    [Fact]
    public async Task The_survey_email_and_page_use_the_customer_companys_correspondence_language()
    {
        // ADR-0034 §6, dilim 22d: talebin firmasının yazışma dili (en) tenant varsayılanından (tr) önce gelir.
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var anonymous = Anonymous();
        await SqlAsync(s.Tenant.Id, "UPDATE core.Parties SET PreferredLanguage = 'en' WHERE Id = {0}", s.PartyId);
        await SetSettingAsync(manager, "support.survey.enabled", "true");
        var address = $"dil-{Guid.NewGuid():N}@musteri.example.test";
        await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Language", address))));

        using (var scope = factory.Services.CreateScope())
        {
            var mail = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
                .Where(e => e.TenantId == s.Tenant.Id && e.ToAddress == address).SingleAsync();
            Assert.Equal("en", mail.Language);
        }

        var (tenantKey, token) = await SurveyLinkAsync(s.Tenant.Id, address);
        var view = await (await SurveyAsync(anonymous, tenantKey, "view", new PublicSurveyTokenRequest(token))).Content.ReadFromJsonAsync<PublicSurveyView>();
        Assert.Equal("en", view!.Language);

        var invalid = await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 9));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("The rating must be between 1 and 5.", await invalid.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 4))).StatusCode);
        var again = await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 2));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("This survey has already been answered.", await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reopened_tickets_get_a_new_survey_cycle_and_survey_results_respect_scope_and_tenant()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var agent2 = await LoginAsync(s.Agent2);
        using var foreign = await LoginAsync(other.Lead);
        await SetSettingAsync(manager, "support.survey.enabled", "true");
        var address = $"dongu-{Guid.NewGuid():N}@musteri.example.test";
        var resolved = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Döngü", address))));
        Assert.Equal(1, Assert.Single(await SurveysAsync(lead, resolved.Id)).Cycle);

        var reopened = await OkAsync(await ActAsync(lead, resolved.Id, "reopen", new TicketActionRequest((await GetAsync(lead, resolved.Id)).Version, "Tekrar bozuldu")));
        var again = await ResolveAsync(lead, await StartAsync(lead, reopened));
        Assert.Equal([1, 2], (await SurveysAsync(lead, again.Id)).Select(x => x.Cycle));

        // Başkasının talebinin anketi (kapsam) ve başka tenant: 404.
        Assert.Equal(HttpStatusCode.NotFound, (await agent2.GetAsync($"/api/support/tickets/{again.Id}/surveys")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"/api/support/tickets/{again.Id}/surveys")).StatusCode);
        using var anonymous = Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/support/tickets/{again.Id}/surveys")).StatusCode);

        // Alıcı e-postası olmayan talepte anket açılmaz.
        var noEmail = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await CreateAsync<TicketDto>(lead, "tickets", new SaveTicketRequest(Subject: "Adressiz", ReporterName: "Telefonla arayan")))));
        Assert.Empty(await SurveysAsync(lead, noEmail.Id));
    }

    // ---- Dışa aktarma

    [Fact]
    public async Task Export_is_permissioned_scoped_audited_neutralises_formulas_and_leaves_out_messages()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var agent = await LoginAsync(s.Agent);
        using var foreign = await LoginAsync(other.Manager);
        var formula = await TicketAsync(lead, s, "=HYPERLINK(\"http://kotu.test\")");
        var plain = await TicketAsync(lead, s, "Normal, virgüllü konu");
        await MessageAsync(lead, plain.Id, "note", "ÖZEL-İÇ-NOT-METNİ");
        await TicketAsync(foreign, other, "Başka tenant talebi");

        var response = await manager.GetAsync("/api/support/tickets/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        var csv = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("number,subject,", csv.TrimStart((char)0xFEFF));
        Assert.Contains(plain.Number, csv);
        Assert.Contains("\"Normal, virgüllü konu\"", csv);
        Assert.Contains("'=HYPERLINK", csv); // formül etkisizleştirilir
        Assert.DoesNotContain(",=HYPERLINK", csv);
        Assert.DoesNotContain("ÖZEL-İÇ-NOT-METNİ", csv);
        Assert.DoesNotContain("Başka tenant talebi", csv);
        Assert.Contains(formula.Number, csv);

        // Süzgeç liste ekranıyla aynıdır.
        var filtered = await (await manager.GetAsync($"/api/support/tickets/export?number={plain.Number}")).Content.ReadAsStringAsync();
        Assert.Contains(plain.Number, filtered);
        Assert.DoesNotContain(formula.Number, filtered);

        // Yetki: dışa aktarma izni olmayan 403; denetim kaydı yazıldı.
        Assert.Equal(HttpStatusCode.Forbidden, (await lead.GetAsync("/api/support/tickets/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/support/tickets/export")).StatusCode);
        using var scope = factory.OpenScope(s.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.True(await db.AuditLog.CountAsync(a => a.Action == AuditAction.Exported && a.EntityKey == "support.ticket") >= 2);
    }

    // ---- Toplu işlem

    private static async Task<List<BulkTicketResultDto>> BulkAsync(HttpClient client, BulkTicketsRequest request, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PostAsJsonAsync("/api/support/tickets/bulk", request);
        Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync());
        return expected == HttpStatusCode.OK ? (await response.Content.ReadFromJsonAsync<List<BulkTicketResultDto>>())! : [];
    }

    [Fact]
    public async Task Bulk_actions_apply_each_tickets_own_rules_and_report_every_outcome()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var lead = await LoginAsync(s.Lead);
        using var agent = await LoginAsync(s.Agent);
        using var foreign = await LoginAsync(other.Lead);
        var a = await TicketAsync(lead, s, "Toplu A");
        var b = await TicketAsync(lead, s, "Toplu B");
        var foreignTicket = await TicketAsync(foreign, other, "Başka tenant");

        // Atama: kendi tenant'ındakiler atanır; başka tenant'ın ve olmayan talep tek tip NotFound alır; işlem diğerlerini engellemez.
        var results = await BulkAsync(lead, new BulkTicketsRequest("assign", [a.Id, foreignTicket.Id, Guid.NewGuid(), b.Id], OwnerId: s.Agent.Id));
        Assert.Equal([true, false, false, true], results.Select(r => r.Succeeded));
        Assert.Equal(["NotFound", "NotFound"], results.Where(r => !r.Succeeded).Select(r => r.Code));
        Assert.Equal((s.Agent.Id, "Assigned"), ((await GetAsync(lead, a.Id)).OwnerId!.Value, (await GetAsync(lead, a.Id)).Status));
        Assert.Equal("New", (await GetAsync(foreign, foreignTicket.Id)).Status);
        Assert.Contains(await HistoryAsync(lead, a.Id), h => h.Kind == "Assigned");

        // Kapatma: çözülmemiş talep kendi kuralına takılır (409), çözülmüş talep kapanır; sonuçlar talep başına.
        var c = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Toplu C"))));
        var closed = await BulkAsync(lead, new BulkTicketsRequest("close", [a.Id, c.Id]));
        Assert.Equal([false, true], closed.Select(r => r.Succeeded));
        Assert.Equal("Conflict", closed[0].Code);
        Assert.Equal("Closed", (await GetAsync(lead, c.Id)).Status);

        // İptal gerekçe ister (talep başına 422); yetkisiz kullanıcı toplu işlemde de yetkisizdir (her talepte PermissionDenied).
        var noReason = await BulkAsync(lead, new BulkTicketsRequest("cancel", [b.Id]));
        Assert.Equal(("ValidationFailed", false), (noReason.Single().Code, noReason.Single().Succeeded));
        var denied = await BulkAsync(agent, new BulkTicketsRequest("close", [a.Id]));
        Assert.Equal("PermissionDenied", denied.Single().Code);

        // İstek doğrulaması: bilinmeyen eylem, boş liste, üst sınır.
        await BulkAsync(lead, new BulkTicketsRequest("delete", [a.Id]), HttpStatusCode.UnprocessableEntity);
        await BulkAsync(lead, new BulkTicketsRequest("assign", []), HttpStatusCode.UnprocessableEntity);
        await BulkAsync(lead, new BulkTicketsRequest("assign", [.. Enumerable.Range(0, 51).Select(_ => Guid.NewGuid())], OwnerId: s.Agent.Id), HttpStatusCode.UnprocessableEntity);
        using var anonymous = Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/support/tickets/bulk", new BulkTicketsRequest("close", [a.Id]))).StatusCode);
    }

    // ---- Otomatik alındı yanıtı (ADR-0024 §4.12)

    private async Task<List<QueuedEmail>> AcknowledgementMailsAsync(Guid ticketId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.EmailMessages.AsNoTracking().Where(e => e.Reference == $"support.ack:{ticketId}").ToListAsync();
    }

    [Fact]
    public async Task A_new_ticket_is_acknowledged_by_email_when_enabled_and_the_acknowledgement_is_not_a_first_response()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        var address = $"alindi-{Guid.NewGuid():N}@musteri.example.test";

        // Ayar kapalıyken (varsayılan) ne mesaj ne e-posta yazılır.
        var quiet = await TicketAsync(lead, s, "Sessiz", address);
        Assert.Empty(await MessagesAsync(lead, quiet.Id));
        Assert.Empty(await AcknowledgementMailsAsync(quiet.Id));

        // Doğrulama: ayar yalnızca evet/hayır alır.
        var current = (await manager.GetFromJsonAsync<SettingsResponse>("/api/settings"))!;
        var version = current.Settings.FirstOrDefault(x => x.Key == "support.acknowledgement.enabled")?.Version ?? 0;
        var invalid = await manager.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { ["support.acknowledgement.enabled"] = new("belki", version) }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

        await SetSettingAsync(manager, "support.acknowledgement.enabled", "true");
        var ticket = await TicketAsync(lead, s, "Faturam hatalı", address);

        var message = Assert.Single(await MessagesAsync(lead, ticket.Id));
        Assert.Equal(("Public", "Outbound", true, "Queued", (Guid?)null), (message.Visibility, message.Direction, message.IsAutomatic, message.DeliveryStatus, message.AuthorId));
        Assert.Contains(ticket.Number, message.Body);

        var mail = Assert.Single(await AcknowledgementMailsAsync(ticket.Id));
        Assert.Equal((s.Tenant.Id, address, $"[{ticket.Number}] Faturam hatalı"), (mail.TenantId, mail.ToAddress, mail.Subject));
        Assert.Contains(ticket.Number, mail.TextBody);

        // Otomatik yanıt ilk insan yanıtı değildir; personelin yanıtı öyledir.
        Assert.Null((await GetAsync(lead, ticket.Id)).FirstResponseAt);
        await MessageAsync(lead, ticket.Id, "reply", "İnceliyoruz.");
        Assert.NotNull((await GetAsync(lead, ticket.Id)).FirstResponseAt);

        // Alındı otomatik ileti olarak işaretlidir (Auto-Submitted başlığıyla gider); personelin yanıtı değildir.
        Assert.True(mail.AutoGenerated);
        using (var scope = factory.Services.CreateScope())
        {
            var replyMail = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AsNoTracking()
                .SingleAsync(e => e.Reference == $"support.reply:{ticket.Id}");
            Assert.False(replyMail.AutoGenerated);
        }

        // Başvuran e-postası yoksa yanıtlarla aynı alıcı kullanılır (müşterinin e-postası).
        var fallback = await TicketAsync(lead, s, "Telefonla açıldı");
        Assert.Equal("kanal@musteri.example.test", Assert.Single(await AcknowledgementMailsAsync(fallback.Id)).ToAddress);

        // Tekrar sayılan istek (aynı clientKey) ikinci kez alındı göndermez.
        var key = Guid.NewGuid().ToString("N");
        var first = await TicketAsync(lead, s, "Çift tık", address, key);
        var repeat = await lead.PostAsJsonAsync("/api/support/tickets", new SaveTicketRequest(Subject: "Çift tık", PartyId: s.PartyId, ReporterEmail: address, ClientKey: key));
        Assert.NotEqual(HttpStatusCode.Created, repeat.StatusCode);
        Assert.Single(await AcknowledgementMailsAsync(first.Id));
    }

    [Fact]
    public async Task Inbound_tickets_are_acknowledged_and_the_reply_to_the_acknowledgement_joins_the_ticket_while_automatic_mail_gets_none()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var integration = await LoginAsync(s.Integration);
        using var lead = await LoginAsync(s.Lead);
        await SetSettingAsync(manager, "support.acknowledgement.enabled", "true");
        var from = $"gelen-{Guid.NewGuid():N}@musteri.example.test";

        var created = await IngestAsync(integration, Email($"<{Guid.NewGuid():N}@mx.test>", from, "Kargom gelmedi"));
        var ticketId = created.TicketId!.Value;
        var mail = Assert.Single(await AcknowledgementMailsAsync(ticketId));
        Assert.Equal((from, $"[{created.TicketNumber}] Kargom gelmedi"), (mail.ToAddress, mail.Subject));

        // Müşteri alındı e-postasını yanıtlar: konu etiketi talebe eşlenir, yeni talep ve yeni alındı yazılmaz.
        var reply = await IngestAsync(integration, Email($"<{Guid.NewGuid():N}@mx.test>", from, $"Re: {mail.Subject}", "Ek bilgi: sipariş no 42."));
        Assert.Equal(ticketId, reply.TicketId);
        Assert.Single(await AcknowledgementMailsAsync(ticketId));
        var messages = await MessagesAsync(lead, ticketId);
        Assert.Single(messages, m => m.IsAutomatic);
        Assert.Equal(2, messages.Count(m => m.Direction == "Inbound"));

        // Otomatik gelen e-posta talep açmaz; alındı da gitmez (döngü olmaz).
        var robot = $"robot-{Guid.NewGuid():N}@musteri.example.test";
        var ignored = await IngestAsync(integration, Email($"<{Guid.NewGuid():N}@mx.test>", robot, "Ofis dışındayım", autoSubmitted: "auto-replied"));
        Assert.Null(ignored.TicketId);
        using var scope = factory.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailMessages.AnyAsync(e => e.ToAddress == robot));
    }

    [Fact]
    public async Task Acknowledgements_follow_each_tenants_own_setting_and_only_settings_managers_can_switch_them_on()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var viewer = await LoginAsync(s.Viewer);
        using var otherLead = await LoginAsync(other.Lead);
        var address = $"kiraci-{Guid.NewGuid():N}@musteri.example.test";

        // Yetki: ayar yönetme izni olmayan kullanıcı alındı yanıtını açamaz.
        var forbidden = await lead.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { ["support.acknowledgement.enabled"] = new("true", 0) }));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Empty(await AcknowledgementMailsAsync((await TicketAsync(lead, s, "Henüz kapalı", address)).Id));

        await SetSettingAsync(manager, "support.acknowledgement.enabled", "true");
        var ticket = await TicketAsync(lead, s, "Açık", address);
        Assert.Single(await AcknowledgementMailsAsync(ticket.Id));

        // Tenant izolasyonu: öteki firmanın ayarı kapalıdır, onun talebine alındı gitmez; bu firmanın mesajını da göremez.
        var foreign = await TicketAsync(otherLead, other, "Öteki firma", address);
        Assert.Empty(await AcknowledgementMailsAsync(foreign.Id));
        Assert.Empty(await MessagesAsync(otherLead, foreign.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await otherLead.GetAsync($"/api/support/tickets/{ticket.Id}/messages")).StatusCode);

        // Otomatik yanıt müşteriye görünen mesajdır: iç not izni olmayan kullanıcı da görür.
        Assert.True(Assert.Single(await MessagesAsync(viewer, ticket.Id)).IsAutomatic);
    }

    // ---- Anket hatırlatması (ADR-0024 §4.13)

    private async Task<Modulix.Modules.Support.Lifecycle.SlaSchedulerRun> RunJobsAsync(Guid tenantId)
    {
        // Anket bağlantısı genel adres ister; iş, adresi ayarlı host üzerinden çalıştırılır.
        var (run, skipped) = await new SupportJobsRunner(host.Services).RunTenantAsync(tenantId, CancellationToken.None);
        Assert.False(skipped);
        return run!;
    }

    private async Task<List<QueuedEmail>> ReminderMailsAsync(Guid surveyId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.EmailMessages.AsNoTracking().Where(e => e.Reference == $"support.survey-reminder:{surveyId}").ToListAsync();
    }

    private Task AgeSurveyAsync(Guid tenantId, Guid ticketId, int days) =>
        SqlAsync(tenantId, "UPDATE support.Surveys SET QueuedAt = DATEADD(DAY, {1}, SYSDATETIMEOFFSET()) WHERE TicketId = {0}", ticketId, -days);

    [Fact]
    public async Task An_unanswered_survey_is_reminded_once_after_the_configured_days_and_both_links_answer_the_same_survey()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var anonymous = Anonymous();
        await SetSettingAsync(manager, "support.survey.enabled", "true");

        // Doğrulama: gün sayısı yalnızca rakamdır.
        var current = (await manager.GetFromJsonAsync<SettingsResponse>("/api/settings"))!;
        var version = current.Settings.FirstOrDefault(x => x.Key == "support.survey.reminder-days")?.Version ?? 0;
        var invalid = await manager.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { ["support.survey.reminder-days"] = new("üç", version) }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

        var address = $"hatirlat-{Guid.NewGuid():N}@musteri.example.test";
        var ticket = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Hatırlatılacak", address))));
        var (tenantKey, firstToken) = await SurveyLinkAsync(s.Tenant.Id, address);
        var survey = Assert.Single(await SurveysAsync(lead, ticket.Id));
        await AgeSurveyAsync(s.Tenant.Id, ticket.Id, 4);

        // Ayar kapalıyken (varsayılan 0) hatırlatma yazılmaz.
        Assert.Equal(0, (await RunJobsAsync(s.Tenant.Id)).SurveyReminders);

        // Süre dolmadan da yazılmaz.
        await SetSettingAsync(manager, "support.survey.reminder-days", "5");
        Assert.Equal(0, (await RunJobsAsync(s.Tenant.Id)).SurveyReminders);

        await SetSettingAsync(manager, "support.survey.reminder-days", "3");
        Assert.Equal(1, (await RunJobsAsync(s.Tenant.Id)).SurveyReminders);
        var mail = Assert.Single(await ReminderMailsAsync(survey.Id));
        Assert.Equal((s.Tenant.Id, address), (mail.TenantId, mail.ToAddress));
        Assert.Contains(ticket.Number, mail.Subject);
        Assert.NotNull(Assert.Single(await SurveysAsync(lead, ticket.Id)).ReminderQueuedAt);

        // Tek hatırlatma: tekrar ve paralel turlar ikinci e-postayı yazmaz.
        Assert.Equal(0, (await RunJobsAsync(s.Tenant.Id)).SurveyReminders);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => new SupportJobsRunner(host.Services).RunTenantAsync(s.Tenant.Id, CancellationToken.None)));
        Assert.Single(await ReminderMailsAsync(survey.Id));

        // Hatırlatmadaki bağlantı yenidir ama aynı anketi açar; ilk bağlantı da geçerli kalır. Yanıt yine tek kullanımlıdır.
        var match = SurveyLink.Match(mail.TextBody!);
        Assert.True(match.Success, mail.TextBody);
        var secondToken = match.Groups["token"].Value;
        Assert.NotEqual(firstToken, secondToken);
        Assert.Equal(tenantKey, match.Groups["tenant"].Value);
        var view = await (await SurveyAsync(anonymous, tenantKey, "view", new PublicSurveyTokenRequest(firstToken))).Content.ReadFromJsonAsync<PublicSurveyView>();
        Assert.True(view!.CanAnswer);
        Assert.Equal(HttpStatusCode.OK, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(secondToken, 4))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(firstToken, 1))).StatusCode);
        Assert.Equal(("Answered", 4), ((await SurveysAsync(lead, ticket.Id))[0].State, (await SurveysAsync(lead, ticket.Id))[0].Rating));
    }

    [Fact]
    public async Task Survey_reminders_skip_answered_expired_and_reopened_tickets()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var anonymous = Anonymous();
        await SetSettingAsync(manager, "support.survey.enabled", "true");
        await SetSettingAsync(manager, "support.survey.reminder-days", "2");

        async Task<(TicketDto Ticket, string Address)> ResolvedAsync(string subject)
        {
            var address = $"atla-{Guid.NewGuid():N}@musteri.example.test";
            return (await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, subject, address)))), address);
        }

        var answered = await ResolvedAsync("Yanıtlandı");
        var (tenantKey, token) = await SurveyLinkAsync(s.Tenant.Id, answered.Address);
        Assert.Equal(HttpStatusCode.OK, (await SurveyAsync(anonymous, tenantKey, "answer", new PublicSurveyAnswerRequest(token, 5))).StatusCode);

        var expired = await ResolvedAsync("Süresi doldu");
        await SqlAsync(s.Tenant.Id, "UPDATE support.Surveys SET ExpiresAt = DATEADD(DAY, -1, SYSDATETIMEOFFSET()) WHERE TicketId = {0}", expired.Ticket.Id);

        var reopened = await ResolvedAsync("Yeniden açıldı");
        await MessageAsync(lead, reopened.Ticket.Id, "customer-message", "Sorun sürüyor.");
        Assert.Equal("Reopened", (await GetAsync(lead, reopened.Ticket.Id)).Status);

        foreach (var ticket in new[] { answered.Ticket, expired.Ticket, reopened.Ticket })
        {
            await AgeSurveyAsync(s.Tenant.Id, ticket.Id, 3);
        }

        Assert.Equal(0, (await RunJobsAsync(s.Tenant.Id)).SurveyReminders);
        foreach (var ticket in new[] { answered.Ticket, expired.Ticket, reopened.Ticket })
        {
            Assert.Null(Assert.Single(await SurveysAsync(lead, ticket.Id)).ReminderQueuedAt);
        }
    }

    [Fact]
    public async Task Survey_reminders_follow_each_tenants_own_setting_and_the_reminder_link_is_bound_to_its_tenant()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var otherManager = await LoginAsync(other.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var otherLead = await LoginAsync(other.Lead);
        using var anonymous = Anonymous();
        await SetSettingAsync(manager, "support.survey.enabled", "true");
        await SetSettingAsync(otherManager, "support.survey.enabled", "true");

        // Yetki: ayar yönetme izni olmayan kullanıcı hatırlatmayı açamaz.
        var forbidden = await lead.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { ["support.survey.reminder-days"] = new("1", 0) }));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await SetSettingAsync(manager, "support.survey.reminder-days", "1");

        var address = $"kiraci-{Guid.NewGuid():N}@musteri.example.test";
        var mine = await ResolveAsync(lead, await StartAsync(lead, await TakeAsync(lead, await TicketAsync(lead, s, "Bizim", address))));
        var foreign = await ResolveAsync(otherLead, await StartAsync(otherLead, await TakeAsync(otherLead, await TicketAsync(otherLead, other, "Öteki", address))));
        await AgeSurveyAsync(s.Tenant.Id, mine.Id, 2);
        await AgeSurveyAsync(other.Tenant.Id, foreign.Id, 2);

        // Tenant izolasyonu: öteki firmanın ayarı kapalıdır; kendi turunda da bu firmanın turunda da hatırlatılmaz.
        Assert.Equal(1, (await RunJobsAsync(s.Tenant.Id)).SurveyReminders);
        Assert.Equal(0, (await RunJobsAsync(other.Tenant.Id)).SurveyReminders);
        var foreignSurvey = Assert.Single(await SurveysAsync(otherLead, foreign.Id));
        Assert.Null(foreignSurvey.ReminderQueuedAt);
        Assert.Empty(await ReminderMailsAsync(foreignSurvey.Id));

        // Hatırlatma bağlantısı yalnızca kendi firmasının adresinde çalışır.
        var mail = Assert.Single(await ReminderMailsAsync(Assert.Single(await SurveysAsync(lead, mine.Id)).Id));
        var token = SurveyLink.Match(mail.TextBody!).Groups["token"].Value;
        Assert.Equal(HttpStatusCode.OK, (await SurveyAsync(anonymous, s.Tenant.Id.ToString("N"), "view", new PublicSurveyTokenRequest(token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SurveyAsync(anonymous, other.Tenant.Id.ToString("N"), "view", new PublicSurveyTokenRequest(token))).StatusCode);

        // Öteki firma bu firmanın anketini göremez.
        Assert.Equal(HttpStatusCode.NotFound, (await otherLead.GetAsync($"/api/support/tickets/{mine.Id}/surveys")).StatusCode);
    }

    // ---- Ekler ortak dosya deposunda (ADR-0024 §4.14, ADR-0040 K9)

    private static Task<byte[]> DownloadAsync(HttpClient client, Guid ticketId, Guid attachmentId) =>
        client.GetByteArrayAsync($"/api/support/tickets/{ticketId}/attachments/{attachmentId}/file");

    private async Task<(Guid? FileId, int ContentBytes)> StorageOfAsync(Guid tenantId, Guid attachmentId)
    {
        var fileId = await factory.ScalarAsync<string>(tenantId, "SELECT CONVERT(nvarchar(36), FileId) FROM support.Attachments WHERE Id = @id", ("@id", attachmentId));
        var bytes = await factory.ScalarAsync<int>(tenantId, "SELECT CAST(DATALENGTH(Content) AS int) FROM support.Attachments WHERE Id = @id", ("@id", attachmentId));
        return (fileId is null ? null : Guid.Parse(fileId), bytes);
    }

    /// <summary>Eki, taşımadan önceki haline çevirir: içerik satırda, dosya kimliği boş.</summary>
    private Task MakeLegacyAsync(Guid tenantId, Guid attachmentId, byte[] content) =>
        SqlAsync(tenantId, "UPDATE support.Attachments SET FileId = NULL, Content = {1} WHERE Id = {0}", attachmentId, content);

    [Fact]
    public async Task New_attachments_are_stored_in_the_file_store_as_module_owned_files_that_generic_file_endpoints_never_expose()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var lead = await LoginAsync(s.Lead);
        using var viewer = await LoginAsync(s.Viewer);
        var ticket = await TicketAsync(lead, s);
        var reply = await MessageAsync(lead, ticket.Id, "reply", "Ek gönderiyorum.");
        var note = await MessageAsync(lead, ticket.Id, "note", "İç değerlendirme ektedir.");
        var secret = Encoding.ASCII.GetBytes("%PDF-1.4\nic not eki\n%%EOF");

        var open = await UploadOkAsync(lead, ticket.Id, reply.Id, "yanit.pdf", Pdf);
        var hidden = await UploadOkAsync(lead, ticket.Id, note.Id, "ic-not.pdf", secret);

        // İçerik satırda değil depodadır; indirme aynı baytları verir.
        var (fileId, contentBytes) = await StorageOfAsync(s.Tenant.Id, hidden.Id);
        Assert.NotNull(fileId);
        Assert.Equal(0, contentBytes);
        Assert.Equal(Pdf, await DownloadAsync(lead, ticket.Id, open.Id));
        Assert.Equal(secret, await DownloadAsync(lead, ticket.Id, hidden.Id));

        // Yetki: iç not izni olmayan kullanıcı iç not ekini destek uçlarından göremez ve indiremez (kural değişmedi).
        Assert.Equal(open.Id, Assert.Single(await AttachmentsAsync(viewer, ticket.Id)).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/support/tickets/{ticket.Id}/attachments/{hidden.Id}/file")).StatusCode);

        // Genel dosya uçları talebin eklerini hiç göstermez: ne talebi okuyabilen kullanıcıya ne tam yetkili yöneticiye.
        foreach (var client in new[] { viewer, manager })
        {
            Assert.Empty((await client.GetFromJsonAsync<List<Modulix.Shared.Files.StoredFileDto>>($"/api/files?entityKey=support.ticket&recordId={ticket.Id}"))!);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/files/{fileId}/content")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/files/{fileId}?version=1")).StatusCode);
        }

        // Doğrulama kuralları değişmedi: aynı içerik aynı mesaja ikinci kez eklenemez, geçersiz tür reddedilir.
        Assert.Equal(HttpStatusCode.Conflict, (await UploadAsync(lead, ticket.Id, reply.Id, "kopya.pdf", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(lead, ticket.Id, reply.Id, "betik.exe", Pdf)).StatusCode);
    }

    [Fact]
    public async Task Legacy_attachments_stay_downloadable_and_the_job_moves_them_to_the_file_store_once_per_tenant()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var lead = await LoginAsync(s.Lead);
        using var otherLead = await LoginAsync(other.Lead);

        async Task<(TicketDto Ticket, AttachmentDto Attachment)> LegacyAsync(HttpClient client, Setup setup)
        {
            var ticket = await TicketAsync(client, setup);
            var reply = await MessageAsync(client, ticket.Id, "reply", "Eski ek.");
            var attachment = await UploadOkAsync(client, ticket.Id, reply.Id, "eski.pdf", Pdf);
            await MakeLegacyAsync(setup.Tenant.Id, attachment.Id, Pdf);
            return (ticket, attachment);
        }

        var mine = await LegacyAsync(lead, s);
        var foreign = await LegacyAsync(otherLead, other);

        // Taşınmamış ek satırdaki içerikten indirilmeye devam eder.
        Assert.Equal((null, Pdf.Length), await StorageOfAsync(s.Tenant.Id, mine.Attachment.Id));
        Assert.Equal(Pdf, await DownloadAsync(lead, mine.Ticket.Id, mine.Attachment.Id));

        // İş yalnızca kendi tenant'ının eklerini taşır; eski içerik bu sürümde silinmez (önceki sürüm onu okur).
        Assert.Equal(1, (await RunJobsAsync(s.Tenant.Id)).AttachmentsMoved);
        var (fileId, contentBytes) = await StorageOfAsync(s.Tenant.Id, mine.Attachment.Id);
        Assert.NotNull(fileId);
        Assert.Equal(Pdf.Length, contentBytes);
        Assert.Equal(Pdf, await DownloadAsync(lead, mine.Ticket.Id, mine.Attachment.Id));
        Assert.Null((await StorageOfAsync(other.Tenant.Id, foreign.Attachment.Id)).FileId);

        // Tekrar çalıştırma ikinci kez taşımaz.
        Assert.Equal(0, (await RunJobsAsync(s.Tenant.Id)).AttachmentsMoved);
        Assert.Equal(fileId, (await StorageOfAsync(s.Tenant.Id, mine.Attachment.Id)).FileId);

        // Tenant izolasyonu: öteki firma bu eki ne destek ucundan ne genel dosya ucundan indirebilir; kendi turu kendi ekini taşır.
        Assert.Equal(HttpStatusCode.NotFound, (await otherLead.GetAsync($"/api/support/tickets/{mine.Ticket.Id}/attachments/{mine.Attachment.Id}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherLead.GetAsync($"/api/files/{fileId}/content")).StatusCode);
        Assert.Equal(1, (await RunJobsAsync(other.Tenant.Id)).AttachmentsMoved);
        Assert.Equal(Pdf, await DownloadAsync(otherLead, foreign.Ticket.Id, foreign.Attachment.Id));
    }

    private sealed record RecordPage(int TotalCount);
}
