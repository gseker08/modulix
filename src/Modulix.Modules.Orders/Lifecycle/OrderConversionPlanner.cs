using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>Kısmi dönüşümde bir teklif kaleminden siparişe alınacak miktar.</summary>
public sealed record ConversionLineRequest(Guid LineKey, decimal Quantity);

/// <summary>Bir teklif kaleminin tüketim defterindeki durumu (kabul edilen ve dönüştürülen miktar/tutar).</summary>
public sealed record ConsumptionState(
    decimal AcceptedQuantity, decimal AcceptedNet, decimal AcceptedTax, decimal ConvertedQuantity, decimal ConvertedNet, decimal ConvertedTax)
{
    public decimal RemainingQuantity => AcceptedQuantity - ConvertedQuantity;

    public static ConsumptionState For(AcceptedQuoteLine line) => new(line.Quantity, line.Net, line.Tax, 0m, 0m, 0m);
}

/// <summary>Siparişe alınacak kalem: kaynak kalem, miktar ve o miktara düşen tutarlar.</summary>
public sealed record PlannedOrderLine(
    AcceptedQuoteLine Source, decimal Quantity, decimal ListAmount, decimal LineDiscount, decimal Net, decimal Tax)
{
    public decimal Gross => Net + Tax;
}

public enum PlanErrorKind
{
    None,
    Invalid,
    Conflict,
}

public sealed record ConversionPlan(IReadOnlyList<PlannedOrderLine> Lines, PlanErrorKind Error, string? Field, ServerMessage? Message)
{
    public bool IsSuccess => Error == PlanErrorKind.None;

    public static ConversionPlan Ok(IReadOnlyList<PlannedOrderLine> lines) => new(lines, PlanErrorKind.None, null, null);

    public static ConversionPlan Invalid(string field, ServerMessage message) => new([], PlanErrorKind.Invalid, field, message);

    public static ConversionPlan Conflict(string field, ServerMessage message) => new([], PlanErrorKind.Conflict, field, message);
}

/// <summary>
/// Kabul edilmiş tekliften sipariş kalemlerinin hesabı (saf kural; veritabanına dokunmaz). Varsayılan dönüşüm teklifin tamamıdır: her kalem
/// tüm miktarıyla, tek siparişte. Kısmi dönüşüm ayrı ve açık bir iş kuralıdır: kalem bazında miktar verilir, toplam dönüştürülen miktar kabul
/// edilen miktarı aşamaz. Kalemin son kalan miktarı alınırken tutarlar kuruş farkı kalmayacak şekilde kalan tutardır.
/// Paket alt kalemi (otomatik ya da elle eklenen; <see cref="AcceptedQuoteLine.IsPackageComponent"/>) istenmez: miktarı alınan paket miktarından türetilir.
/// </summary>
public static class OrderConversionPlanner
{
    public static ConversionPlan Plan(
        IReadOnlyList<AcceptedQuoteLine> lines, string mode, IReadOnlyList<ConversionLineRequest>? requested, IReadOnlyDictionary<Guid, ConsumptionState> ledger)
    {
        if (lines.Count == 0)
        {
            return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.NoLines);
        }

        ConsumptionState StateOf(AcceptedQuoteLine line) => ledger.TryGetValue(line.StableKey, out var state) ? state : ConsumptionState.For(line);

        if (mode == ConversionMode.Full)
        {
            if (requested is { Count: > 0 })
            {
                return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.FullNoQuantity);
            }

            // Bileşenler sayılmaz: yuvarlama artığı ya da eski kayıt tam dönüşümü kilitlemez.
            if (lines.Any(l => !l.IsPackageComponent && StateOf(l).ConvertedQuantity > 0m))
            {
                return ConversionPlan.Conflict("lines", OrdersMessages.Conversion.AlreadyTaken);
            }

            var all = new List<PlannedOrderLine>();
            foreach (var line in lines.Where(l => !l.IsPackageComponent))
            {
                all.Add(Take(line, StateOf(line), StateOf(line).RemainingQuantity));
            }

