using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Api.Jobs;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Files;
using Modulix.Infrastructure.Events;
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

/// <summary>ADR-0040 K7: sözleşme belgesi ortak dosya deposunda; eski satırlar sütundan okunur ve <c>contracts.document-move</c> işiyle taşınır.</summary>
public sealed class ContractDocumentStorageTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Contracts = "/api/contracts/contracts";

    private static readonly CapturingLoggerProvider MissingContentLogs = new();

    [Fact]
    public async Task A_new_document_is_stored_in_the_file_store_as_a_module_owned_file()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        var document = await GenerateAsync(admin, contractId, templateId);

        var (fileId, contentBytes) = await StorageOfAsync(s.TenantId, document.Id);
        Assert.NotNull(fileId);
        Assert.Equal(0, contentBytes);
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
        Assert.Equal("ModuleOwned|NotScanned|contracts.contract", await factory.ScalarAsync<string>(
            s.TenantId, "SELECT CONCAT(Classification, '|', ScanStatus, '|', EntityKey) FROM core.StoredFiles WHERE Id = @id", ("@id", fileId!.Value)));

        var bytes = await DownloadAsync(admin, contractId, document.Id);
        Assert.Equal(document.Sha256, Sha(bytes));
        Assert.Equal(document.SizeBytes, bytes.Length);

        // Genel dosya uçları bu dosyayı kayıtta tam yetkili kullanıcıya bile göstermez.
        Assert.Empty((await admin.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=contracts.contract&recordId={contractId}"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/files/{fileId}/content")).StatusCode);
    }

    [Fact]
    public async Task Legacy_documents_stay_downloadable_and_the_job_moves_them_once_per_tenant()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        using var otherAdmin = await LoginAsync(factory, other.Admin);
        var mine = await LegacyAsync(admin, s);
        var foreign = await LegacyAsync(otherAdmin, other);

        Assert.Equal(mine.Bytes, await DownloadAsync(admin, mine.ContractId, mine.DocumentId));

        // İş yalnızca kendi tenant'ının belgesini taşır; eski içerik sütunu durur.
        Assert.Equal(1, (await MoveAsync(s.TenantId)).Moved);
        var (fileId, contentBytes) = await StorageOfAsync(s.TenantId, mine.DocumentId);
        Assert.NotNull(fileId);
        Assert.Equal(mine.Bytes.Length, contentBytes);
        Assert.Null((await StorageOfAsync(other.TenantId, foreign.DocumentId)).FileId);
        Assert.Equal(mine.Bytes, await DownloadAsync(admin, mine.ContractId, mine.DocumentId));

        // Tekrar çalıştırma ikinci kez taşımaz.
        Assert.Equal(0, (await MoveAsync(s.TenantId)).Moved);
        Assert.Equal(fileId, (await StorageOfAsync(s.TenantId, mine.DocumentId)).FileId);
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));

        // Öteki firma bu belgeyi hiçbir yoldan alamaz; kendi turu kendi belgesini taşır.
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync(FileUrl(mine.ContractId, mine.DocumentId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync(FileUrl(foreign.ContractId, mine.DocumentId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/files/{fileId}/content")).StatusCode);
        Assert.Equal(1, (await MoveAsync(other.TenantId)).Moved);
        Assert.Equal(foreign.Bytes, await DownloadAsync(otherAdmin, foreign.ContractId, foreign.DocumentId));
    }

    [Fact]
    public async Task A_document_that_cannot_be_moved_does_not_stop_the_others()
    {
        var host = factory.SharedHost("contract-document-poisoned-storage", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IBlobStorage, PoisonedStorage>()));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var broken = await LegacyAsync(admin, s);
        var healthy = await LegacyAsync(admin, s, broken.TemplateId);
        var empty = await LegacyAsync(admin, s, broken.TemplateId);
        await SqlAsync(s.TenantId, "UPDATE contracts.ContractDocuments SET Content = {1} WHERE Id = {0}", broken.DocumentId, PoisonedStorage.Poison);
        await SqlAsync(s.TenantId, "UPDATE contracts.ContractDocuments SET Content = 0x WHERE Id = {0}", empty.DocumentId);

        var run = await MoveAsync(s.TenantId, host);

        Assert.Equal((1, 2), (run.Moved, run.Failed));
        Assert.Null((await StorageOfAsync(s.TenantId, broken.DocumentId)).FileId);
        Assert.Null((await StorageOfAsync(s.TenantId, empty.DocumentId)).FileId);
        Assert.NotNull((await StorageOfAsync(s.TenantId, healthy.DocumentId)).FileId);
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
    }

    [Fact]
    public async Task The_move_job_does_not_run_while_the_contracts_licence_is_read_only()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var legacy = await LegacyAsync(admin, s);
        await factory.SetEntitlementEndAsync(s.TenantId, "contracts", DateTimeOffset.UtcNow.AddDays(-400));

        var run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("contracts.document-move", s.TenantId, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.ModuleNotAllowed, run.Status);
        Assert.Null((await StorageOfAsync(s.TenantId, legacy.DocumentId)).FileId);
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));

        await factory.SetEntitlementEndAsync(s.TenantId, "contracts", null);
        Assert.Equal(1, (await MoveAsync(s.TenantId)).Moved);
    }

    [Fact]
    public async Task A_document_whose_content_is_missing_from_storage_is_not_served_from_the_legacy_column()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        var document = await GenerateAsync(admin, contractId, templateId);
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var key = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().StoredFiles.AsNoTracking().Select(f => f.StorageKey).SingleAsync();
            await scope.ServiceProvider.GetRequiredService<IBlobStorage>().DeleteAsync(s.TenantId, key, CancellationToken.None);
        }

        var (fileId, _) = await StorageOfAsync(s.TenantId, document.Id);
        var host = factory.SharedHost("contract-document-missing-content-log", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(MissingContentLogs)));
        using var logged = await LoginAsync(host, s.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await logged.GetAsync(FileUrl(contractId, document.Id))).StatusCode);
        Assert.Contains(MissingContentLogs.Messages, m => m.Contains(fileId!.Value.ToString(), StringComparison.OrdinalIgnoreCase) && m.Contains("içerik bulunamadı"));
    }

    [Fact]
    public async Task When_storage_cannot_be_written_neither_the_document_nor_the_file_row_is_created()
    {
        var host = factory.SharedHost("contract-document-broken-storage", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IBlobStorage, ReadOnlyStorage>()));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        using var broken = await LoginAsync(host, s.Admin);

        var failed = false;
        try
        {
            var response = await broken.PostAsJsonAsync($"{Contracts}/{contractId}/documents", new GenerateContractDocumentRequest(templateId));
            failed = !response.IsSuccessStatusCode;
        }
        catch (IOException)
        {
            failed = true;
        }

        Assert.True(failed);
        Assert.Equal(0, await DocumentCountAsync(s.TenantId));
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));
        var history = (await admin.GetFromJsonAsync<List<ContractHistoryDto>>($"{Contracts}/{contractId}/history"))!;
        Assert.DoesNotContain(history, h => h.Kind == "DocumentGenerated");

        // Depo düzelince belge üretilir.
        await GenerateAsync(admin, contractId, templateId);
        Assert.Equal(1, await DocumentCountAsync(s.TenantId));
    }

    [Fact]
    public async Task A_version_conflict_leaves_neither_the_document_nor_the_file_row()
    {
        // Sürüm, PDF çizilirken (sürüm numarası okunduktan sonra, güncellemeden önce) ilerletilir: üretim eski sürümle kaydetmeye çalışır.
        var renderer = new CallbackRenderer();
        var host = factory.SharedHost("contract-document-version-conflict", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IContractPdfRenderer>(renderer)));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        using var racing = await LoginAsync(host, s.Admin);
        renderer.OnRender = () => SqlAsync(s.TenantId, "UPDATE contracts.Contracts SET Version = Version + 1").GetAwaiter().GetResult();

        var response = await racing.PostAsJsonAsync($"{Contracts}/{contractId}/documents", new GenerateContractDocumentRequest(templateId));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await DocumentCountAsync(s.TenantId));
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));
        var history = (await admin.GetFromJsonAsync<List<ContractHistoryDto>>($"{Contracts}/{contractId}/history"))!;
        Assert.DoesNotContain(history, h => h.Kind == "DocumentGenerated");
    }

    [Fact]
    public async Task Concurrent_generation_leaves_exactly_one_file_per_document()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            admin.PostAsJsonAsync($"{Contracts}/{contractId}/documents", new GenerateContractDocumentRequest(templateId))));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict, r.StatusCode.ToString()));
        var created = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        Assert.True(created >= 1);
        Assert.Equal(created, await DocumentCountAsync(s.TenantId));
        Assert.Equal(created, await StoredFileCountAsync(s.TenantId));
    }

    [Fact]
    public async Task The_upload_size_limit_does_not_block_generated_documents()
    {
        var host = factory.SharedHost("contract-document-small-limit", builder => builder.UseSetting("Storage:MaxFileBytes", "1024"));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(host, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        var document = await GenerateAsync(admin, contractId, templateId);

        Assert.True(document.SizeBytes > 1024);
        Assert.Equal(document.Sha256, Sha(await DownloadAsync(admin, contractId, document.Id)));
    }

    [Fact]
    public async Task A_document_above_the_stored_file_ceiling_is_rejected_without_leaving_anything()
    {
        var host = factory.SharedHost("contract-document-huge-pdf", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IContractPdfRenderer, HugeRenderer>()));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(host, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);

        var response = await admin.PostAsJsonAsync($"{Contracts}/{contractId}/documents", new GenerateContractDocumentRequest(templateId));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("templateId", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await DocumentCountAsync(s.TenantId));
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));
    }

    [Fact]
    public async Task Only_users_who_can_see_the_contract_and_may_download_get_the_document()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        var document = await GenerateAsync(admin, contractId, templateId);
        var url = FileUrl(contractId, document.Id);

        var withoutPermission = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [ContractsRead], Scope.All, withoutPermission);
        var outOfScope = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [ContractsRead, DocumentsDownload], Scope.Own, outOfScope);
        using var forbidden = await LoginAsync(factory, withoutPermission);
        using var own = await LoginAsync(factory, outOfScope);
        using var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_draft_contract_removes_the_document_row_and_the_stored_file_row()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var (contractId, templateId) = await ContractWithTemplateAsync(admin, s);
        await GenerateAsync(admin, contractId, templateId);
        var (keptId, _) = await ContractWithTemplateAsync(admin, s, templateId);
        var kept = await GenerateAsync(admin, keptId, templateId);
        var contract = (await admin.GetFromJsonAsync<ContractDto>($"{Contracts}/{contractId}"))!;

        var response = await admin.DeleteAsync($"{Contracts}/{contractId}?version={contract.Version}");
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        await DispatchAsync(s.TenantId);

        // Yalnızca silinen sözleşmenin belgesi ve dosyası gider; öteki sözleşmeninki indirilebilir kalır.
        Assert.Equal(1, await DocumentCountAsync(s.TenantId));
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
        Assert.Equal(keptId, Guid.Parse((await factory.ScalarAsync<string>(s.TenantId, "SELECT CONVERT(nvarchar(36), RecordId) FROM core.StoredFiles"))!));
        Assert.Equal(kept.Sha256, Sha(await DownloadAsync(admin, keptId, kept.Id)));
    }

    // ---- yardımcılar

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

    /// <summary>Belirli bir içeriği yazamayan depo; diğer yazımları yutar (testte içerik geri okunmaz).</summary>
    private sealed class PoisonedStorage : IBlobStorage
    {
        public static readonly byte[] Poison = "%PDF-yazilamaz"u8.ToArray();

        public async Task PutAsync(Guid tenantId, string key, Stream content, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            if (buffer.ToArray().AsSpan().SequenceEqual(Poison))
            {
                throw new IOException("Depoya yazılamıyor.");
            }
        }

        public Task<Stream?> OpenReadAsync(Guid tenantId, string key, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(Guid tenantId, string key, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> ExportTenantAsync(Guid tenantId, string directory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<StoredBlob> ListAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> DeleteTenantAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Çizim sırasında verilen işi çalıştıran çizici.</summary>
    private sealed class CallbackRenderer : IContractPdfRenderer
    {
        public Action OnRender { get; set; } = () => { };

        public byte[] Render(ContractPdfModel model)
        {
            OnRender();
            return "%PDF-cakisma"u8.ToArray();
        }
    }

    private sealed class HugeRenderer : IContractPdfRenderer
    {
        public byte[] Render(ContractPdfModel model) => new byte[(32 * 1024 * 1024) + 1];
    }

    private async Task DispatchAsync(Guid tenantId)
    {
        for (var i = 0; i < 20; i++)
        {
            using var scope = factory.OpenScope(tenantId);
            var result = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
            if (result.Dispatched == 0 && result.Delivered == 0)
            {
                return;
            }
        }
    }

    private async Task<ContractDocumentMoveRun> MoveAsync(Guid tenantId, WebApplicationFactory<Program>? host = null)
    {
        var run = await (host ?? factory).Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("contracts.document-move", tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return Assert.IsType<ContractDocumentMoveRun>(run.Result!.Details);
    }

    /// <summary>Belgeyi taşımadan önceki haline çevirir: içerik satırda, dosya kimliği boş, depoda üst veri yok.</summary>
    private async Task<(Guid ContractId, Guid TemplateId, Guid DocumentId, byte[] Bytes)> LegacyAsync(HttpClient client, Setup s, Guid? existingTemplate = null)
    {
        var (contractId, templateId) = await ContractWithTemplateAsync(client, s, existingTemplate);
        var document = await GenerateAsync(client, contractId, templateId);
        var bytes = await DownloadAsync(client, contractId, document.Id);
        await SqlAsync(s.TenantId, "UPDATE contracts.ContractDocuments SET FileId = NULL, Content = {1} WHERE Id = {0}", document.Id, bytes);
        await SqlAsync(s.TenantId, "DELETE FROM core.StoredFiles WHERE RecordId = {0}", contractId);
        return (contractId, templateId, document.Id, bytes);
    }

    private async Task<(Guid ContractId, Guid TemplateId)> ContractWithTemplateAsync(HttpClient client, Setup s, Guid? existingTemplate = null)
    {
        var templateId = existingTemplate ?? Guid.Empty;
        if (existingTemplate is null)
        {
            var template = await PostAsync<ContractTemplateDto>(client, "/api/contracts/templates", new SaveContractTemplateRequest("Basit", "{{musteri.unvan}} — {{sozlesme.numara}}"));
            var published = await client.PostAsJsonAsync($"/api/contracts/templates/{template.Id}/publish", new TemplateActionRequest(template.Version));
            Assert.True(published.StatusCode == HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
            templateId = template.Id;
        }

        var contract = await PostAsync<ContractDto>(client, Contracts, new SaveContractRequest("Yıllık bakım", s.PartyId));
        return (contract.Id, templateId);
    }

    private Task<ContractDocumentDto> GenerateAsync(HttpClient client, Guid contractId, Guid templateId) =>
        PostAsync<ContractDocumentDto>(client, $"{Contracts}/{contractId}/documents", new GenerateContractDocumentRequest(templateId));

    private async Task SqlAsync(Guid tenantId, string sql, params object[] args)
    {
        using var scope = factory.OpenScope(tenantId);
        Assert.True(await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(sql, args) >= 1);
    }

    private async Task<(Guid? FileId, int ContentBytes)> StorageOfAsync(Guid tenantId, Guid documentId)
    {
        var fileId = await factory.ScalarAsync<string>(tenantId, "SELECT CONVERT(nvarchar(36), FileId) FROM contracts.ContractDocuments WHERE Id = @id", ("@id", documentId));
        var bytes = await factory.ScalarAsync<int>(tenantId, "SELECT CAST(DATALENGTH(Content) AS int) FROM contracts.ContractDocuments WHERE Id = @id", ("@id", documentId));
        return (fileId is null ? null : Guid.Parse(fileId), bytes);
    }

    private Task<int> StoredFileCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.StoredFiles");

    private Task<int> DocumentCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM contracts.ContractDocuments");

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string FileUrl(Guid contractId, Guid documentId) => $"{Contracts}/{contractId}/documents/{documentId}/file";

    private static Task<byte[]> DownloadAsync(HttpClient client, Guid contractId, Guid documentId) => client.GetByteArrayAsync(FileUrl(contractId, documentId));

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private sealed record Setup(Modulix.Core.Platform.Tenant Tenant, ModulixUser Admin, Guid PartyId)
    {
        public Guid TenantId => Tenant.Id;
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "contracts", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        using var client = await LoginAsync(factory, admin);
        var response = await client.PostAsJsonAsync("/api/records/" + SharedEntities.Party, new RecordWriteRequest(new JsonObject { ["name"] = "Anka Lojistik A.Ş." }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return new Setup(tenant, admin, (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id);
    }

    private static async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, ModulixUser user)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
