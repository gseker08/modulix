using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using System.Net.Mail;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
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

    /// <summary>
    /// Yeni bağlantı üretir; varsa etkin bağlantıları (ana ve e-posta bildirimi) aynı işlemde iptal eder (eski bağlantı çalışmaz).
    /// <paramref name="notifyEmail"/> doluysa durum değişince müşteriye e-posta gider (geçersiz adres 422, alan <c>notifyEmail</c>).
    /// </summary>
    Task<RecordResult<TrackingLinkIssuedDto>> IssueAsync(Guid shipmentId, string? notifyEmail, CancellationToken cancellationToken);

    /// <summary>Etkin ana bağlantının müşteri e-posta adresini değiştirir; boş adres bildirimi kapatır. Etkin ana bağlantı yoksa 409.</summary>
    Task<RecordResult<bool>> SetNotifyAsync(Guid shipmentId, string? email, CancellationToken cancellationToken);

    /// <summary>Etkin bağlantıyı iptal eder; etkin bağlantı yoksa bir şey yapmaz.</summary>
    Task<RecordResult<bool>> RevokeAsync(Guid shipmentId, CancellationToken cancellationToken);
}

internal sealed class TrackingLinks(
    IRecordPipeline pipeline, LogisticsStoreContext context, TrackingLinkWriteSlot slot, ITenantSettingReader settings, ICurrentTenantInfo tenantInfo,
    ICurrentAccess access) : ITrackingLinks
{
    public const string IssuedReason = "logistics.tracking-link.issued";
    public const string RevokedReason = "logistics.tracking-link.revoked";
    public const string NotifySetReason = "logistics.tracking-link.notify-set";
    public const string NotifiedReason = "logistics.tracking-link.notified";

    public async Task<RecordResult<TrackingLinkStatusDto>> StatusAsync(Guid shipmentId, CancellationToken cancellationToken)
    {
        var shipment = await pipeline.GetAsync(new RecordRef(LogisticsModule.Entities.Shipment, shipmentId), cancellationToken);
        if (!shipment.IsSuccess)
        {
            return RecordResult<TrackingLinkStatusDto>.Fail(shipment.Error!);
        }

        // Bağlantı yalnız sevkiyatın sorumlusuna görünür: sevkiyatı başka yoldan okuyana (sürücü) "etkin bağlantı yok" denir.
        var active = !await OwnsShipmentAsync(shipment.Value!, RecordScopeOperation.Read, cancellationToken)
            ? null
            : await context.Data.Set<ShipmentTrackingLink>().AsNoTracking()
                .Where(l => l.ShipmentId == shipmentId && l.RevokedAt == null && l.NotifiedStatus == null)
                .Select(l => new { l.CreatedAt, l.NotifyEmail }).FirstOrDefaultAsync(cancellationToken);
        bool notifyEnabled = active?.NotifyEmail is not null;

        // Adres kişisel veridir: yalnız sevkiyat yazma iznine sahip olana döner; okuyana yalnız bildirimin açık olduğu söylenir.
        string? address = notifyEnabled && await access.HasPermissionAsync(LogisticsModule.Permissions.ShipmentsWrite, cancellationToken) ? active!.NotifyEmail : null;
        return RecordResult<TrackingLinkStatusDto>.Ok(new TrackingLinkStatusDto(
            await TrackingSetting.IsEnabledAsync(settings, cancellationToken), active is not null, active?.CreatedAt, notifyEnabled, address));
    }

    public async Task<RecordResult<TrackingLinkIssuedDto>> IssueAsync(Guid shipmentId, string? notifyEmail, CancellationToken cancellationToken)
    {
        if (!TrackingNotifyAddress.TryNormalize(notifyEmail, out string? address))
        {
            return RecordResult<TrackingLinkIssuedDto>.Fail(RecordErrorCode.ValidationFailed, LogisticsMessages.Tracking.NotifyEmailInvalid,
                [new RecordFieldError("notifyEmail", LogisticsMessages.Tracking.NotifyEmailInvalid)]);
        }

        var shipment = await pipeline.GetAsync(new RecordRef(LogisticsModule.Entities.Shipment, shipmentId), cancellationToken);
        if (!shipment.IsSuccess)
        {
            return RecordResult<TrackingLinkIssuedDto>.Fail(shipment.Error!);
        }

        if (!await OwnsShipmentAsync(shipment.Value!, RecordScopeOperation.Update, cancellationToken))
        {
            return RecordResult<TrackingLinkIssuedDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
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
                slot.NotifyEmail = address;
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

    public async Task<RecordResult<bool>> SetNotifyAsync(Guid shipmentId, string? email, CancellationToken cancellationToken)
    {
        if (!TrackingNotifyAddress.TryNormalize(email, out string? address))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.ValidationFailed, LogisticsMessages.Tracking.NotifyEmailInvalid,
                [new RecordFieldError("email", LogisticsMessages.Tracking.NotifyEmailInvalid)]);
        }

        var shipment = await pipeline.GetAsync(new RecordRef(LogisticsModule.Entities.Shipment, shipmentId), cancellationToken);
        if (!shipment.IsSuccess)
        {
            return RecordResult<bool>.Fail(shipment.Error!);
        }

        // Bağlantının var olup olmadığı yanıttan anlaşılmaz: sorumlu kapsamında olmayan baştan reddedilir.
        if (!await OwnsShipmentAsync(shipment.Value!, RecordScopeOperation.Update, cancellationToken))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
        }

        try
        {
            return await pipeline.RunAtomicAsync(async ct =>
            {
                Guid? mainId = await context.Data.Set<ShipmentTrackingLink>().AsNoTracking()
                    .Where(l => l.ShipmentId == shipmentId && l.RevokedAt == null && l.NotifiedStatus == null)
                    .Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
                if (mainId is not { } id)
                {
                    return RecordResult<bool>.Fail(RecordErrorCode.Conflict, LogisticsMessages.Tracking.NoActiveLink);
                }

                slot.SetNotify = true;
                slot.NotifyEmail = address;
                var updated = await pipeline.UpdateAsync(
                    new RecordCommand(LogisticsModule.Entities.TrackingLink, id, new JsonObject(), null) { Reason = NotifySetReason }, ct);
                slot.Clear();
                return updated.IsSuccess ? RecordResult<bool>.Ok(true) : RecordResult<bool>.Fail(updated.Error!);
            }, cancellationToken);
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

        // Bağlantının var olup olmadığı yanıttan anlaşılmaz: sorumlu kapsamında olmayan baştan reddedilir.
        if (!await OwnsShipmentAsync(shipment.Value!, RecordScopeOperation.Update, cancellationToken))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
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

    /// <summary>Sevkiyatın sorumlusu (sürücü bağı hariç) işlemin kapsamında mı?</summary>
    private Task<bool> OwnsShipmentAsync(RecordData shipment, RecordScopeOperation operation, CancellationToken cancellationToken) =>
        LogisticsOwnerScope.OwnsAsync(
            context.Access, LogisticsModule.Entities.Shipment,
            Guid.TryParse(shipment.Values["ownerId"]?.GetValue<string>(), out Guid owner) ? owner : null, operation, cancellationToken);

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

/// <summary>Müşteri takip e-postası adresi doğrulaması: tek geçerli adres (görünen ad yok), en çok 254 karakter.</summary>
internal static class TrackingNotifyAddress
{
    /// <summary>Boş değer geçerlidir (<paramref name="normalized"/> null: bildirim yok); geçersiz adreste false.</summary>
    public static bool TryNormalize(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > ShipmentTrackingLink.NotifyEmailMaxLength
            || !MailAddress.TryCreate(trimmed, out MailAddress? parsed)
            || !string.Equals(parsed.Address, trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }
}
