using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Files;
using Modulix.Core.Imports;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Files;
using Modulix.Shared.Imports;
using Modulix.Shared.Settings;
using Modulix.Shared.Templates;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sahte <c>clamd</c>: <c>zINSTREAM</c> okur ve yanıtı içerikteki işarete göre verir (zararlı, hata, yarım yanıt, yanıtsız; işaret yoksa temiz).
/// Gelen her akış saklanır; testler "tarayıcıya gitti mi" sorusunu buradan sorar.
/// </summary>
internal sealed class FakeClamd
{
    public const string Infected = "SANAL-ZARARLI";
    public const string Error = "SANAL-HATA";
    public const string Partial = "SANAL-YARIM";
    public const string Silent = "SANAL-SESSIZ";
    public const string Signature = "Eicar-Sanal-Imza";

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);

    private FakeClamd()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    private int connections;

    public int Port { get; }

    /// <summary>Kabul edilen bağlantı sayısı; akış yarıda kalsa bile artar.</summary>
    public int Connections => Volatile.Read(ref connections);

    public ConcurrentBag<byte[]> Streams { get; } = [];

    public static FakeClamd Start() => new();

    /// <summary>Dinleyeni olmayan bir port: tarayıcıya ulaşılamıyor.</summary>
    public static int ClosedPort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public static WebApplicationFactory<Program> Host(ModulixApiFactory factory, string key, int port, string onUnavailable = "Reject", int timeoutSeconds = 20) =>
        factory.SharedHost(key, builder => builder
            .UseSetting("Storage:Scan:Provider", "ClamAv")
            .UseSetting("Storage:Scan:Host", "127.0.0.1")
            .UseSetting("Storage:Scan:Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .UseSetting("Storage:Scan:TimeoutSeconds", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .UseSetting("Storage:Scan:OnUnavailable", onUnavailable)
            .UseSetting("App:PublicUrl", "https://app.modulix.test"));

    public static async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, string email)
    {
        HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client = await listener.AcceptTcpClientAsync();
            Interlocked.Increment(ref connections);
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                byte[] command = new byte[10];
                await stream.ReadExactlyAsync(command);
                Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(command));

                using MemoryStream content = new();
                byte[] length = new byte[4];
                while (true)
                {
                    await stream.ReadExactlyAsync(length);
                    int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(length);
                    if (size == 0)
                    {
                        break;
                    }

                    byte[] chunk = new byte[size];
                    await stream.ReadExactlyAsync(chunk);
                    content.Write(chunk);
                }

                byte[] bytes = content.ToArray();
                Streams.Add(bytes);
                string text = Encoding.ASCII.GetString(bytes);
                if (text.Contains(Silent, StringComparison.Ordinal))
                {
                    await Task.Delay(TimeSpan.FromSeconds(30));
                    return;
                }

                string reply = text.Contains(Infected, StringComparison.Ordinal) ? $"stream: {Signature} FOUND\0"
                    : text.Contains(Error, StringComparison.Ordinal) ? "stream: Can't allocate memory ERROR\0"
                    : text.Contains(Partial, StringComparison.Ordinal) ? "stream: OK"
                    : "stream: OK\0";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
            }
            catch (IOException)
            {
                // İstemci bağlantıyı kapattı.
            }
        }
    }
}

