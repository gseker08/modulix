using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Lifecycle;

/// <summary>
/// Sevkiyatın müşteri takip bağlantısı yönetimi (oturumlu). Sevkiyata erişim kayıt boru hattıyla doğrulanır (izin ve görünürlük; bulunamazsa 404).
/// Üretme ve iptal boru hattından geçer (sevkiyat yazma izni, denetim kaydı <c>logistics.tracking-link.issued</c> / <c>.revoked</c>, yalnız eylem ve
/// sevkiyat kimliği); ham belirteç yalnız üretme yanıtındadır, hiçbir kayda yazılmaz. Sevkiyatın sürümü artmaz. Ayar kapalıysa üretme 409'dur.
/// </summary>
public interface ITrackingLinks
{
    Task<RecordResult<TrackingLinkStatusDto>> StatusAsync(Guid shipmentId, CancellationToken cancellationToken);

    /// <summary>Yeni bağlantı üretir; varsa etkin bağlantıyı aynı işlemde iptal eder (eski bağlantı çalışmaz).</summary>
    Task<RecordResult<TrackingLinkIssuedDto>> IssueAsync(Guid shipmentId, CancellationToken cancellationToken);

    /// <summary>Etkin bağlantıyı iptal eder; etkin bağlantı yoksa bir şey yapmaz.</summary>
    Task<RecordResult<bool>> RevokeAsync(Guid shipmentId, CancellationToken cancellationToken);
}

internal sealed class TrackingLinks(
    IRecordPipeline pipeline, LogisticsStoreContext context, TrackingLinkWriteSlot slot, ITenantSettingReader settings, ICurrentTenantInfo tenantInfo) : ITrackingLinks
{
    public const string IssuedReason = "logistics.tracking-link.issued";
    public const string RevokedReason = "logistics.tracking-link.revoked";

    public async Task<RecordResult<TrackingLinkStatusDto>> StatusAsync(Guid shipmentId, CancellationToken cancellationToken)
    {
        var shipment = await pipeline.GetAsync(new RecordRef(LogisticsModule.Entities.Shipment, shipmentId), cancellationToken);
        if (!shipment.IsSuccess)
        {
            return RecordResult<TrackingLinkStatusDto>.Fail(shipment.Error!);
        }

        var active = await context.Data.Set<ShipmentTrackingLink>().AsNoTracking()
            .Where(l => l.ShipmentId == shipmentId && l.RevokedAt == null && l.NotifiedStatus == null)
            .Select(l => (DateTimeOffset?)l.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        return RecordResult<TrackingLinkStatusDto>.Ok(new TrackingLinkStatusDto(await TrackingSetting.IsEnabledAsync(settings, cancellationToken), active is not null, active));
    }

    public async Task<RecordResult<TrackingLinkIssuedDto>> IssueAsync(Guid shipmentId, CancellationToken cancellationToken)
    {
        var shipment = await pipeline.GetAsync(new RecordRef(LogisticsModule.Entities.Shipment, shipmentId), cancellationToken);
        if (!shipment.IsSuccess)
        {
            return RecordResult<TrackingLinkIssuedDto>.Fail(shipment.Error!);
        }

        if (!await TrackingSetting.IsEnabledAsync(settings, cancellationToken))
        {
            return RecordResult<TrackingLinkIssuedDto>.Fail(RecordErrorCode.Conflict, LogisticsMessages.Tracking.Disabled);
        }

        if (await tenantInfo.GetAsync(cancellationToken) is not { } tenant)
        {
            return RecordResult<TrackingLinkIssuedDto>.Fail(RecordErrorCode.NoActiveTenant, LogisticsMessages.Tracking.LinkInvalid);
        }

        var token = TrackingToken.Create();
        try
        {
            var result = await pipeline.RunAtomicAsync(async ct =>
            {
                var revoked = await RevokeCoreAsync(shipmentId, ct);
                if (!revoked.IsSuccess)
                {
                    return RecordResult<TrackingLinkIssuedDto>.Fail(revoked.Error!);
                }

                slot.TokenHash = TrackingToken.Hash(token);
                var created = await pipeline.CreateAsync(
                    new RecordCommand(LogisticsModule.Entities.TrackingLink, null, new JsonObject { ["shipmentId"] = shipmentId.ToString() }) { Reason = IssuedReason }, ct);
                slot.Clear();
                return created.IsSuccess
                    ? RecordResult<TrackingLinkIssuedDto>.Ok(new TrackingLinkIssuedDto(token, $"/takip/{tenant.Slug}#{token}"))
                    : RecordResult<TrackingLinkIssuedDto>.Fail(created.Error!);
            }, cancellationToken);
            return result;
        }
        catch (DbUpdateException)
        {
            // Aynı sevkiyat için eşzamanlı ikinci üretme: benzersiz etkin bağlantı dizini.
            return RecordResult<TrackingLinkIssuedDto>.Fail(RecordErrorCode.Conflict, LogisticsMessages.Tracking.Conflict);
        }
        finally
        {
            slot.Clear();
        }
    }

    public async Task<RecordResult<bool>> RevokeAsync(Guid shipmentId, CancellationToken cancellationToken)
    {
        var shipment = await pipeline.GetAsync(new RecordRef(LogisticsModule.Entities.Shipment, shipmentId), cancellationToken);
        if (!shipment.IsSuccess)
        {
            return RecordResult<bool>.Fail(shipment.Error!);
        }

        try
        {
            return await pipeline.RunAtomicAsync(ct => RevokeCoreAsync(shipmentId, ct), cancellationToken);
        }
        finally
        {
            slot.Clear();
        }
    }

    /// <summary>Sevkiyatın bütün etkin bağlantılarını (ana ve e-posta bildirimi) boru hattıyla iptal eder.</summary>
    private async Task<RecordResult<bool>> RevokeCoreAsync(Guid shipmentId, CancellationToken cancellationToken)
    {
        List<Guid> activeIds = await context.Data.Set<ShipmentTrackingLink>().AsNoTracking()
            .Where(l => l.ShipmentId == shipmentId && l.RevokedAt == null).Select(l => l.Id).ToListAsync(cancellationToken);
        if (activeIds.Count == 0)
        {
            return RecordResult<bool>.Ok(false);
        }

        foreach (Guid id in activeIds)
        {
            slot.Revoke = true;
            var updated = await pipeline.UpdateAsync(
                new RecordCommand(LogisticsModule.Entities.TrackingLink, id, new JsonObject(), null) { Reason = RevokedReason }, cancellationToken);
            slot.Clear();
            if (!updated.IsSuccess)
            {
                return RecordResult<bool>.Fail(updated.Error!);
            }
        }

        return RecordResult<bool>.Ok(true);
    }
}

/// <summary>Takip özelliği firma ayarı (<see cref="LogisticsModule.SettingKeys.TrackingEnabled"/>): varsayılan açık.</summary>
internal static class TrackingSetting
{
    public static async Task<bool> IsEnabledAsync(ITenantSettingReader settings, CancellationToken cancellationToken) =>
        !string.Equals(await settings.GetValueAsync(LogisticsModule.SettingKeys.TrackingEnabled, cancellationToken), "false", StringComparison.OrdinalIgnoreCase);
}