            return ConversionPlan.Ok(WithComponents(all, lines, StateOf));
        }

        if (mode != ConversionMode.Partial)
        {
            return ConversionPlan.Invalid("mode", OrdersMessages.Conversion.ModeInvalid);
        }

        if (requested is not { Count: > 0 })
        {
            return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.PartialNeedLine);
        }

        if (requested.Select(r => r.LineKey).Distinct().Count() != requested.Count)
        {
            return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.Duplicate);
        }

        var planned = new List<PlannedOrderLine>();
        foreach (var request in requested)
        {
            var line = lines.FirstOrDefault(l => l.StableKey == request.LineKey);
            if (line is null)
            {
                return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.LineMissing);
            }

            if (line.IsPackageComponent)
            {
                return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.ComponentRequested(line.Name));
            }

            if (request.Quantity <= 0m)
            {
                return ConversionPlan.Invalid("lines", OrdersMessages.Conversion.QuantityPositive(line.Name));
            }

            var state = StateOf(line);
            if (request.Quantity > state.RemainingQuantity)
            {
                return ConversionPlan.Conflict("lines",
                    OrdersMessages.Conversion.QuantityExceeds(line.Name, OrdersMessages.Q(state.RemainingQuantity), line.Unit ?? string.Empty, OrdersMessages.Q(request.Quantity), OrdersMessages.Q(state.AcceptedQuantity)));
            }

            planned.Add(Take(line, state, request.Quantity));
        }

        return ConversionPlan.Ok(WithComponents(planned, lines, StateOf));
    }

    /// <summary>
    /// Alınan paketlerin bileşenlerini ekler. Bileşen miktarı = R(B×(P+q)/A) − R(B×P/A) (B bileşen kabul miktarı, A paket kabul miktarı,
    /// P paketin önceden alınan miktarı, q bu alım, R 4 hane), bileşenin kalanıyla sınırlı; böylece parça parça alım kabul miktarını tam verir
    /// ve bileşensiz alınmış eski siparişler için geriye dönük miktar eklenmez.
    /// </summary>
    private static List<PlannedOrderLine> WithComponents(
        List<PlannedOrderLine> packages, IReadOnlyList<AcceptedQuoteLine> lines, Func<AcceptedQuoteLine, ConsumptionState> stateOf)
    {
        var result = new List<PlannedOrderLine>(packages);
        foreach (var package in packages)
        {
            var packageState = stateOf(package.Source);
            foreach (var component in lines.Where(l => l.IsPackageComponent && l.ParentStableKey == package.Source.StableKey))
            {
                var state = stateOf(component);
                var quantity = packageState.AcceptedQuantity <= 0m
                    ? state.RemainingQuantity
                    : RoundQuantity(state.AcceptedQuantity * (packageState.ConvertedQuantity + package.Quantity) / packageState.AcceptedQuantity)
                        - RoundQuantity(state.AcceptedQuantity * packageState.ConvertedQuantity / packageState.AcceptedQuantity);
                quantity = Math.Min(quantity, state.RemainingQuantity);
                if (quantity > 0m)
                {
                    result.Add(Take(component, state, quantity));
                }
            }
        }

        return result;
    }

    private static PlannedOrderLine Take(AcceptedQuoteLine line, ConsumptionState state, decimal quantity)
    {
        var ratio = state.AcceptedQuantity <= 0m ? 1m : quantity / state.AcceptedQuantity;

        // Son kalan miktar: tutar, kabul edilen tutardan önceden dönüştürülenin farkıdır (kuruş farkı kalmaz).
        var closes = state.AcceptedQuantity <= 0m || quantity == state.RemainingQuantity;
        var net = closes ? state.AcceptedNet - state.ConvertedNet : Round(state.AcceptedNet * ratio);
        var tax = closes ? state.AcceptedTax - state.ConvertedTax : Round(state.AcceptedTax * ratio);
        return new PlannedOrderLine(line, quantity, Round(line.ListAmount * ratio), Round(line.LineDiscount * ratio), net, tax);
    }

    public static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal RoundQuantity(decimal value) => decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}
