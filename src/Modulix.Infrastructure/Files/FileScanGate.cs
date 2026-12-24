using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Files;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Infrastructure.Files;

/// <summary>
/// <see cref="IFileScanGate"/> uygulaması. Zararlı içerik reddi ayrı kapsamda denetime yazılır (<see cref="Audit.RecordViewAudit"/> kalıbı): isteğin
/// izlediği değişiklikler kaydedilmez ve ret, çağıranın işlemi ne olursa olsun kalıcıdır. İçerik hiçbir yere yazılmaz.
/// </summary>
internal sealed class FileScanGate(
    IFileScanner scanner,
    ITenantContextAccessor tenantAccessor,
    ITenantScopeFactory tenantScopes,
    IOptions<FileStorageOptions> options,
    ILogger<FileScanGate> logger) : IFileScanGate
{
    public async Task<FileScanOutcome> ScanAsync(RecordRef owner, string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        TenantContext tenant = tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant yok.");
        byte[] copy = content.ToArray();
        FileScanOptions scan = options.Value.Scan;
        if (scan.Provider == FileScanProvider.None)
        {
            return Accept(copy, FileScanStatus.NotScanned);
        }

        FileScanResult result = await scanner.ScanAsync(copy, cancellationToken);
        switch (result.Verdict)
        {
            case FileScanVerdict.Clean:
                return Accept(copy, FileScanStatus.Clean);
            case FileScanVerdict.Infected:
                logger.LogWarning("Zararlı içerik reddedildi (tenant {TenantId}, {EntityKey} {RecordId}).", tenant.TenantId, owner.EntityKey, owner.Id);
                await AuditRejectionAsync(tenant, owner, fileName, copy, result.Detail);
                return new FileScanOutcome(null, ServerMessages.File.Infected);
            default:
                if (scan.OnUnavailable == FileScanUnavailablePolicy.Allow)
                {
                    logger.LogWarning("Dosya taranamadı ({Reason}); ayar gereği taranmadan kabul edildi (tenant {TenantId}).", result.Detail, tenant.TenantId);
                    return Accept(copy, FileScanStatus.NotScanned);
                }

                logger.LogWarning("Dosya taranamadı ({Reason}); yükleme reddedildi (tenant {TenantId}).", result.Detail, tenant.TenantId);
                return new FileScanOutcome(null, ServerMessages.File.ScanUnavailable);
        }
    }

    private static FileScanOutcome Accept(byte[] content, string scanStatus) => new(new ScannedContent(content, scanStatus), null);

    private async Task AuditRejectionAsync(TenantContext tenant, RecordRef owner, string fileName, byte[] content, string? signature)
    {
        try
        {
            await using AsyncServiceScope scope = tenantScopes.Create(tenant);
            JsonObject values = new()
            {
                ["fileName"] = fileName,
                ["sizeBytes"] = content.Length,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(content)),
                ["entityKey"] = owner.EntityKey,
                ["recordId"] = owner.Id.ToString(),
                ["signature"] = signature,
            };

            // Dosya oluşmadığı için kayıt kimliği yenidir; bağlı kayıt değerlerdedir.
            scope.ServiceProvider.GetRequiredService<IAuditWriter>().Add(new AuditEntry(
                tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.File, Guid.CreateVersion7(), AuditAction.UploadRejected,
                RecordDiff.Compute(null, values), ExecutionSource.Api, Activity.Current?.TraceId.ToString()));

            // İstemci vazgeçse de tespit edilen ret kayda geçer.
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Reddedilen yükleme denetim kaydına yazılamadı (tenant {TenantId}).", tenant.TenantId);
        }
    }
}
