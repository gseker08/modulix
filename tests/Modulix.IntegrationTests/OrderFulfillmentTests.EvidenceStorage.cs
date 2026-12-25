using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Files;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Orders.Lifecycle;
using Modulix.Shared.Files;
using Modulix.Shared.Orders;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0040 K3/K7: teslim kanıtı ortak dosya deposunda. Yeni yükleme zararlı içerik taramasından geçer; eski satırlar sütundan okunur ve
/// <c>orders.evidence-move</c> işiyle taranmadan taşınır.
/// </summary>
public partial class OrderFulfillmentTests
{
    private const string EvidenceTable = "orders.DeliveryEvidence";
    private const string EvidenceJob = "orders.evidence-move";

    private static readonly FakeClamd Clamd = FakeClamd.Start();

    private WebApplicationFactory<Program> Scanning => FakeClamd.Host(factory, "order-evidence-scan", Clamd.Port);

    private sealed record DeliveryCase(Setup Setup, OrderDto Order, Guid LineId, DeliveryViewDto Delivery);

    [Fact]
    public async Task New_evidence_is_stored_in_the_file_store_as_a_module_owned_file_of_the_delivery()
    {
        var c = await DeliveryCaseAsync();
        using var ops = await LoginAsync(c.Setup.Ops);
        using var reader = await LoginAsync(c.Setup.Reader);
        using var own = await LoginAsync(c.Setup.Own);
        using var admin = await LoginAsync(c.Setup.Admin);
        var bytes = Evidence("yeni");

        var evidenceId = await AddEvidenceOkAsync(ops, c.Delivery.Id, bytes);

        var (fileId, contentBytes) = await EvidenceStorageAsync(c.Setup.Tenant.Id, evidenceId);
        Assert.NotNull(fileId);
        Assert.Equal(0, contentBytes);
        Assert.Equal("ModuleOwned|NotScanned|orders.delivery", await EvidenceFileAsync(c.Setup.Tenant.Id, fileId!.Value));
        Assert.Equal(c.Delivery.Id.ToString(), await factory.ScalarAsync<string>(
            c.Setup.Tenant.Id, "SELECT LOWER(CONVERT(nvarchar(36), RecordId)) FROM core.StoredFiles WHERE Id = @id", ("@id", fileId)));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), await factory.ScalarAsync<string>(
            c.Setup.Tenant.Id, $"SELECT Sha256 FROM {EvidenceTable} WHERE Id = @id", ("@id", evidenceId)));
        Assert.Equal(bytes, await reader.GetByteArrayAsync(EvidenceUrl(c.Delivery.Id, evidenceId)));

        // Kapsam dışı kullanıcı kanıtı göremez; genel dosya uçları tam yetkiliye bile dosyayı göstermez.
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync(EvidenceUrl(c.Delivery.Id, evidenceId))).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<List<StoredFileDto>>($"/api/files?entityKey=orders.delivery&recordId={c.Delivery.Id}"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/files/{fileId}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/files/{fileId}?version=1")).StatusCode);

        // Depodaki içerik yoksa boş eski sütuna düşülmez.
        using (var scope = factory.OpenScope(c.Setup.Tenant.Id))
        {
            var key = await factory.ScalarAsync<string>(c.Setup.Tenant.Id, "SELECT StorageKey FROM core.StoredFiles WHERE Id = @id", ("@id", fileId));
            await scope.ServiceProvider.GetRequiredService<IBlobStorage>().DeleteAsync(c.Setup.Tenant.Id, key!, CancellationToken.None);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(EvidenceUrl(c.Delivery.Id, evidenceId))).StatusCode);
    }

    [Fact]
    public async Task Infected_evidence_is_rejected_without_changing_anything_and_clean_evidence_is_marked_clean()
    {
        var c = await DeliveryCaseAsync();
        using var ops = await FakeClamd.LoginAsync(Scanning, c.Setup.Ops.Email!);
        var before = await EvidenceStateAsync(ops, c);

        await AssertFileRejectedAsync(await UploadAsync(ops, c.Delivery.Id, "zararli.pdf", "application/pdf", Evidence(FakeClamd.Infected), null));

        Assert.Equal(before, await EvidenceStateAsync(ops, c));
        Assert.Equal(1, await factory.ScalarAsync<int>(c.Setup.Tenant.Id, "SELECT COUNT(*) FROM core.AuditLog WHERE EntityKey = 'core.file' AND Action = 24"));

        var evidenceId = await AddEvidenceOkAsync(ops, c.Delivery.Id, Evidence("temiz"));
        var (fileId, _) = await EvidenceStorageAsync(c.Setup.Tenant.Id, evidenceId);
        Assert.Equal("ModuleOwned|Clean|orders.delivery", await EvidenceFileAsync(c.Setup.Tenant.Id, fileId!.Value));
    }

    [Fact]
    public async Task An_unreachable_scanner_rejects_evidence_unless_the_policy_allows_it()
    {
        var port = FakeClamd.ClosedPort();
        var c = await DeliveryCaseAsync();
        using var rejecting = await FakeClamd.LoginAsync(FakeClamd.Host(factory, "order-evidence-scan-down", port, timeoutSeconds: 2), c.Setup.Ops.Email!);
        var before = await EvidenceStateAsync(rejecting, c);

        await AssertFileRejectedAsync(await UploadAsync(rejecting, c.Delivery.Id, "a.pdf", "application/pdf", Evidence("kapali"), null));
        Assert.Equal(before, await EvidenceStateAsync(rejecting, c));

        using var allowing = await FakeClamd.LoginAsync(
            FakeClamd.Host(factory, "order-evidence-scan-down-allow", port, onUnavailable: "Allow", timeoutSeconds: 2), c.Setup.Ops.Email!);
        var evidenceId = await AddEvidenceOkAsync(allowing, c.Delivery.Id, Evidence("izinli"));
        var (fileId, _) = await EvidenceStorageAsync(c.Setup.Tenant.Id, evidenceId);
        Assert.Equal("ModuleOwned|NotScanned|orders.delivery", await EvidenceFileAsync(c.Setup.Tenant.Id, fileId!.Value));
    }

    [Fact]
    public async Task Unauthorized_and_invalid_evidence_never_reaches_the_scanner_or_the_store()
    {
        var c = await DeliveryCaseAsync();
        var other = await SetUpAsync();
        using var ops = await FakeClamd.LoginAsync(Scanning, c.Setup.Ops.Email!);
        using var reader = await FakeClamd.LoginAsync(Scanning, c.Setup.Reader.Email!);
        using var foreign = await FakeClamd.LoginAsync(Scanning, other.Ops.Email!);
        var marker = Guid.NewGuid().ToString("N");
        var content = Evidence(marker);

        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, c.Delivery.Id, "x.pdf", "application/pdf", content, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(foreign, c.Delivery.Id, "x.pdf", "application/pdf", content, null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(ops, c.Delivery.Id, "x.exe", "application/x-msdownload", content, null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(ops, c.Delivery.Id, "x.pdf", "application/pdf", Encoding.ASCII.GetBytes(marker), null)).StatusCode);
        var big = new byte[(2 * 1024 * 1024) + 1];
        content.CopyTo(big, 0);
        Assert.False((await UploadAsync(ops, c.Delivery.Id, "buyuk.pdf", "application/pdf", big, null)).IsSuccessStatusCode);
        Assert.Equal(0, await EvidenceFileCountAsync(c.Setup.Tenant.Id));

        // Sayı sınırı dolunca on birinci kanıt taranmaz.
        for (var i = 0; i < 10; i++)
        {
            await AddEvidenceOkAsync(ops, c.Delivery.Id, Evidence($"dolu-{i}"));
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(ops, c.Delivery.Id, "x.pdf", "application/pdf", content, null)).StatusCode);
        Assert.Equal(10, await EvidenceFileCountAsync(c.Setup.Tenant.Id));

        // İptal edilmiş teslimata kanıt eklenmez.
        var current = (await FulfillmentAsync(ops, c.Order.Id)).Deliveries.Single();
        await OkAsync(await ActionAsync(ops, current, "cancel", "Vazgeçildi"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UploadAsync(ops, c.Delivery.Id, "x.pdf", "application/pdf", content, null)).StatusCode);

        Assert.DoesNotContain(Clamd.Streams, stream => Encoding.ASCII.GetString(stream).Contains(marker, StringComparison.Ordinal));
        Assert.Equal(10, await EvidenceFileCountAsync(c.Setup.Tenant.Id));
    }

    [Fact]
    public async Task Evidence_above_the_storage_limit_is_rejected_before_scanning()
    {
        var host = FakeClamd.Host(factory, "order-evidence-scan-small-limit", Clamd.Port)
            .WithWebHostBuilder(builder => builder.UseSetting("Storage:MaxFileBytes", "1024"));
        var c = await DeliveryCaseAsync();
        using var ops = await FakeClamd.LoginAsync(host, c.Setup.Ops.Email!);
        var before = await EvidenceStateAsync(ops, c);
        var marker = Guid.NewGuid().ToString("N");

        await AssertFileRejectedAsync(await UploadAsync(ops, c.Delivery.Id, "a.pdf", "application/pdf", Evidence(marker, 2000), null));

        Assert.Equal(before, await EvidenceStateAsync(ops, c));
        Assert.DoesNotContain(Clamd.Streams, stream => Encoding.ASCII.GetString(stream).Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Legacy_evidence_stays_downloadable_and_the_job_moves_it_once_per_tenant()
    {
        var c = await DeliveryCaseAsync();
        var other = await DeliveryCaseAsync();
        using var ops = await LoginAsync(c.Setup.Ops);
        using var otherOps = await LoginAsync(other.Setup.Ops);
        var bytes = Evidence("eski");
        var mine = await LegacyEvidenceAsync(ops, c, bytes);
        var foreignBytes = Evidence("yabanci");
        var foreign = await LegacyEvidenceAsync(otherOps, other, foreignBytes);
        var version = (await FulfillmentAsync(ops, c.Order.Id)).Deliveries.Single().Version;
        var history = (await ops.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{c.Order.Id}/history"))!.Count;

        Assert.Equal(bytes, await ops.GetByteArrayAsync(EvidenceUrl(c.Delivery.Id, mine)));

        // İş yalnızca kendi tenant'ının satırını taşır; eski içerik sütunu, teslimat sürümü ve tarihçe değişmez.
        Assert.Equal(new DeliveryEvidenceMoveRun(1, 0, 0), await MoveEvidenceAsync(c.Setup.Tenant.Id));
        var (fileId, contentBytes) = await EvidenceStorageAsync(c.Setup.Tenant.Id, mine);
        Assert.NotNull(fileId);
        Assert.Equal(bytes.Length, contentBytes);
        Assert.Equal("ModuleOwned|NotScanned|orders.delivery", await EvidenceFileAsync(c.Setup.Tenant.Id, fileId!.Value));
        Assert.Null((await EvidenceStorageAsync(other.Setup.Tenant.Id, foreign)).FileId);
        Assert.Equal(bytes, await ops.GetByteArrayAsync(EvidenceUrl(c.Delivery.Id, mine)));
        Assert.Equal(version, (await FulfillmentAsync(ops, c.Order.Id)).Deliveries.Single().Version);
        Assert.Equal(history, (await ops.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{c.Order.Id}/history"))!.Count);

        Assert.Equal(new DeliveryEvidenceMoveRun(0, 0, 0), await MoveEvidenceAsync(c.Setup.Tenant.Id));
        Assert.Equal(1, await EvidenceFileCountAsync(c.Setup.Tenant.Id));

        // Öteki firma bu dosyayı alamaz; kendi turu kendi satırını taşır.
        Assert.Equal(HttpStatusCode.NotFound, (await otherOps.GetAsync(EvidenceUrl(c.Delivery.Id, mine))).StatusCode);
        using var otherAdmin = await LoginAsync(other.Setup.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/files/{fileId}/content")).StatusCode);
        Assert.Equal(new DeliveryEvidenceMoveRun(1, 0, 0), await MoveEvidenceAsync(other.Setup.Tenant.Id));
        Assert.Equal(foreignBytes, await otherOps.GetByteArrayAsync(EvidenceUrl(other.Delivery.Id, foreign)));
    }

    [Fact]
    public async Task Oversized_or_empty_evidence_does_not_stop_the_move_and_a_read_only_module_does_not_run_it()
    {
        var host = factory.SharedHost("order-evidence-small-limit", builder => builder.UseSetting("Storage:MaxFileBytes", "1024"));
        var c = await DeliveryCaseAsync();
        using var ops = await LoginAsync(c.Setup.Ops);
        var bigBytes = Evidence("buyuk", 2000);
        var big = await LegacyEvidenceAsync(ops, c, bigBytes);
        var empty = await LegacyEvidenceAsync(ops, c, Evidence("bos"));
        var small = await LegacyEvidenceAsync(ops, c, Evidence("kucuk"));
        await SqlAsync(c.Setup.Tenant.Id, "UPDATE orders.DeliveryEvidence SET Content = 0x WHERE Id = {0}", empty);

        Assert.Equal(new DeliveryEvidenceMoveRun(1, 1, 1), await MoveEvidenceAsync(c.Setup.Tenant.Id, host));
        Assert.Null((await EvidenceStorageAsync(c.Setup.Tenant.Id, big)).FileId);
        Assert.Null((await EvidenceStorageAsync(c.Setup.Tenant.Id, empty)).FileId);
        Assert.NotNull((await EvidenceStorageAsync(c.Setup.Tenant.Id, small)).FileId);
        using var limited = await FakeClamd.LoginAsync(host, c.Setup.Ops.Email!);
        Assert.Equal(bigBytes, await limited.GetByteArrayAsync(EvidenceUrl(c.Delivery.Id, big)));

        await factory.SetEntitlementEndAsync(c.Setup.Tenant.Id, "orders", DateTimeOffset.UtcNow.AddDays(-400));
        var run = await factory.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(EvidenceJob, c.Setup.Tenant.Id, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.ModuleNotAllowed, run.Status);
        Assert.Null((await EvidenceStorageAsync(c.Setup.Tenant.Id, big)).FileId);
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_to_storage_does_not_stop_the_move_and_is_retried_later()
    {
        const string Unwritable = "depoya-yazilamaz";
        var host = factory.SharedHost("order-evidence-failing-storage", builder => builder.ConfigureTestServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IBlobStorage));
            services.AddSingleton<IBlobStorage>(sp => new FailingPutStorage((IBlobStorage)original.ImplementationFactory!(sp), Unwritable));
        }));
        var c = await DeliveryCaseAsync();
        using var ops = await LoginAsync(c.Setup.Ops);
        // İş satırları oluşturulma sırasıyla işler: bozuk satır önce gelir.
        var brokenBytes = Evidence(Unwritable);
        var broken = await LegacyEvidenceAsync(ops, c, brokenBytes);
        var fine = await LegacyEvidenceAsync(ops, c, Evidence("saglam"));

        Assert.Equal(new DeliveryEvidenceMoveRun(1, 1, 0), await MoveEvidenceAsync(c.Setup.Tenant.Id, host));

        Assert.Null((await EvidenceStorageAsync(c.Setup.Tenant.Id, broken)).FileId);
        Assert.NotNull((await EvidenceStorageAsync(c.Setup.Tenant.Id, fine)).FileId);
        Assert.Equal(1, await EvidenceFileCountAsync(c.Setup.Tenant.Id));
        Assert.Equal(brokenBytes, await ops.GetByteArrayAsync(EvidenceUrl(c.Delivery.Id, broken)));
        Assert.Equal(new DeliveryEvidenceMoveRun(1, 0, 0), await MoveEvidenceAsync(c.Setup.Tenant.Id));
        Assert.Equal(brokenBytes, await ops.GetByteArrayAsync(EvidenceUrl(c.Delivery.Id, broken)));
    }

    [Fact]
    public async Task A_version_conflict_leaves_neither_the_evidence_nor_the_file_row()
    {
        // Teslimat sürümü okunduktan sonra, güncellemeden önce (tarama sırasında) ilerletilir: yükleme eski sürümle kaydetmeye çalışır.
        var onScan = new ScanCallback();
        var host = factory.SharedHost("order-evidence-version-conflict", builder => builder.ConfigureTestServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IFileScanGate));
            services.AddScoped<IFileScanGate>(sp => new CallbackScanGate(
                (IFileScanGate)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!), onScan));
        }));
        var c = await DeliveryCaseAsync();
        using var ops = await FakeClamd.LoginAsync(host, c.Setup.Ops.Email!);
        var history = (await ops.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{c.Order.Id}/history"))!.Count;
        // Kurulum akışı (teklif PDF'i) kendi dosya denetim satırlarını yazar; yalnız yüklemenin eklediği sayılır.
        var fileAudits = await FileAuditCountAsync(c.Setup.Tenant.Id);
        onScan.Run = () => SqlAsync(c.Setup.Tenant.Id, "UPDATE orders.Deliveries SET Version = Version + 1 WHERE Id = {0}", c.Delivery.Id);

        var response = await UploadAsync(ops, c.Delivery.Id, "a.pdf", "application/pdf", Evidence("yaris"), null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty((await FulfillmentAsync(ops, c.Order.Id)).Deliveries.Single().Evidence);
        Assert.Equal(history, (await ops.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{c.Order.Id}/history"))!.Count);
        Assert.Equal(0, await EvidenceFileCountAsync(c.Setup.Tenant.Id));
        Assert.Equal(fileAudits, await FileAuditCountAsync(c.Setup.Tenant.Id));
    }

    [Fact]
    public async Task Tenant_export_includes_stored_evidence_and_tenant_delete_removes_it()
    {
        var c = await DeliveryCaseAsync();
        using var ops = await LoginAsync(c.Setup.Ops);
        var bytes = Evidence("aktarim");
        await AddEvidenceOkAsync(ops, c.Delivery.Id, bytes);
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));

        try
        {
            using var scope = factory.Services.CreateScope();
            var transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();

            await transfer.ExportAsync(c.Setup.Tenant.Id, directory, CancellationToken.None);

            Assert.Contains("tutanak.pdf", await File.ReadAllTextAsync(Path.Combine(directory, "core.StoredFiles.json")));
            Assert.Contains(Directory.EnumerateFiles(Path.Combine(directory, "files")), path => File.ReadAllBytes(path).SequenceEqual(bytes));

            await transfer.DeleteAsync(c.Setup.Tenant.Id, CancellationToken.None);
            Assert.False(Directory.Exists(Path.Combine(factory.BlobRoot, c.Setup.Tenant.Id.ToString("N"))));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("en")]
    [InlineData("az")]
    public async Task The_move_job_has_a_name_in_every_language(string language)
    {
        using var client = factory.CreateClient();

        Assert.Contains($"\"sysjobs.job.{EvidenceJob}\"", await client.GetStringAsync($"/api/i18n/{language}"));
    }

    // ---- kanıt yardımcıları

    private sealed class ScanCallback
    {
        public Func<Task> Run { get; set; } = () => Task.CompletedTask;
    }

    private sealed class CallbackScanGate(IFileScanGate inner, ScanCallback callback) : IFileScanGate
    {
        public async Task<FileScanOutcome> ScanAsync(RecordRef owner, string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            var outcome = await inner.ScanAsync(owner, fileName, content, cancellationToken);
            await callback.Run();
            return outcome;
        }
    }

    /// <summary>İçinde işaret geçen içeriği yazamayan, gerisini gerçek depoya aktaran depo.</summary>
    private sealed class FailingPutStorage(IBlobStorage inner, string marker) : IBlobStorage
    {
        public async Task PutAsync(Guid tenantId, string key, Stream content, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            if (Encoding.ASCII.GetString(buffer.ToArray()).Contains(marker, StringComparison.Ordinal))
            {
                throw new IOException("Depoya yazılamıyor.");
            }

            buffer.Position = 0;
            await inner.PutAsync(tenantId, key, buffer, cancellationToken);
        }

        public Task<Stream?> OpenReadAsync(Guid tenantId, string key, CancellationToken cancellationToken) => inner.OpenReadAsync(tenantId, key, cancellationToken);

        public Task DeleteAsync(Guid tenantId, string key, CancellationToken cancellationToken) => inner.DeleteAsync(tenantId, key, cancellationToken);

        public Task<int> ExportTenantAsync(Guid tenantId, string directory, CancellationToken cancellationToken) =>
            inner.ExportTenantAsync(tenantId, directory, cancellationToken);

        public IAsyncEnumerable<StoredBlob> ListAsync(Guid tenantId, CancellationToken cancellationToken) => inner.ListAsync(tenantId, cancellationToken);

        public Task<int> DeleteTenantAsync(Guid tenantId, CancellationToken cancellationToken) => inner.DeleteTenantAsync(tenantId, cancellationToken);

        public Task CheckAsync(CancellationToken cancellationToken) => inner.CheckAsync(cancellationToken);
    }

    private static byte[] Evidence(string marker, int padding = 0) =>
        Encoding.ASCII.GetBytes($"%PDF-1.7\n{marker} {Guid.NewGuid():N}\n{new string('x', padding)}\n%%EOF");

    private static string EvidenceUrl(Guid deliveryId, Guid evidenceId) => $"/api/orders/deliveries/{deliveryId}/evidence/{evidenceId}";

    private async Task<DeliveryCase> DeliveryCaseAsync()
    {
        var s = await SetUpAsync();
        using var sales = await LoginAsync(s.Sales);
        using var ops = await LoginAsync(s.Ops);
        var order = await AcceptedOrderAsync(s, sales, ops);
        var line = (await FulfillmentAsync(ops, order.Id)).Products.Single();
        var delivery = await PlanAsync(ops, order.Id, new DateOnly(2026, 12, 5), (line.LineId, 2m));
        return new DeliveryCase(s, order, line.LineId, delivery);
    }

    private async Task<Guid> AddEvidenceOkAsync(HttpClient client, Guid deliveryId, byte[] content)
    {
        var delivery = await OkAsync(await UploadAsync(client, deliveryId, "tutanak.pdf", "application/pdf", content, null));
        var sha = Convert.ToHexString(SHA256.HashData(content));
        return delivery.Evidence.Single(e => string.Equals(e.Sha256, sha, StringComparison.OrdinalIgnoreCase)).Id;
    }

    /// <summary>Kanıtı taşımadan önceki hâline çevirir: içerik satırda, dosya kimliği boş, depoda üst veri yok.</summary>
    private async Task<Guid> LegacyEvidenceAsync(HttpClient client, DeliveryCase c, byte[] content)
    {
        var id = await AddEvidenceOkAsync(client, c.Delivery.Id, content);
        var (fileId, _) = await EvidenceStorageAsync(c.Setup.Tenant.Id, id);
        await SqlAsync(c.Setup.Tenant.Id, "UPDATE orders.DeliveryEvidence SET FileId = NULL, Content = {1} WHERE Id = {0}", id, content);
        await SqlAsync(c.Setup.Tenant.Id, "DELETE FROM core.StoredFiles WHERE Id = {0}", fileId!.Value);
        return id;
    }

    private static async Task AssertFileRejectedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
        Assert.Contains("file", problem.Errors.Keys);
    }

    /// <summary>Reddedilen yüklemenin değiştirmemesi gerekenlerin tek satırlık özeti.</summary>
    private async Task<string> EvidenceStateAsync(HttpClient client, DeliveryCase c)
    {
        var delivery = (await FulfillmentAsync(client, c.Order.Id)).Deliveries.Single();
        var history = (await client.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{c.Order.Id}/history"))!.Count;
        return string.Join('|', delivery.Version, delivery.Evidence.Count, history, await EvidenceFileCountAsync(c.Setup.Tenant.Id));
    }

    private async Task<(Guid? FileId, int ContentBytes)> EvidenceStorageAsync(Guid tenantId, Guid id)
    {
        var fileId = await factory.ScalarAsync<string>(tenantId, $"SELECT CONVERT(nvarchar(36), FileId) FROM {EvidenceTable} WHERE Id = @id", ("@id", id));
        var bytes = await factory.ScalarAsync<int>(tenantId, $"SELECT CAST(DATALENGTH(Content) AS int) FROM {EvidenceTable} WHERE Id = @id", ("@id", id));
        return (fileId is null ? null : Guid.Parse(fileId), bytes);
    }

    private Task<string?> EvidenceFileAsync(Guid tenantId, Guid fileId) => factory.ScalarAsync<string>(
        tenantId, "SELECT CONCAT(Classification, '|', ScanStatus, '|', EntityKey) FROM core.StoredFiles WHERE Id = @id", ("@id", fileId));

    private Task<int> FileAuditCountAsync(Guid tenantId) =>
        factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.AuditLog WHERE EntityKey = 'core.file'");

    private Task<int> EvidenceFileCountAsync(Guid tenantId) =>
        factory.ScalarAsync<int>(tenantId, "SELECT COUNT(*) FROM core.StoredFiles WHERE EntityKey = 'orders.delivery'");

    private async Task<DeliveryEvidenceMoveRun> MoveEvidenceAsync(Guid tenantId, WebApplicationFactory<Program>? host = null)
    {
        var run = await (host ?? factory).Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(EvidenceJob, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return Assert.IsType<DeliveryEvidenceMoveRun>(run.Result!.Details);
    }
}
