using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Api.Jobs;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Files;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Contracts.Lifecycle;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Files;
using Modulix.Shared.Records;
using static Modulix.Modules.Contracts.ContractsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0040 K3/K7: imza dosyası ve taahhüt kanıtı ortak dosya deposunda. Yeni yükleme zararlı içerik taramasından geçer; eski satırlar sütundan okunur
/// ve <c>contracts.document-move</c> işiyle taranmadan taşınır.
/// </summary>
public sealed class ContractEvidenceStorageTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Contracts = "/api/contracts/contracts";
    private const string Commitments = "/api/contracts/commitments";

    private static readonly FakeClamd Clamd = FakeClamd.Start();

    private static readonly CapturingLoggerProvider MissingContentLogs = new();

    private WebApplicationFactory<Program> Scanning => FakeClamd.Host(factory, "contract-evidence-scan", Clamd.Port);

    [Fact]
    public async Task New_uploads_are_stored_in_the_file_store_as_module_owned_files()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var signatureBytes = Pdf("imza");
        var commitmentBytes = Pdf("kanit");

        var signatureFile = await SignOkAsync(admin, signature, signatureBytes);
        var commitmentFile = await CompleteOkAsync(admin, commitment, commitmentBytes);

        foreach (var (table, id, url, bytes) in new[]
        {
            (SignatureTable, signatureFile, SignatureUrl(signature, signatureFile), signatureBytes),
            (CommitmentTable, commitmentFile, CommitmentUrl(commitment, commitmentFile), commitmentBytes),
        })
        {
            var (fileId, contentBytes) = await StorageOfAsync(s.TenantId, table, id);
            Assert.NotNull(fileId);
            Assert.Equal(0, contentBytes);
            Assert.Equal("ModuleOwned|NotScanned|contracts.contract", await StoredFileAsync(s.TenantId, fileId!.Value));
            Assert.Equal(Sha(bytes), await factory.ScalarAsync<string>(s.TenantId, $"SELECT Sha256 FROM {table} WHERE Id = @id", ("@id", id)));
            Assert.Equal(bytes, await admin.GetByteArrayAsync(url));

            // Genel dosya uçları bu dosyaları kayıtta tam yetkili kullanıcıya bile göstermez.
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/files/{fileId}/content")).StatusCode);
        }

        Assert.Equal(2, await StoredFileCountAsync(s.TenantId));
        Assert.Empty((await admin.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=contracts.contract&recordId={signature.ContractId}"))!);
    }

    [Fact]
    public async Task Legacy_rows_stay_downloadable_and_the_job_moves_them_once_per_tenant()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        using var otherAdmin = await LoginAsync(factory, other.Admin);
        var mine = await LegacyAsync(admin, s);
        var foreign = await LegacyAsync(otherAdmin, other);

        Assert.Equal(mine.SignatureBytes, await admin.GetByteArrayAsync(mine.SignatureUrl));
        Assert.Equal(mine.CommitmentBytes, await admin.GetByteArrayAsync(mine.CommitmentUrl));

        // İş yalnızca kendi tenant'ının satırlarını taşır; eski içerik sütunu durur.
        var run = await MoveAsync(s.TenantId);
        Assert.Equal((2, 0, 0), (run.EvidenceMoved, run.EvidenceFailed, run.EvidenceOversized));
        foreach (var (table, id, bytes) in new[] { (SignatureTable, mine.SignatureFileId, mine.SignatureBytes), (CommitmentTable, mine.CommitmentFileId, mine.CommitmentBytes) })
        {
            var (fileId, contentBytes) = await StorageOfAsync(s.TenantId, table, id);
            Assert.NotNull(fileId);
            Assert.Equal(bytes.Length, contentBytes);
            Assert.Equal("ModuleOwned|NotScanned|contracts.contract", await StoredFileAsync(s.TenantId, fileId!.Value));
        }

        Assert.Null((await StorageOfAsync(other.TenantId, SignatureTable, foreign.SignatureFileId)).FileId);
        Assert.Null((await StorageOfAsync(other.TenantId, CommitmentTable, foreign.CommitmentFileId)).FileId);
        Assert.Equal(mine.SignatureBytes, await admin.GetByteArrayAsync(mine.SignatureUrl));
        Assert.Equal(mine.CommitmentBytes, await admin.GetByteArrayAsync(mine.CommitmentUrl));

        // Tekrar çalıştırma ikinci kez taşımaz.
        Assert.Equal(0, (await MoveAsync(s.TenantId)).EvidenceMoved);
        Assert.Equal(2, await StoredFileCountAsync(s.TenantId));

        // Öteki firma bu dosyaları hiçbir yoldan alamaz.
        var (movedFileId, _) = await StorageOfAsync(s.TenantId, SignatureTable, mine.SignatureFileId);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync(mine.SignatureUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync(mine.CommitmentUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/files/{movedFileId}/content")).StatusCode);
        Assert.Equal(2, (await MoveAsync(other.TenantId)).EvidenceMoved);
        Assert.Equal(foreign.SignatureBytes, await otherAdmin.GetByteArrayAsync(foreign.SignatureUrl));
    }

    [Fact]
    public async Task Rows_above_the_upload_limit_or_without_content_do_not_stop_the_others()
    {
        var host = factory.SharedHost("contract-evidence-small-limit", builder => builder.UseSetting("Storage:MaxFileBytes", "1024"));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var big = await LegacyAsync(admin, s, padding: 2000);
        var small = await LegacyAsync(admin, s);
        var empty = await LegacyAsync(admin, s);
        await SqlAsync(s.TenantId, "UPDATE contracts.ContractSignatureFiles SET Content = 0x WHERE Id = {0}", empty.SignatureFileId);

        var run = await MoveAsync(s.TenantId, host);

        Assert.Equal((3, 1, 2), (run.EvidenceMoved, run.EvidenceFailed, run.EvidenceOversized));
        Assert.Null((await StorageOfAsync(s.TenantId, SignatureTable, big.SignatureFileId)).FileId);
        Assert.Null((await StorageOfAsync(s.TenantId, CommitmentTable, big.CommitmentFileId)).FileId);
        Assert.Null((await StorageOfAsync(s.TenantId, SignatureTable, empty.SignatureFileId)).FileId);
        Assert.NotNull((await StorageOfAsync(s.TenantId, CommitmentTable, empty.CommitmentFileId)).FileId);
        Assert.NotNull((await StorageOfAsync(s.TenantId, SignatureTable, small.SignatureFileId)).FileId);
        Assert.NotNull((await StorageOfAsync(s.TenantId, CommitmentTable, small.CommitmentFileId)).FileId);

        // Taşınmayan büyük dosya sütundan okunmayı sürdürür.
        using var limited = await LoginAsync(host, s.Admin);
        Assert.Equal(big.SignatureBytes, await limited.GetByteArrayAsync(big.SignatureUrl));
        Assert.Equal(big.CommitmentBytes, await limited.GetByteArrayAsync(big.CommitmentUrl));
    }

    [Fact]
    public async Task Uploads_above_the_storage_limit_are_rejected_before_scanning_and_nothing_changes()
    {
        var host = FakeClamd.Host(factory, "contract-evidence-scan-small-limit", Clamd.Port)
            .WithWebHostBuilder(builder => builder.UseSetting("Storage:MaxFileBytes", "1024"));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(host, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var before = await StateAsync(admin, s, signature, commitment);
        var marker = Guid.NewGuid().ToString("N");

        await AssertRejectedAsync(await SignAsync(admin, signature, Pdf(marker, 2000)));
        await AssertRejectedAsync(await CompleteAsync(admin, commitment, Pdf(marker, 2000)));

        Assert.Equal(before, await StateAsync(admin, s, signature, commitment));
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));
        Assert.DoesNotContain(Clamd.Streams, stream => Encoding.ASCII.GetString(stream).Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_whose_content_is_missing_from_storage_is_not_served_from_the_legacy_column()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var signatureFile = await SignOkAsync(admin, signature, Pdf("imza"));
        var commitmentFile = await CompleteOkAsync(admin, commitment, Pdf("kanit"));
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var keys = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().StoredFiles.AsNoTracking().Select(f => f.StorageKey).ToListAsync();
            foreach (var key in keys)
            {
                await scope.ServiceProvider.GetRequiredService<IBlobStorage>().DeleteAsync(s.TenantId, key, CancellationToken.None);
            }
        }

        var host = factory.SharedHost("contract-evidence-missing-content-log", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(MissingContentLogs)));
        using var logged = await LoginAsync(host, s.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await logged.GetAsync(SignatureUrl(signature, signatureFile))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await logged.GetAsync(CommitmentUrl(commitment, commitmentFile))).StatusCode);
        foreach (var (table, id) in new[] { (SignatureTable, signatureFile), (CommitmentTable, commitmentFile) })
        {
            var (fileId, _) = await StorageOfAsync(s.TenantId, table, id);
            Assert.Contains(MissingContentLogs.Messages, m => m.Contains(fileId!.Value.ToString(), StringComparison.OrdinalIgnoreCase) && m.Contains("içerik bulunamadı"));
        }
    }

    [Fact]
    public async Task When_storage_cannot_be_written_nothing_is_recorded()
    {
        var host = factory.SharedHost("contract-evidence-broken-storage", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IBlobStorage, ReadOnlyStorage>()));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        using var broken = await LoginAsync(host, s.Admin);
        var before = await StateAsync(admin, s, signature, commitment);

        await AssertFailsAsync(() => SignAsync(broken, signature, Pdf("imza")));
        await AssertFailsAsync(() => CompleteAsync(broken, commitment, Pdf("kanit")));

        Assert.Equal(before, await StateAsync(admin, s, signature, commitment));
    }

    [Fact]
    public async Task Concurrent_uploads_leave_exactly_one_file()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);

        var signed = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => SignAsync(admin, signature, Pdf($"imza-{i}"))));
        var completed = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => CompleteAsync(admin, commitment, Pdf($"kanit-{i}"))));

        Assert.Single(signed, r => r.IsSuccessStatusCode);
        Assert.Single(completed, r => r.IsSuccessStatusCode);
        Assert.Equal(2, await StoredFileCountAsync(s.TenantId));
        Assert.Equal(1, await CountAsync(s.TenantId, SignatureTable));
        Assert.Equal(1, await CountAsync(s.TenantId, CommitmentTable));
    }

    [Fact]
    public async Task Infected_uploads_are_rejected_without_changing_anything_and_clean_ones_are_marked_clean()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(Scanning, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var before = await StateAsync(admin, s, signature, commitment);

        await AssertRejectedAsync(await SignAsync(admin, signature, Pdf(FakeClamd.Infected)));
        await AssertRejectedAsync(await CompleteAsync(admin, commitment, Pdf(FakeClamd.Infected)));
        Assert.Equal(before, await StateAsync(admin, s, signature, commitment));

        var signatureFile = await SignOkAsync(admin, signature, Pdf("temiz-imza"));
        var commitmentFile = await CompleteOkAsync(admin, commitment, Pdf("temiz-kanit"));
        foreach (var (table, id) in new[] { (SignatureTable, signatureFile), (CommitmentTable, commitmentFile) })
        {
            var (fileId, _) = await StorageOfAsync(s.TenantId, table, id);
            Assert.Equal("ModuleOwned|Clean|contracts.contract", await StoredFileAsync(s.TenantId, fileId!.Value));
        }
    }

    [Fact]
    public async Task Uploads_are_rejected_when_the_scanner_is_unreachable_and_the_policy_is_reject()
    {
        var host = FakeClamd.Host(factory, "contract-evidence-scan-down", FakeClamd.ClosedPort(), timeoutSeconds: 2);
        var s = await SetUpAsync();
        using var admin = await LoginAsync(host, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var before = await StateAsync(admin, s, signature, commitment);

        await AssertRejectedAsync(await SignAsync(admin, signature, Pdf("imza")));
        await AssertRejectedAsync(await CompleteAsync(admin, commitment, Pdf("kanit")));

        Assert.Equal(before, await StateAsync(admin, s, signature, commitment));
    }

    [Fact]
    public async Task Unauthorized_invalid_and_read_only_requests_never_reach_the_scanner()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var admin = await LoginAsync(Scanning, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var reader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [ContractsRead], Scope.All, reader);
        using var forbidden = await LoginAsync(Scanning, reader);
        using var foreigner = await LoginAsync(Scanning, other.Admin);
        var marker = Guid.NewGuid().ToString("N");

        Assert.Equal(HttpStatusCode.Forbidden, (await SignAsync(forbidden, signature, Pdf(marker))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CompleteAsync(forbidden, commitment, Pdf(marker))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SignAsync(foreigner, signature, Pdf(marker))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CompleteAsync(foreigner, commitment, Pdf(marker))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SignAsync(admin, signature, Encoding.ASCII.GetBytes(marker))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(admin, commitment, Encoding.ASCII.GetBytes(marker))).StatusCode);

        await factory.SetEntitlementEndAsync(s.TenantId, "contracts", DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(HttpStatusCode.Forbidden, (await SignAsync(admin, signature, Pdf(marker))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CompleteAsync(admin, commitment, Pdf(marker))).StatusCode);

        Assert.DoesNotContain(Clamd.Streams, stream => Encoding.ASCII.GetString(stream).Contains(marker, StringComparison.Ordinal));
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));

        // Salt okunur modülde taşıma işi de çalışmaz.
        var run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("contracts.document-move", s.TenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.ModuleNotAllowed, run.Status);
    }

    [Fact]
    public async Task Only_users_who_can_see_the_contract_and_may_download_get_the_files()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var signatureUrl = SignatureUrl(signature, await SignOkAsync(admin, signature, Pdf("imza")));
        var commitmentUrl = CommitmentUrl(commitment, await CompleteOkAsync(admin, commitment, Pdf("kanit")));
        var withoutPermission = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [ContractsRead], Scope.All, withoutPermission);
        var outOfScope = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [ContractsRead, DocumentsDownload], Scope.Own, outOfScope);
        using var forbidden = await LoginAsync(factory, withoutPermission);
        using var own = await LoginAsync(factory, outOfScope);
        using var anonymous = factory.CreateClient();

        foreach (var url in new[] { signatureUrl, commitmentUrl })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        }
    }

    // ---- yardımcılar

    private const string SignatureTable = "contracts.ContractSignatureFiles";
    private const string CommitmentTable = "contracts.ContractCommitmentFiles";

    private sealed record SignatureCase(Guid ContractId, Guid SignatoryId);

    private sealed record CommitmentCase(Guid ContractId, Guid CommitmentId, Guid OccurrenceId);

    private sealed record Legacy(
        Guid SignatureFileId, string SignatureUrl, byte[] SignatureBytes, Guid CommitmentFileId, string CommitmentUrl, byte[] CommitmentBytes);

    private sealed record Setup(Modulix.Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Approver, Guid PartyId)
    {
        public Guid TenantId => Tenant.Id;
    }

    /// <summary>Yazılamayan depo: okuma ve diğer işlemler kullanılmaz.</summary>
    private sealed class ReadOnlyStorage : IBlobStorage
    {
        public Task PutAsync(Guid tenantId, string key, Stream content, CancellationToken cancellationToken) => throw new IOException("Depoya yazılamıyor.");

        public Task<Stream?> OpenReadAsync(Guid tenantId, string key, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(Guid tenantId, string key, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> ExportTenantAsync(Guid tenantId, string directory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<StoredBlob> ListAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> DeleteTenantAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static byte[] Pdf(string marker, int padding = 0) =>
        Encoding.ASCII.GetBytes($"%PDF-1.7\n{marker} {Guid.NewGuid():N}\n{new string('x', padding)}\n%%EOF");

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string SignatureUrl(SignatureCase c, Guid fileId) => $"{Contracts}/{c.ContractId}/signature/files/{fileId}";

    private static string CommitmentUrl(CommitmentCase c, Guid fileId) => $"{Commitments}/{c.CommitmentId}/occurrences/{c.OccurrenceId}/files/{fileId}";

    private static Task<HttpResponseMessage> SignAsync(HttpClient client, SignatureCase c, byte[] content) =>
        client.PostAsJsonAsync($"{Contracts}/{c.ContractId}/signature/signatories/{c.SignatoryId}/manual",
            new RecordManualSignatureRequest(Today(), "imzali-sozlesme.pdf", Convert.ToBase64String(content)));

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, CommitmentCase c, byte[] content) =>
        client.PostAsJsonAsync($"{Commitments}/{c.CommitmentId}/occurrences/{c.OccurrenceId}/complete",
            new CompleteOccurrenceRequest(Today(), null, null, "kanit.pdf", Convert.ToBase64String(content)));

    private static async Task<Guid> SignOkAsync(HttpClient client, SignatureCase c, byte[] content)
    {
        var response = await SignAsync(client, c, content);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var overview = (await response.Content.ReadFromJsonAsync<ContractSignatureDto>())!;
        return overview.Requests[0].Signatories[0].EvidenceFileId!.Value;
    }

    private static async Task<Guid> CompleteOkAsync(HttpClient client, CommitmentCase c, byte[] content)
    {
        var response = await CompleteAsync(client, c, content);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CommitmentOccurrenceDto>())!.EvidenceFileId!.Value;
    }

    private static async Task AssertRejectedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
        Assert.Contains("file", problem.Errors.Keys);
    }

    private static async Task AssertFailsAsync(Func<Task<HttpResponseMessage>> send)
    {
        var failed = false;
        try
        {
            failed = !(await send()).IsSuccessStatusCode;
        }
        catch (IOException)
        {
            failed = true;
        }

        Assert.True(failed);
    }

    /// <summary>Reddedilen yüklemenin değiştirmemesi gerekenlerin tek satırlık özeti.</summary>
    private async Task<string> StateAsync(HttpClient client, Setup s, SignatureCase signature, CommitmentCase commitment)
    {
        var overview = (await client.GetFromJsonAsync<ContractSignatureDto>($"{Contracts}/{signature.ContractId}/signature"))!;
        var contract = (await client.GetFromJsonAsync<ContractDto>($"{Contracts}/{signature.ContractId}"))!;
        var record = (await client.GetFromJsonAsync<ContractCommitmentDto>($"{Commitments}/{commitment.CommitmentId}"))!;
        var occurrence = Assert.Single((await client.GetFromJsonAsync<List<CommitmentOccurrenceDto>>($"{Commitments}/occurrences?contractId={commitment.ContractId}"))!);
        var history = (await client.GetFromJsonAsync<List<ContractHistoryDto>>($"{Contracts}/{signature.ContractId}/history"))!.Count
            + (await client.GetFromJsonAsync<List<ContractHistoryDto>>($"{Contracts}/{commitment.ContractId}/history"))!.Count;
        return string.Join('|', overview.SignatureStatus, overview.Requests[0].Signatories[0].Status, contract.Version, record.Version, record.Status, occurrence.Status,
            history, await StoredFileCountAsync(s.TenantId), await CountAsync(s.TenantId, SignatureTable), await CountAsync(s.TenantId, CommitmentTable));
    }

    /// <summary>Onaylı sözleşmede bekleyen manuel imza isteği (tek dış imzacı).</summary>
    private async Task<SignatureCase> SignatureAsync(HttpClient admin, Setup s)
    {
        var template = await PostAsync<ContractTemplateDto>(admin, "/api/contracts/templates",
            new SaveContractTemplateRequest($"Basit {Guid.NewGuid():N}"[..20], "Bu belge {{sozlesme.numara}} numaralı sözleşmedir."));
        await ReadAsync<ContractTemplateDto>(await admin.PostAsJsonAsync($"/api/contracts/templates/{template.Id}/publish", new TemplateActionRequest(template.Version)));
        var start = Today().AddDays(30);
        var contract = await PostAsync<ContractDto>(admin, Contracts, new SaveContractRequest("Yıllık bakım", s.PartyId, StartDate: start, EndDate: start.AddYears(1)));
        contract = await RunAsync(admin, contract.Id, "send-to-review", contract.Version);
        contract = await RunAsync(admin, contract.Id, "mark-ready", contract.Version);
        contract = await RunAsync(admin, contract.Id, "submit-for-approval", contract.Version);
        using (var approver = await LoginAsync(factory, s.Approver))
        {
            await RunAsync(approver, contract.Id, "approve", contract.Version);
        }

        var document = await PostAsync<ContractDocumentDto>(admin, $"{Contracts}/{contract.Id}/documents", new GenerateContractDocumentRequest(template.Id));
        contract = (await admin.GetFromJsonAsync<ContractDto>($"{Contracts}/{contract.Id}"))!;
        var started = await PostAsync<ContractSignatureDto>(admin, $"{Contracts}/{contract.Id}/signature",
            new StartSignatureRequest(contract.Version, document.Id, "Manual", "Sequential", [new SignatoryInputDto("External", Name: "Zeynep Kaya")]));
        return new SignatureCase(contract.Id, started.Requests[0].Signatories[0].Id);
    }

    /// <summary>Tek dönemli, açık bir taahhüt.</summary>
    private static async Task<CommitmentCase> CommitmentAsync(HttpClient admin, Setup s)
    {
        var start = Today().AddDays(-60);
        var contract = await PostAsync<ContractDto>(admin, Contracts, new SaveContractRequest("Bakım sözleşmesi", s.PartyId, StartDate: start, EndDate: start.AddYears(2)));
        var commitment = await PostAsync<ContractCommitmentDto>(admin, Commitments,
            new SaveContractCommitmentRequest(contract.Id, "Kurulum teslimi", Today().AddDays(-1), Today().AddDays(10)));
        var occurrence = Assert.Single((await admin.GetFromJsonAsync<List<CommitmentOccurrenceDto>>($"{Commitments}/occurrences?contractId={contract.Id}"))!);
        return new CommitmentCase(contract.Id, commitment.Id, occurrence.Id);
    }

    /// <summary>İki dosyayı taşımadan önceki hâline çevirir: içerik satırda, dosya kimliği boş, depoda üst veri yok.</summary>
    private async Task<Legacy> LegacyAsync(HttpClient admin, Setup s, int padding = 0)
    {
        var signature = await SignatureAsync(admin, s);
        var commitment = await CommitmentAsync(admin, s);
        var signatureBytes = Pdf("eski-imza", padding);
        var commitmentBytes = Pdf("eski-kanit", padding);
        var signatureFile = await SignOkAsync(admin, signature, signatureBytes);
        var commitmentFile = await CompleteOkAsync(admin, commitment, commitmentBytes);
        await SqlAsync(s.TenantId, "UPDATE contracts.ContractSignatureFiles SET FileId = NULL, Content = {1} WHERE Id = {0}", signatureFile, signatureBytes);
        await SqlAsync(s.TenantId, "UPDATE contracts.ContractCommitmentFiles SET FileId = NULL, Content = {1} WHERE Id = {0}", commitmentFile, commitmentBytes);
        await SqlAsync(s.TenantId, "DELETE FROM core.StoredFiles WHERE RecordId IN ({0}, {1})", signature.ContractId, commitment.ContractId);
        return new Legacy(
            signatureFile, SignatureUrl(signature, signatureFile), signatureBytes, commitmentFile, CommitmentUrl(commitment, commitmentFile), commitmentBytes);
    }

    private async Task<ContractDocumentMoveRun> MoveAsync(Guid tenantId, WebApplicationFactory<Program>? host = null)
    {
        var run = await (host ?? factory).Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("contracts.document-move", tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return Assert.IsType<ContractDocumentMoveRun>(run.Result!.Details);
    }

    private async Task SqlAsync(Guid tenantId, string sql, params object[] args)
    {
        using var scope = factory.OpenScope(tenantId);
        Assert.True(await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(sql, args) >= 1);
    }

    private async Task<(Guid? FileId, int ContentBytes)> StorageOfAsync(Guid tenantId, string table, Guid id)
    {
        var fileId = await factory.ScalarAsync<string>(tenantId, $"SELECT CONVERT(nvarchar(36), FileId) FROM {table} WHERE Id = @id", ("@id", id));
        var bytes = await factory.ScalarAsync<int>(tenantId, $"SELECT CAST(DATALENGTH(Content) AS int) FROM {table} WHERE Id = @id", ("@id", id));
        return (fileId is null ? null : Guid.Parse(fileId), bytes);
    }

    private async Task<string?> StoredFileAsync(Guid tenantId, Guid fileId) => await factory.ScalarAsync<string>(
        tenantId, "SELECT CONCAT(Classification, '|', ScanStatus, '|', EntityKey) FROM core.StoredFiles WHERE Id = @id", ("@id", fileId));

    private Task<int> StoredFileCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.StoredFiles WHERE ContentType = 'application/pdf' AND FileName IN ('imzali-sozlesme.pdf', 'kanit.pdf')");

    private Task<int> CountAsync(Guid tenantId, string table) => factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM {table}");

    private static Task<ContractDto> RunAsync(HttpClient client, Guid id, string action, long version) => ReadAsync<ContractDto>(
        client.PostAsJsonAsync($"{Contracts}/{id}/{action}", new { version, reason = (string?)null }));

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> send) => await ReadAsync<T>(await send);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body) => await ReadAsync<T>(await client.PostAsJsonAsync(url, body));

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "contracts", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var approver = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [ContractsRead, ContractsApprove], Scope.All, approver);
        using var client = await LoginAsync(factory, admin);
        var response = await client.PostAsJsonAsync("/api/records/" + SharedEntities.Party, new RecordWriteRequest(new JsonObject { ["name"] = "Anka Lojistik A.Ş." }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return new Setup(tenant, admin, approver, (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id);
    }

    private static Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, ModulixUser user) => FakeClamd.LoginAsync(host, user.Email!);
}
