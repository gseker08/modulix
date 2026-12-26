using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Logistics.Dashboard;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Customers;

/// <summary>Müşterinin sevkiyat özeti (firma kartı). Yalnız aggregate sorgu; hiçbir yere yazmaz. İzin uçta denetlenir.</summary>
public interface ICustomerShipmentSummary
{
    Task<CustomerShipmentSummaryDto> GetAsync(Guid partyId, CancellationToken cancellationToken);
}

internal sealed class CustomerShipmentSummaryService(LogisticsStoreContext context, ITenantClock clock) : ICustomerShipmentSummary
{
    /// <summary>Teslim yüzdesi: pano ile aynı yuvarlama (bir ondalık).</summary>
    public static decimal SuccessPercent(int delivered, int total) => Math.Round(delivered * 100m / total, 1);

    public async Task<CustomerShipmentSummaryDto> GetAsync(Guid partyId, CancellationToken cancellationToken)
    {
        var day = await clock.GetAsync(cancellationToken);
        var today = day.Today;
        // Sevkiyat listesiyle aynı veri kapsamı; teslim sonuçları yalnız bu sevkiyatlarla birleştirilir.
        var shipments = (await LogisticsOwnerScope.ReadableShipmentsAsync(context, cancellationToken)).Where(s => s.CustomerPartyId == partyId);

        var total = await shipments.CountAsync(cancellationToken);
        if (total == 0)
        {
            return new CustomerShipmentSummaryDto(today, 0, 0, 0, 0, null, null, null);
        }

        var open = shipments.Where(s => LogisticsDashboardService.OpenShipments.Contains(s.Status));
        var openCount = await open.CountAsync(cancellationToken);
        var inTransit = await open.CountAsync(s => s.Status == Shipment.Statuses.InTransit, cancellationToken);
        var late = await open.CountAsync(s => s.DeliveryBy != null && s.DeliveryBy < today, cancellationToken);

        var last = await shipments.OrderByDescending(s => s.PickupDate).ThenByDescending(s => s.Id).Take(1)
            .Select(s => new { s.Id, s.PickupDate, s.Status }).FirstOrDefaultAsync(cancellationToken);

        var from = day.StartOfDay(today.AddDays(-(LogisticsDashboardService.DeliveryWindowDays - 1)));
        var outcomes = await context.ScopedSet<DeliveryProof>()
            .Where(p => p.ReceivedAt >= from)
            .Join(shipments, p => p.ShipmentId, s => s.Id, (p, s) => p.Outcome)
            .GroupBy(o => o).Select(g => new { Outcome = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        int Of(string outcome) => outcomes.FirstOrDefault(o => o.Outcome == outcome)?.Count ?? 0;
        var delivered = Of(DeliveryProof.Outcomes.Delivered);
        var partial = Of(DeliveryProof.Outcomes.Partial);
        var failed = Of(DeliveryProof.Outcomes.Failed);
        var proofTotal = delivered + partial + failed;
        var delivery = proofTotal == 0 ? null : new CustomerDeliverySuccessDto(delivered, partial, failed, SuccessPercent(delivered, proofTotal));

        var since = today.AddMonths(-12);
        var top = await shipments.Where(s => s.PickupDate >= since && s.Status != Shipment.Statuses.Cancelled)
            .GroupBy(s => new { s.PickupCity, s.PickupCountry, s.DeliveryCity, s.DeliveryCountry })
            .Select(g => new { From = g.Key.PickupCity, FromCountry = g.Key.PickupCountry, To = g.Key.DeliveryCity, ToCountry = g.Key.DeliveryCountry, Count = g.Count() })
            .OrderByDescending(r => r.Count).ThenBy(r => r.From).ThenBy(r => r.To).Take(1)
            .FirstOrDefaultAsync(cancellationToken);

        return new CustomerShipmentSummaryDto(
            today, total, openCount, inTransit, late,
            last is null ? null : new CustomerLastShipmentDto(last.Id, last.PickupDate, last.Status),
            delivery,
            top is null ? null : new CustomerTopRouteDto(top.From, top.FromCountry, top.To, top.ToCountry, top.Count));
    }
}
