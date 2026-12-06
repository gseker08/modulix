using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Settings;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Lifecycle;

/// <summary>
/// Herkese açık takip sayfasının arkasındaki servis (oturumsuz; kimlik doğrulama bağlantı belirtecine sahip olmaktır). Belirteç veritabanında yalnızca
/// özet olarak durur. Geçersiz biçim, bilinmeyen/iptal/eski belirteç, kapalı ayar ve kapanmış bağlantı ayırt edilmez: hepsi <c>null</c>.
/// Dönen görünüm beyaz listedir (<see cref="ShipmentTrackingViewDto"/>).
/// </summary>
public interface ITrackingPortal
{
    Task<ShipmentTrackingViewDto?> ViewAsync(string? token, CancellationToken cancellationToken);
}

internal sealed class TrackingPortal(LogisticsStoreContext context, ITenantSettingReader settings, TimeProvider time) : ITrackingPortal
{
    /// <summary>Aşama çizelgesinin sabit sırası (kamu durum anahtarları).</summary>
    private static readonly string[] StepKeys = ["pending", "planned", "loading", "in-transit", "delivered"];

    public async Task<ShipmentTrackingViewDto?> ViewAsync(string? token, CancellationToken cancellationToken)
    {
        if (!TrackingToken.LooksValid(token) || !await TrackingSetting.IsEnabledAsync(settings, cancellationToken))
        {
            return null;
        }

        var hash = TrackingToken.Hash(token!);
        var shipmentId = await context.Data.Set<ShipmentTrackingLink>().AsNoTracking()
            .Where(l => l.TokenHash == hash && l.RevokedAt == null).Select(l => (Guid?)l.ShipmentId).FirstOrDefaultAsync(cancellationToken);
        if (shipmentId is not { } id)
        {
            return null;
        }

        var shipment = await context.Data.Set<Shipment>().AsNoTracking().Where(s => s.Id == id).Select(s => new
        {
            s.Status, s.UpdatedAt, s.PickupCity, s.PickupCountry, s.DeliveryCity, s.DeliveryCountry, s.PickupDate, s.DeliveryBy,
        }).FirstOrDefaultAsync(cancellationToken);
        if (shipment is null)
        {
            return null;
        }

        bool closed = shipment.Status is Shipment.Statuses.Delivered or Shipment.Statuses.Partial or Shipment.Statuses.Failed or Shipment.Statuses.Cancelled;
        DateTimeOffset? proofAt = null;
        if (closed)
        {
            // Kapanış anı: son teslim kanıtının zamanı; kanıt yoksa (ör. iptal) sevkiyatın son değişikliği.
            proofAt = await context.Data.Set<DeliveryProof>().AsNoTracking().Where(p => p.ShipmentId == id)
                .OrderByDescending(p => p.ReceivedAt).Select(p => (DateTimeOffset?)p.ReceivedAt).FirstOrDefaultAsync(cancellationToken);
        }

        DateTimeOffset? closedAt = closed ? proofAt ?? shipment.UpdatedAt : null;
        if (!TrackingWindow.IsOpen(closedAt, time.GetUtcNow()))
        {
            return null;
        }

        bool delivered = shipment.Status is Shipment.Statuses.Delivered or Shipment.Statuses.Partial;
        return new ShipmentTrackingViewDto(
            PublicStatus(shipment.Status),
            new TrackingPlaceDto(shipment.PickupCity, shipment.PickupCountry),
            new TrackingPlaceDto(shipment.DeliveryCity, shipment.DeliveryCountry),
            shipment.PickupDate,
            shipment.DeliveryBy,
            delivered ? closedAt : null,
            Steps(shipment.Status));
    }

    /// <summary>İç durum → kamu durum anahtarı.</summary>
    internal static string PublicStatus(string status) => status switch
    {
        Shipment.Statuses.InTransit => "in-transit",
        _ => status,
    };

    internal static IReadOnlyList<TrackingStepDto> Steps(string status)
    {
        bool delivered = status is Shipment.Statuses.Delivered or Shipment.Statuses.Partial;
        int current = PublicStatus(status) switch
        {
            "pending" => 0,
            "planned" => 1,
            "loading" => 2,
            "in-transit" => 3,
            "delivered" or "partial" => 4,
            "failed" => 3,
            _ => -1,
        };

        return [.. StepKeys.Select((key, index) => new TrackingStepDto(
            key,
            current >= 0 && (index < current || (index == current && (delivered || status == Shipment.Statuses.Failed))),
            index == current && !delivered && status != Shipment.Statuses.Failed))];
    }
}
