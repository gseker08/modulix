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

    /// <summary>Ana bağlantı oluşturulurken kaydedilecek müşteri e-posta adresi (doğrulanmış; boşsa bildirim yok).</summary>
    public string? NotifyEmail { get; set; }

    /// <summary>Doluysa oluşturulan satır bu durum için e-posta bildirimi bağlantısıdır (sistem üretimi).</summary>
    public string? NotifiedStatus { get; set; }

    /// <summary>Ana bağlantıda adres güncelleme (değer <see cref="NotifyEmail"/>; boş = bildirimi kapat).</summary>
    public bool SetNotify { get; set; }

    public bool IsOpen => TokenHash is not null || Revoke || SetNotify;

    public void Clear()
    {
        TokenHash = null;
        Revoke = false;
        NotifyEmail = null;
        NotifiedStatus = null;
        SetNotify = false;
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

    protected override string? OwnerScopeKey => LogisticsModule.Entities.Shipment;

    protected override bool ChecksScopeOnCreate => true;

    /// <summary>Takip bağlantısı yalnız sevkiyatın sorumlusuna aittir (okuma ve yazma; sürücüye açılmaz).</summary>
    protected override Task<bool> CanWriteAsync(ShipmentTrackingLink entity, CancellationToken cancellationToken) =>
        LogisticsOwnerScope.OwnsShipmentAsync(Context, entity.ShipmentId, cancellationToken);

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        record.Values["shipmentId"] is { } shipment
        && await LogisticsOwnerScope.RestrictToOwners(
                Context.ScopedSet<Shipment>().Where(s => s.Id == Guid.Parse(shipment.GetValue<string>())), owners)
            .AnyAsync(cancellationToken);

    protected override IQueryable<ShipmentTrackingLink> ScopeToOwners(IQueryable<ShipmentTrackingLink> source, IReadOnlySet<Guid> owners)
    {
        var shipments = LogisticsOwnerScope.RestrictToOwners(Context.ScopedSet<Shipment>(), owners).Select(s => s.Id);
        return source.Where(l => shipments.Contains(l.ShipmentId));
    }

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
            entity.NotifiedStatus = slot.NotifiedStatus;
            entity.NotifyEmail = slot.NotifiedStatus is null ? slot.NotifyEmail : null;
        }
        else if (slot.SetNotify)
        {
            if (!entity.IsMain || entity.IsRevoked)
            {
                throw new RecordConflictException(LogisticsMessages.Tracking.ViaService);
            }

            entity.SetNotifyEmail(slot.NotifyEmail);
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
