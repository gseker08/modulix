using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Authorization;
using Modulix.Core.Files;
using Modulix.Infrastructure.Identity;
using Microsoft.Extensions.Logging;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Crm.Quotes;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Files;
using Microsoft.EntityFrameworkCore;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0040 K7: teklif PDF'i ortak dosya deposunda; eski satırlar sütundan okunur ve <c>crm.quote-document-move</c> işiyle taşınır.</summary>
public sealed class QuoteDocumentStorageTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly CapturingLoggerProvider MissingContentLogs = new();

    [Fact]
    public async Task A_new_document_is_stored_in_the_file_store_as_a_module_owned_file_and_served_to_both_audiences()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        var document = await SingleDocumentAsync(admin, quote.Id);

        var (fileId, contentBytes) = await StorageOfAsync(s.TenantId, document.Id);
        Assert.NotNull(fileId);
        Assert.Equal(0, contentBytes);
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
        Assert.Equal("ModuleOwned|NotScanned|crm.quote", await factory.ScalarAsync<string>(
            s.TenantId, "SELECT CONCAT(Classification, '|', ScanStatus, '|', EntityKey) FROM core.StoredFiles WHERE Id = @id", ("@id", fileId)));

        var bytes = await DownloadAsync(admin, quote.Id, document.Id);
        Assert.Equal(document.Sha256, Sha(bytes));
        Assert.Equal(document.SizeBytes, bytes.Length);
        var token = await CreateTokenAsync(admin, quote.Id);
        using var anonymous = factory.CreateClient();
        Assert.Equal(document.Sha256, Sha(await (await PublicPdfAsync(anonymous, s.Slug, token)).Content.ReadAsByteArrayAsync()));

        // Genel dosya uçları bu dosyayı kayıtta tam yetkili kullanıcıya bile göstermez.
        Assert.Empty((await admin.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=crm.quote&recordId={quote.Id}"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/files/{fileId}/content")).StatusCode);

        // Süresi dolmuş bağlantı depodaki belgeyi de vermez.
        await SqlAsync(s.TenantId, "UPDATE crm.QuoteShareLinks SET ExpiresAt = DATEADD(day, -1, SYSDATETIMEOFFSET())");
        Assert.Equal(HttpStatusCode.Conflict, (await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Slug}/pdf", new PublicQuoteTokenRequest(token))).StatusCode);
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
        var token = await CreateTokenAsync(admin, mine.QuoteId);
        using var anonymous = factory.CreateClient();

        // Taşınmamış belge satırdaki içerikten, oturumlu ve oturumsuz yoldan aynı baytlarla indirilir.
        Assert.Equal(mine.Bytes, await DownloadAsync(admin, mine.QuoteId, mine.DocumentId));
        Assert.Equal(mine.Bytes, await (await PublicPdfAsync(anonymous, s.Slug, token)).Content.ReadAsByteArrayAsync());

        // İş yalnızca kendi tenant'ının belgesini taşır; eski içerik sütunu durur.
        Assert.Equal(1, (await MoveAsync(s.TenantId)).Moved);
        var (fileId, contentBytes) = await StorageOfAsync(s.TenantId, mine.DocumentId);
        Assert.NotNull(fileId);
        Assert.Equal(mine.Bytes.Length, contentBytes);
        Assert.Null((await StorageOfAsync(other.TenantId, foreign.DocumentId)).FileId);
        Assert.Equal(mine.Bytes, await DownloadAsync(admin, mine.QuoteId, mine.DocumentId));
        Assert.Equal(mine.Bytes, await (await PublicPdfAsync(anonymous, s.Slug, token)).Content.ReadAsByteArrayAsync());

        // Tekrar çalıştırma ikinci kez taşımaz.
        Assert.Equal(0, (await MoveAsync(s.TenantId)).Moved);
        Assert.Equal(fileId, (await StorageOfAsync(s.TenantId, mine.DocumentId)).FileId);

        // Öteki firma bu belgeyi hiçbir yoldan alamaz; kendi turu kendi belgesini taşır.
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/crm/quotes/{mine.QuoteId}/documents/{mine.DocumentId}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/crm/quotes/{foreign.QuoteId}/documents/{mine.DocumentId}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/files/{fileId}/content")).StatusCode);
        Assert.Equal(1, (await MoveAsync(other.TenantId)).Moved);
        Assert.Equal(foreign.Bytes, await DownloadAsync(otherAdmin, foreign.QuoteId, foreign.DocumentId));
    }

    [Fact]
    public async Task A_document_that_cannot_be_moved_does_not_stop_the_others()
    {
        var host = factory.SharedHost("quote-document-poisoned-storage", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IBlobStorage, PoisonedStorage>()));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var broken = await LegacyAsync(admin, s);
        var healthy = await LegacyAsync(admin, s);
        await SqlAsync(s.TenantId, "UPDATE crm.QuoteDocuments SET Content = {1} WHERE Id = {0}", broken.DocumentId, PoisonedStorage.Poison);

        var run = await MoveAsync(s.TenantId, host);

        Assert.Equal((1, 1), (run.Moved, run.Failed));
        Assert.Null((await StorageOfAsync(s.TenantId, broken.DocumentId)).FileId);
        Assert.NotNull((await StorageOfAsync(s.TenantId, healthy.DocumentId)).FileId);
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
    }

    [Fact]
    public async Task A_legacy_row_with_a_size_but_no_content_is_reported_and_the_others_are_still_moved()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var empty = await LegacyAsync(admin, s);
        var healthy = await LegacyAsync(admin, s);
        await SqlAsync(s.TenantId, "UPDATE crm.QuoteDocuments SET Content = 0x WHERE Id = {0}", empty.DocumentId);

        var run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("crm.quote-document-move", s.TenantId, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        Assert.True(run.Result!.IsWarning);
        var details = Assert.IsType<QuoteDocumentMoveRun>(run.Result.Details);
        Assert.Equal((1, 1), (details.Moved, details.Failed));
        Assert.Null((await StorageOfAsync(s.TenantId, empty.DocumentId)).FileId);
        Assert.NotNull((await StorageOfAsync(s.TenantId, healthy.DocumentId)).FileId);
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
    }

    [Fact]
    public async Task The_move_job_does_not_run_while_the_crm_licence_is_read_only()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var legacy = await LegacyAsync(admin, s);
        await factory.SetEntitlementEndAsync(s.TenantId, "crm", DateTimeOffset.UtcNow.AddDays(-400));

        var run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("crm.quote-document-move", s.TenantId, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.ModuleNotAllowed, run.Status);
        Assert.Null((await StorageOfAsync(s.TenantId, legacy.DocumentId)).FileId);
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));

        // Lisans yenilenince aynı satır taşınır.
        await factory.SetEntitlementEndAsync(s.TenantId, "crm", null);
        Assert.Equal(1, (await MoveAsync(s.TenantId)).Moved);
    }

    [Fact]
    public async Task Tenant_export_includes_the_document_content_and_tenant_delete_removes_the_row_and_the_content()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        using var otherAdmin = await LoginAsync(factory, other.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        var document = await SingleDocumentAsync(admin, quote.Id);
        var foreignQuote = await PresentedQuoteAsync(otherAdmin, other.CompanyId);
        var foreign = await SingleDocumentAsync(otherAdmin, foreignQuote.Id);
        var (fileId, _) = await StorageOfAsync(s.TenantId, document.Id);
        var key = await factory.ScalarAsync<string>(s.TenantId, "SELECT StorageKey FROM core.StoredFiles WHERE Id = @id", ("@id", fileId!.Value));
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

            var export = await transfer.ExportAsync(s.TenantId, directory, CancellationToken.None);

            Assert.Contains(export.Tables, t => t is { Schema: "crm", Table: "QuoteDocuments", Rows: 1 });
            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "StoredFiles", Rows: 1 });
            var exported = Assert.Single(Directory.EnumerateFiles(Path.Combine(directory, "files")));
            Assert.Equal(document.Sha256, Sha(await File.ReadAllBytesAsync(exported)));

            await transfer.DeleteAsync(s.TenantId, CancellationToken.None);

            Assert.Equal(0, await DocumentCountAsync(s.TenantId));
            Assert.Equal(0, await StoredFileCountAsync(s.TenantId));
            await using var removed = await scope.ServiceProvider.GetRequiredService<IBlobStorage>().OpenReadAsync(s.TenantId, key!, CancellationToken.None);
            Assert.Null(removed);
            Assert.Equal(foreign.Sha256, Sha(await DownloadAsync(otherAdmin, foreignQuote.Id, foreign.Id)));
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
    public async Task A_document_whose_content_is_missing_from_storage_is_not_served_from_the_legacy_column()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        var document = await SingleDocumentAsync(admin, quote.Id);
        var token = await CreateTokenAsync(admin, quote.Id);
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var key = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().StoredFiles.AsNoTracking().Select(f => f.StorageKey).SingleAsync();
            await scope.ServiceProvider.GetRequiredService<IBlobStorage>().DeleteAsync(s.TenantId, key, CancellationToken.None);
        }

        var (fileId, _) = await StorageOfAsync(s.TenantId, document.Id);
        var host = factory.SharedHost("quote-document-missing-content-log", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(MissingContentLogs)));
        using var logged = await LoginAsync(host, s.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await logged.GetAsync($"/api/crm/quotes/{quote.Id}/documents/{document.Id}/file")).StatusCode);
        Assert.Contains(MissingContentLogs.Messages, m => m.Contains(fileId!.Value.ToString(), StringComparison.OrdinalIgnoreCase) && m.Contains("içerik bulunamadı"));
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Conflict, (await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Slug}/pdf", new PublicQuoteTokenRequest(token))).StatusCode);
    }

    [Fact]
    public async Task When_storage_cannot_be_written_neither_the_document_nor_the_file_row_is_created()
    {
        var host = factory.SharedHost("quote-document-broken-storage", builder => builder
            .ConfigureTestServices(services => services.AddSingleton<IBlobStorage, ReadOnlyStorage>()));
        var s = await SetUpAsync();
        using var broken = await LoginAsync(host, s.Admin);

        // Sunum geri alınmaz; belge ve dosya üst verisi oluşmaz.
        var quote = await PresentedQuoteAsync(broken, s.CompanyId);
        Assert.Equal("Presented", quote.Status);
        Assert.Equal(0, await DocumentCountAsync(s.TenantId));
        Assert.Equal(0, await StoredFileCountAsync(s.TenantId));

        // Depo düzelince belge sonradan üretilir.
        using var admin = await LoginAsync(factory, s.Admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/crm/quotes/{quote.Id}/documents", null)).StatusCode);
        Assert.Equal(1, await DocumentCountAsync(s.TenantId));
    }

    [Fact]
    public async Task Concurrent_generation_leaves_a_single_document_and_a_single_file()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        await SqlAsync(s.TenantId, "DELETE FROM crm.QuoteDocuments");
        await SqlAsync(s.TenantId, "DELETE FROM core.StoredFiles");

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => admin.PostAsync($"/api/crm/quotes/{quote.Id}/documents", null)));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, r.StatusCode.ToString()));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, await DocumentCountAsync(s.TenantId));
        Assert.Equal(1, await StoredFileCountAsync(s.TenantId));
    }

    [Fact]
    public async Task The_upload_size_limit_does_not_block_generated_documents()
    {
        var host = factory.SharedHost("quote-document-small-limit", builder => builder.UseSetting("Storage:MaxFileBytes", "1024"));
        var s = await SetUpAsync();
        using var admin = await LoginAsync(host, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        var document = await SingleDocumentAsync(admin, quote.Id);

        Assert.True(document.SizeBytes > 1024);
        Assert.Equal(document.Sha256, Sha(await DownloadAsync(admin, quote.Id, document.Id)));
    }

    [Fact]
    public async Task Only_users_who_can_read_the_quote_can_download_its_document()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(factory, s.Admin);
        var quote = await PresentedQuoteAsync(admin, s.CompanyId);
        var document = await SingleDocumentAsync(admin, quote.Id);
        var url = $"/api/crm/quotes/{quote.Id}/documents/{document.Id}/file";

        var withoutPermission = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [CompaniesRead], Scope.All, withoutPermission);
        var outOfScope = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [QuotesRead], Scope.Own, outOfScope);
        using var forbidden = await LoginAsync(factory, withoutPermission);
        using var own = await LoginAsync(factory, outOfScope);
        using var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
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

    private async Task<QuoteDocumentMoveRun> MoveAsync(Guid tenantId, WebApplicationFactory<Program>? host = null)
    {
        var run = await (host ?? factory).Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync("crm.quote-document-move", tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return Assert.IsType<QuoteDocumentMoveRun>(run.Result!.Details);
    }

    /// <summary>Belgeyi taşımadan önceki haline çevirir: içerik satırda, dosya kimliği boş, depoda üst veri yok.</summary>
    private async Task<(Guid QuoteId, Guid DocumentId, byte[] Bytes)> LegacyAsync(HttpClient client, Setup s)
    {
        var quote = await PresentedQuoteAsync(client, s.CompanyId);
        var document = await SingleDocumentAsync(client, quote.Id);
        var bytes = await DownloadAsync(client, quote.Id, document.Id);
        await SqlAsync(s.TenantId, "UPDATE crm.QuoteDocuments SET FileId = NULL, Content = {1} WHERE Id = {0}", document.Id, bytes);
        await SqlAsync(s.TenantId, "DELETE FROM core.StoredFiles WHERE RecordId = {0}", quote.Id);
        return (quote.Id, document.Id, bytes);
    }

    private async Task SqlAsync(Guid tenantId, string sql, params object[] args)
    {
        using var scope = factory.OpenScope(tenantId);
        Assert.True(await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(sql, args) >= 1);
    }

    private async Task<(Guid? FileId, int ContentBytes)> StorageOfAsync(Guid tenantId, Guid documentId)
    {
        var fileId = await factory.ScalarAsync<string>(tenantId, "SELECT CONVERT(nvarchar(36), FileId) FROM crm.QuoteDocuments WHERE Id = @id", ("@id", documentId));
        var bytes = await factory.ScalarAsync<int>(tenantId, "SELECT CAST(DATALENGTH(Content) AS int) FROM crm.QuoteDocuments WHERE Id = @id", ("@id", documentId));
        return (fileId is null ? null : Guid.Parse(fileId), bytes);
    }

    private Task<int> StoredFileCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.StoredFiles");

    private Task<int> DocumentCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM crm.QuoteDocuments");

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static Task<byte[]> DownloadAsync(HttpClient client, Guid quoteId, Guid documentId) =>
        client.GetByteArrayAsync($"/api/crm/quotes/{quoteId}/documents/{documentId}/file");

    private static async Task<QuoteDocumentDto> SingleDocumentAsync(HttpClient client, Guid quoteId) =>
        Assert.Single((await client.GetFromJsonAsync<List<QuoteDocumentDto>>($"/api/crm/quotes/{quoteId}/documents"))!);

    private static async Task<string> CreateTokenAsync(HttpClient client, Guid quoteId) =>
        (await PostAsync<QuoteShareLinkCreatedDto>(client, $"/api/crm/quotes/{quoteId}/share-links", new CreateQuoteShareLinkRequest())).Token;

    private static async Task<HttpResponseMessage> PublicPdfAsync(HttpClient anonymous, string slug, string token)
    {
        var response = await anonymous.PostAsJsonAsync($"/api/public/quotes/{slug}/pdf", new PublicQuoteTokenRequest(token));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return response;
    }

    private static async Task<QuoteDto> PresentedQuoteAsync(HttpClient client, Guid companyId)
    {
        var quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await PostAsync<QuoteLineDto>(client, "/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Free", null, 1m, 100m, null, "None", 0m, 0m, null, "Standard"));
        var current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
        var response = await client.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/present", new QuoteTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private sealed record Setup(Modulix.Core.Platform.Tenant Tenant, ModulixUser Admin, Guid CompanyId)
    {
        public Guid TenantId => Tenant.Id;

        public string Slug => Tenant.Slug;
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        using var client = await LoginAsync(factory, admin);
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return new Setup(tenant, admin, company.Id);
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
