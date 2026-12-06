using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Takip bağlantısı yazma yuvası: <see cref="Lifecycle.ITrackingLinks"/> belirtecin özetini (ve iptalde bayrağı) kayıt boru hattına bu yuva üzerinden
/// verir; özet genel kayıt alanı değildir, genel uçtan bağlantı üretilemez ya da iptal edilemez. Kapsamlıdır, istek bitince yok olur.
/// </summary>
internal sealed class TrackingLinkWriteSlot
{
    public string? TokenHash { get; set; }

    public bool Revoke { get; set; }

    public bool IsOpen => TokenHash is not null || Revoke;

    public void Clear()
    {
        TokenHash = null;
        Revoke = false;
    }
}

/// <summary>
/// Takip bağlantısı deposu (müşteri takip sayfası). Yazma yalnızca <see cref="Lifecycle.ITrackingLinks"/> ile olur: boru hattı izin (sevkiyat yazma),
/// denetim kaydı ve işlem bütünlüğünü sağlar; belirtecin özeti kayda alan olarak çıkmaz, denetim kaydına girmez. Silinmez; iptal edilen bağlantı
/// <c>revokedAt</c> ile kalır.
/// </summary>
internal sealed class TrackingLinkRecordStore(LogisticsStoreContext context, TrackingLinkWriteSlot slot) : LogisticsRecordStore<ShipmentTrackingLink>(context)
{
    public override string EntityKey => LogisticsModule.Entities.TrackingLink;

    protected override string ReadPermission => LogisticsModule.Permissions.ShipmentsRead;

    protected override string WritePermission => LogisticsModule.Permissions.ShipmentsWrite;

    protected override ServerMessage? CreateBlockedMessage => slot.TokenHash is null ? LogisticsMessages.Tracking.ViaService : null;

    protected override IReadOnlyList<RecordField<ShipmentTrackingLink>> Fields { get; } =
    [
        Field.Reference<ShipmentTrackingLink, Shipment>("shipmentId", LogisticsMessages.NotFound.Shipment, l => l.ShipmentId, (l, v) => l.ShipmentId = v!.Value, required: true, createOnly: true),
        Field.Computed<ShipmentTrackingLink>("revokedAt", l => l.RevokedAt is { } at ? JsonValue.Create(at.ToString("O", CultureInfo.InvariantCulture)) : null),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ShipmentTrackingLink>> Filters { get; } = new Dictionary<string, RecordFilter<ShipmentTrackingLink>>
    {
        ["shipmentId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(l => l.ShipmentId == id) : null,
    };

    protected override IOrderedQueryable<ShipmentTrackingLink> Order(IQueryable<ShipmentTrackingLink> source) =>
        source.OrderByDescending(l => l.CreatedAt);

    protected override IQueryable<ShipmentTrackingLink> Search(IQueryable<ShipmentTrackingLink> source, string term) => source.Where(l => false);

    protected override Task BeforeDeleteAsync(ShipmentTrackingLink entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(LogisticsMessages.Tracking.ViaService);

    protected override Task AppliedAsync(ShipmentTrackingLink entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (isNew)
        {
            entity.TokenHash = slot.TokenHash ?? throw new RecordConflictException(LogisticsMessages.Tracking.ViaService);
        }
        else if (slot.Revoke)
        {
            entity.Revoke(null, DateTimeOffset.UtcNow);
        }
        else
        {
            throw new RecordConflictException(LogisticsMessages.Tracking.ViaService);
        }

        return Task.CompletedTask;
    }
}