/// <summary>
/// ADR-0040 K3: yüklemede zararlı içerik taraması (genel dosya uçları, firma logosu, içe aktarma dosyası, sistem üretimi belge, ayar doğrulaması). Destek eki
/// <see cref="SupportChannelTests"/>, e-posta şablonu eki <see cref="EmailTemplateUseTests"/> içindedir.
/// </summary>
public sealed class FileScanTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Url = "/api/files";
    private const string Entity = "crm.company";

    private static readonly FakeClamd Clamd = FakeClamd.Start();

    private sealed record Setup(Tenant Tenant, string Email, HttpClient Client, CompanyDto Company);

    private WebApplicationFactory<Program> Scanning => FakeClamd.Host(factory, "scan", Clamd.Port);

    private static byte[] Pdf(string marker = "") => Encoding.ASCII.GetBytes($"%PDF-1.7\n{marker} {Guid.NewGuid():N}\n%%EOF");

    private async Task<Setup> StartAsync(WebApplicationFactory<Program> host)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, CompaniesWrite], RecordScope.All, user);
        var client = await FakeClamd.LoginAsync(host, user.Email!);
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Tarama Ltd. {Guid.NewGuid():N}"[..24]));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return new Setup(tenant, user.Email!, client, (await response.Content.ReadFromJsonAsync<CompanyDto>())!);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Guid recordId, byte[] content, string fileName = "belge.pdf")
    {
        ByteArrayContent file = new(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using MultipartFormDataContent form = new()
        {
            { new StringContent(Entity), "entityKey" },
            { new StringContent(recordId.ToString()), "recordId" },
            { file, "file", fileName },
        };
        return await client.PostAsync(Url, form);
    }

    private static async Task<StoredFileDto> UploadOkAsync(HttpClient client, Guid recordId, byte[] content)
    {
        var response = await PostAsync(client, recordId, content);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<StoredFileDto>())!;
    }

    private static Task<List<StoredFileDto>> ListAsync(HttpClient client, Guid recordId) =>
        client.GetFromJsonAsync<List<StoredFileDto>>($"{Url}?entityKey={Entity}&recordId={recordId}")!;

    private int BlobCount(Guid tenantId) =>
        Directory.Exists(factory.BlobRoot)
            ? Directory.EnumerateFiles(factory.BlobRoot, "*", SearchOption.AllDirectories)
                .Count(path => path.Contains(tenantId.ToString("N"), StringComparison.OrdinalIgnoreCase) || path.Contains(tenantId.ToString(), StringComparison.OrdinalIgnoreCase))
            : 0;

    private Task<int> RejectionCountAsync(Guid tenantId) =>
        factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.AuditLog WHERE EntityKey = 'core.file' AND Action = 24");

    private Task<int> FileRowCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.StoredFiles");

    [Fact]
    public async Task With_scanning_disabled_files_are_stored_as_not_scanned_without_contacting_the_scanner()
    {
        var host = factory.SharedHost("scan-none", builder => builder
            .UseSetting("Storage:Scan:Provider", "None")
            .UseSetting("Storage:Scan:Host", "127.0.0.1")
            .UseSetting("Storage:Scan:Port", Clamd.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var s = await StartAsync(host);
        var content = Pdf(FakeClamd.Infected);

        var file = await UploadOkAsync(s.Client, s.Company.Id, content);

        Assert.Equal("NotScanned", file.ScanStatus);
        Assert.DoesNotContain(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(content));
    }

    [Fact]
    public async Task A_clean_file_is_stored_as_clean_and_the_whole_content_is_scanned_in_chunks()
    {
        var s = await StartAsync(Scanning);
        byte[] content = [.. Pdf(), .. new byte[200 * 1024]];

        var file = await UploadOkAsync(s.Client, s.Company.Id, content);

        Assert.Equal("Clean", file.ScanStatus);
        Assert.Equal(1, BlobCount(s.Tenant.Id));
        Assert.Equal("Clean", Assert.Single(await ListAsync(s.Client, s.Company.Id)).ScanStatus);
        Assert.Contains(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(content));
        Assert.Equal(content, await s.Client.GetByteArrayAsync($"{Url}/{file.Id}/content"));
    }

    [Fact]
    public async Task An_infected_file_is_rejected_nothing_is_stored_and_the_rejection_is_audited_once()
    {
        var s = await StartAsync(Scanning);

        var response = await PostAsync(s.Client, s.Company.Id, Pdf(FakeClamd.Infected), "zararli-ek.pdf");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"file\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeClamd.Signature, body, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.Ordinal);
        Assert.Equal(0, BlobCount(s.Tenant.Id));
        Assert.Equal(0, await FileRowCountAsync(s.Tenant.Id));
        Assert.Equal(1, await RejectionCountAsync(s.Tenant.Id));
        var changes = await factory.ScalarAsync<string>(s.Tenant.Id, "SELECT CONVERT(nvarchar(max), Changes) FROM core.AuditLog WHERE EntityKey = 'core.file' AND Action = 24");
        Assert.Contains(FakeClamd.Signature, changes, StringComparison.Ordinal);
        Assert.Contains("zararli-ek.pdf", changes, StringComparison.Ordinal);
        Assert.Contains(s.Company.Id.ToString(), changes, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FakeClamd.Error)]
    [InlineData(FakeClamd.Partial)]
    [InlineData(FakeClamd.Silent)]
    public async Task An_unusable_scanner_answer_is_never_clean(string marker)
    {
        var host = FakeClamd.Host(factory, "scan-short", Clamd.Port, timeoutSeconds: 2);
        var s = await StartAsync(host);
        var watch = Stopwatch.StartNew();

        var response = await PostAsync(s.Client, s.Company.Id, Pdf(marker));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        Assert.Equal(0, BlobCount(s.Tenant.Id));
        Assert.Equal(0, await FileRowCountAsync(s.Tenant.Id));
        Assert.Equal(0, await RejectionCountAsync(s.Tenant.Id));
    }

    [Fact]
    public async Task An_unreachable_scanner_rejects_by_default_and_accepts_as_not_scanned_when_allowed()
    {
        int port = FakeClamd.ClosedPort();
        var reject = await StartAsync(FakeClamd.Host(factory, "scan-down", port));
        var response = await PostAsync(reject.Client, reject.Company.Id, Pdf());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.DoesNotContain("127.0.0.1", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, BlobCount(reject.Tenant.Id));
        Assert.Equal(0, await FileRowCountAsync(reject.Tenant.Id));

        var allow = await StartAsync(FakeClamd.Host(factory, "scan-down-allow", port, onUnavailable: "Allow"));
        Assert.Equal("NotScanned", (await UploadOkAsync(allow.Client, allow.Company.Id, Pdf())).ScanStatus);
    }

    [Theory]
    [InlineData("stream: OK\0", FileScanVerdict.Unavailable, "gönderim yarıda kesildi")]
    [InlineData("stream: Eicar-Sanal-Imza FOUND\0", FileScanVerdict.Infected, FakeClamd.Signature)]
    public async Task A_reply_to_an_interrupted_stream_is_trusted_only_when_it_reports_a_finding(string reply, FileScanVerdict verdict, string detail)
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = ReplyEarlyAsync(listener, reply);
        var scanner = FakeClamd.Host(factory, $"scan-interrupted-{verdict}", port).Services.GetRequiredService<IFileScanner>();

        // Soket arabelleklerine sığmayacak kadar büyük: sunucu okumayı bırakıp bağlantıyı kestiğinde gönderim kesin olarak sürüyordur.
        FileScanResult result = await scanner.ScanAsync(new byte[64 * 1024 * 1024], CancellationToken.None);
        await server;

        Assert.Equal(new FileScanResult(verdict, detail), result);
    }

    /// <summary>Komutu okur, akışın sonunu beklemeden yanıtlar ve okunmamış veri varken bağlantıyı sıfırlar (gönderim hata alır).</summary>
    private static async Task ReplyEarlyAsync(TcpListener listener, string reply)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        await stream.ReadExactlyAsync(new byte[10]);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        client.Client.LingerState = new LingerOption(true, 0);
    }

    [Fact]
    public async Task Unauthorised_requests_never_reach_the_scanner()
    {
        var s = await StartAsync(Scanning);
        var reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [CompaniesRead], RecordScope.All, reader);
        var own = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [CompaniesRead, CompaniesWrite], RecordScope.Own, own);
        using var readerClient = await FakeClamd.LoginAsync(Scanning, reader.Email!);
        using var ownClient = await FakeClamd.LoginAsync(Scanning, own.Email!);
        using var anonymous = Scanning.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var content = Pdf();

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(readerClient, s.Company.Id, content)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(ownClient, s.Company.Id, content)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(anonymous, s.Company.Id, content)).StatusCode);
        Assert.DoesNotContain(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(content));
    }

    [Fact]
    public async Task Another_tenant_cannot_upload_to_or_see_the_files_and_rejections()
    {
        var a = await StartAsync(Scanning);
        var b = await StartAsync(Scanning);
        var clean = await UploadOkAsync(a.Client, a.Company.Id, Pdf());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(a.Client, a.Company.Id, Pdf(FakeClamd.Infected))).StatusCode);
        var content = Pdf();

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(b.Client, a.Company.Id, content)).StatusCode);

        Assert.DoesNotContain(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(content));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Url}/{clean.Id}/content")).StatusCode);
        Assert.Equal(0, await RejectionCountAsync(b.Tenant.Id));
        Assert.Equal(1, await RejectionCountAsync(a.Tenant.Id));
    }

    [Fact]
    public async Task A_read_only_license_blocks_the_upload_before_scanning()
    {
        var s = await StartAsync(Scanning);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        var content = Pdf();

        // Yetki önbelleği bu sunucunun; süre değişikliği doğrudan SQL ile yapıldığı için yeni oturumla sorulur.
        using var client = await FakeClamd.LoginAsync(Scanning, s.Email);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, s.Company.Id, content)).StatusCode);
        Assert.DoesNotContain(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(content));
    }

    [Fact]
    public async Task A_generated_document_is_attached_even_when_the_scanner_is_unreachable()
    {
        var host = FakeClamd.Host(factory, "scan-down", FakeClamd.ClosedPort());
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using var client = await FakeClamd.LoginAsync(host, admin.Email!);
        var company = await CreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Belge Firması"));
        var opportunity = await CreatedAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Depo projesi", company.Id));
        var template = await CreatedAsync<DocumentTemplateDto>(client, "/api/templates/documents", new SaveDocumentTemplateRequest(
            "Mektup", CrmModule.Entities.Opportunity, null, "Organization", null, "Active", [new DocumentTemplateTextDto("tr", "<p>{{alan.title}}</p>", null)]));

        var response = await client.PostAsJsonAsync($"/api/templates/documents/{template.Id}/generate", new GenerateDocumentRequest(opportunity.Id, Attach: true));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var files = await client.GetFromJsonAsync<List<StoredFileDto>>($"{Url}?entityKey={CrmModule.Entities.Opportunity}&recordId={opportunity.Id}");
        Assert.Equal("NotScanned", Assert.Single(files!).ScanStatus);
    }

    [Theory]
    [InlineData("ClamAv", "", "Storage:Scan:Host")]
    [InlineData("Baska", "localhost", "Storage:Scan:Provider")]
    [InlineData("7", "localhost", "Storage:Scan:Provider")]
    public void Invalid_scan_settings_stop_the_application_at_startup(string provider, string host, string expected)
    {
        using var broken = factory.WithWebHostBuilder(builder => builder
            .UseSetting("Storage:Scan:Provider", provider)
            .UseSetting("Storage:Scan:Host", host));

        var error = Assert.ThrowsAny<Exception>(() => broken.CreateClient());

        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clean_logo_and_a_clean_import_file_are_scanned_and_accepted()
    {
        var s = await StartUploaderAsync(Scanning);
        byte[] logo = Logo();
        byte[] csv = Csv("Temiz");

        var saved = await PutLogoAsync(s.Client, logo);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        Assert.Equal(logo, await s.Client.GetByteArrayAsync("/api/settings/logo"));
        await ImportOkAsync(s.Client, "/api/imports/preview", csv);
        await ImportOkAsync(s.Client, "/api/imports", csv);

        Assert.Contains(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(logo));
        Assert.Equal(2, Clamd.Streams.Count(sent => sent.AsSpan().SequenceEqual(csv)));
    }

    [Fact]
    public async Task An_infected_logo_keeps_the_previous_one_and_only_the_rejection_is_audited()
    {
        var a = await StartUploaderAsync(Scanning);
        var b = await StartUploaderAsync(Scanning);
        byte[] first = Logo();
        byte[] other = Logo();
        Assert.Equal(HttpStatusCode.OK, (await PutLogoAsync(a.Client, first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutLogoAsync(b.Client, other)).StatusCode);
        long version = await LogoVersionAsync(a.Client);
        int audited = await TenantAuditCountAsync(a.TenantId);

        var response = await PutLogoAsync(a.Client, Logo(FakeClamd.Infected));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"logo\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeClamd.Signature, body, StringComparison.Ordinal);
        Assert.Equal(first, await a.Client.GetByteArrayAsync("/api/settings/logo"));
        Assert.Equal(version, await LogoVersionAsync(a.Client));
        Assert.Equal(audited, await TenantAuditCountAsync(a.TenantId));
        Assert.Equal(1, await RejectionCountAsync(a.TenantId));

        // Başka firmanın logosu ve denetimi etkilenmez.
        Assert.Equal(0, await RejectionCountAsync(b.TenantId));
        Assert.Equal(other, await b.Client.GetByteArrayAsync("/api/settings/logo"));
    }

    [Theory]
    [InlineData("/api/imports/preview")]
    [InlineData("/api/imports")]
    public async Task An_infected_import_file_starts_no_run_and_writes_nothing(string url)
    {
        var s = await StartUploaderAsync(Scanning);

        var response = await ImportAsync(s.Client, url, Csv(FakeClamd.Infected));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("\"file\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal((0, 0), await ImportCountsAsync(s.TenantId));
        Assert.Equal(1, await RejectionCountAsync(s.TenantId));
    }

    [Fact]
    public async Task Unscannable_logo_and_import_files_follow_the_unavailable_policy()
    {
        int port = FakeClamd.ClosedPort();
        var reject = await StartUploaderAsync(FakeClamd.Host(factory, "scan-down", port));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PutLogoAsync(reject.Client, Logo())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reject.Client.GetAsync("/api/settings/logo")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ImportAsync(reject.Client, "/api/imports", Csv("Kapali"))).StatusCode);
        Assert.Equal((0, 0), await ImportCountsAsync(reject.TenantId));
        Assert.Equal(0, await RejectionCountAsync(reject.TenantId));

        var allow = await StartUploaderAsync(FakeClamd.Host(factory, "scan-down-allow", port, onUnavailable: "Allow"));
        Assert.Equal(HttpStatusCode.OK, (await PutLogoAsync(allow.Client, Logo())).StatusCode);
        await ImportOkAsync(allow.Client, "/api/imports", Csv("Acik"));
    }

    [Fact]
    public async Task Unauthorised_or_read_only_logo_and_import_requests_never_reach_the_scanner()
    {
        var s = await StartUploaderAsync(Scanning);
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var reader = await factory.CreateUserAsync(tenant);
        var noCreate = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ReadImports, LeadsRead], RecordScope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [RunImports, LeadsRead], RecordScope.All, noCreate);
        using var readerClient = await FakeClamd.LoginAsync(Scanning, reader.Email!);
        using var noCreateClient = await FakeClamd.LoginAsync(Scanning, noCreate.Email!);
        byte[] logo = Logo();
        byte[] csv = Csv("Yetkisiz");

        Assert.Equal(HttpStatusCode.Forbidden, (await PutLogoAsync(readerClient, logo)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ImportAsync(readerClient, "/api/imports", csv)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ImportAsync(noCreateClient, "/api/imports/preview", csv)).StatusCode);

        // Salt okunur modülün türü içe aktarılamaz.
        await factory.SetEntitlementEndAsync(s.TenantId, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        using var expired = await FakeClamd.LoginAsync(Scanning, s.Email);
        Assert.Equal(HttpStatusCode.NotFound, (await ImportAsync(expired, "/api/imports", csv)).StatusCode);

        Assert.DoesNotContain(Clamd.Streams, sent => sent.AsSpan().SequenceEqual(logo) || sent.AsSpan().SequenceEqual(csv));
    }

    private sealed record Uploader(Guid TenantId, string Email, HttpClient Client);

    private async Task<Uploader> StartUploaderAsync(WebApplicationFactory<Program> host)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ManageSettings, RunImports, LeadsRead, LeadsCreate], RecordScope.All, user);
        return new Uploader(tenant.Id, user.Email!, await FakeClamd.LoginAsync(host, user.Email!));
    }

    private static byte[] Logo(string marker = "") =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.ASCII.GetBytes($"{marker} {Guid.NewGuid():N}")];

    private static byte[] Csv(string marker) => Encoding.UTF8.GetBytes($"Konu;Soyad\r\n{marker} {Guid.NewGuid():N};Kaya\r\n");

    private static Task<HttpResponseMessage> PutLogoAsync(HttpClient client, byte[] data)
    {
        ByteArrayContent content = new(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return client.PutAsync("/api/settings/logo", content);
    }

    private static Task<HttpResponseMessage> ImportAsync(HttpClient client, string url, byte[] csv) =>
        client.PostAsync($"{url}?entityKey={CrmModule.Entities.Lead}&fileName=liste.csv", new ByteArrayContent(csv));

    private static async Task ImportOkAsync(HttpClient client, string url, byte[] csv)
    {
        var response = await ImportAsync(client, url, csv);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var detail = (await response.Content.ReadFromJsonAsync<ImportRunDetailDto>())!;

        // Koşu bitmeden ikincisi başlatılamaz (firma başına tek koşu).
        for (var attempt = 0; detail.Run.Status is "Pending" or "Running"; attempt++)
        {
            Assert.True(attempt < 1200, "İçe aktarma bitmedi.");
            await Task.Delay(100);
            detail = (await client.GetFromJsonAsync<ImportRunDetailDto>($"/api/imports/{detail.Run.Id}"))!;
        }
    }

    private async Task<(int Runs, int Leads)> ImportCountsAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return (await db.Set<ImportRun>().CountAsync(), await db.Set<Lead>().CountAsync());
    }

    private static async Task<long> LogoVersionAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Logo!.Version;

    private Task<int> TenantAuditCountAsync(Guid tenantId) =>
        factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.AuditLog WHERE EntityKey = 'core.tenant'");

    private static async Task<T> CreatedAsync<T>(HttpClient client, string path, object body)
    {
        var response = await client.PostAsJsonAsync(path, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
