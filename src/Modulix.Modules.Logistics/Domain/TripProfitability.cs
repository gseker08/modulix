namespace Modulix.Modules.Logistics.Domain;

/// <summary>Güzergâh anahtarı: şehirler <see cref="LaneNormalizer.Key"/>, ülkeler normalize edilmiş büyük harf (aksan katlama yok).</summary>
public readonly record struct RouteKey(string OriginKey, string OriginCountry, string DestinationKey, string DestinationCountry);

/// <summary>
/// Bir müşterinin bir para biriminde navlunu (gruplanmış; <paramref name="Count"/> sevkiyat adedi). Sondaki isteğe bağlı alanlar güzergâh içindir:
/// <paramref name="Route"/> boşsa sevkiyat güzergâh kırılımına girmez; şehir metinleri normalize edilmiş (görünen ad adayı) metinlerdir.
/// </summary>
public readonly record struct ShipmentFreight(
    Guid CustomerPartyId, decimal Amount, string Currency, int Count = 1, RouteKey? Route = null, string OriginCity = "", string DestinationCity = "");

public readonly record struct CurrencyAmount(string Currency, decimal Amount);

/// <summary>Bir seferin kârlılık girdisi (entity'den bağımsız).</summary>
public sealed record TripFinancialInput(
    Guid TripId,
    decimal? Settlement,
    string? SettlementCurrency,
    IReadOnlyList<ShipmentFreight> Shipments,
    IReadOnlyList<CurrencyAmount> ApprovedExpenses,
    int PendingExpenseCount,
    int UnpricedShipmentCount);

public sealed record TripProfit(
    Guid TripId,
    string? Currency,
    bool IsMixed,
    decimal? Freight,
    decimal? Cost,
    decimal? Margin,
    decimal? MarginPercent,
    IReadOnlyList<CurrencyAmount> FreightByCurrency,
    IReadOnlyList<CurrencyAmount> CostByCurrency);

public sealed record CurrencyTotal(string Currency, int TripCount, decimal Freight, decimal Cost, decimal Margin, decimal? MarginPercent);

public sealed record CustomerProfit(
    Guid CustomerPartyId,
    string Currency,
    int ShipmentCount,
    decimal Freight,
    int DirectTripCount,
    decimal? DirectCost,
    decimal? DirectMargin,
    decimal? DirectMarginPercent,
    int UnallocatedTripCount);

/// <summary>Güzergâh x para birimi satırı (şehir alanları görünen addır; anahtar alanları <see cref="RouteKey"/> ile aynıdır).</summary>
public sealed record RouteProfit(
    RouteKey Route,
    string OriginCity,
    string DestinationCity,
    string Currency,
    int ShipmentCount,
    decimal Freight,
    int DirectTripCount,
    decimal? DirectCost,
    decimal? DirectMargin,
    decimal? DirectMarginPercent,
    int UnallocatedTripCount);

/// <summary>
/// Sefer kârlılığı (ADR-0038 K11; saf, veritabanı gerektirmez). Kur çevrimi yoktur: sıfırdan farklı tutarların para birimi birden fazlaysa sefer
/// karışıktır ve marj verilmez. Navlun operasyon değeridir, gelir değildir. decimal; iki ondalığa AwayFromZero.
/// </summary>
public static class TripProfitability
{
    public static TripProfit Compute(TripFinancialInput input)
    {
        Dictionary<string, decimal> freight = [];
        Dictionary<string, decimal> cost = [];
        foreach (ShipmentFreight s in input.Shipments)
        {
            Add(freight, s.Currency, s.Amount);
        }

        if (input.Settlement is decimal settlement)
        {
            Add(cost, input.SettlementCurrency ?? string.Empty, settlement);
        }

        foreach (CurrencyAmount e in input.ApprovedExpenses)
        {
            Add(cost, e.Currency, e.Amount);
        }

        // Para birimi kümesine yalnız sıfırdan farklı tutarlar girer.
        List<string> currencies = [.. freight.Where(p => p.Value != 0m).Select(p => p.Key).Concat(cost.Where(p => p.Value != 0m).Select(p => p.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        if (currencies.Count == 0)
        {
            return new TripProfit(input.TripId, null, false, null, null, null, null, [], []);
        }

        if (currencies.Count > 1)
        {
            return new TripProfit(input.TripId, null, true, null, null, null, null, ToList(freight), ToList(cost));
        }

        string currency = currencies[0];
        decimal f = Round(freight.GetValueOrDefault(currency));
        decimal c = Round(cost.GetValueOrDefault(currency));
        decimal margin = Round(f - c);
        decimal? percent = Percent(margin, f);
        return new TripProfit(input.TripId, currency, false, f, c, margin, percent, [], []);
    }

    /// <summary>Para birimi başına toplam; yalnız tek para birimli seferler girer (karışık ve tutarsız seferler hariç).</summary>
    public static List<CurrencyTotal> Totals(IEnumerable<TripProfit> profits) =>
        [.. profits
            .Where(p => p.Currency is not null && !p.IsMixed)
            .GroupBy(p => p.Currency!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                decimal f = g.Sum(p => p.Freight ?? 0m);
                decimal c = g.Sum(p => p.Cost ?? 0m);
                decimal m = f - c;
                return new CurrencyTotal(g.Key, g.Count(), f, c, m, Percent(m, f));
            })];

    /// <summary>
    /// Müşteri x para birimi kırılımı. Tek müşterili ve tek para birimli seferin maliyeti o müşteriye yazılır (doğrudan); çok müşterili seferin maliyeti
    /// dağıtılmaz, yalnız "dağıtılmayan sefer" olarak sayılır.
    /// </summary>
    public static List<CustomerProfit> ByCustomer(IReadOnlyList<TripFinancialInput> inputs, IReadOnlyList<TripProfit> profits)
    {
        Dictionary<Guid, TripProfit> byTrip = profits.ToDictionary(p => p.TripId);
        Dictionary<(Guid, string), (int Shipments, decimal Freight, int Direct, decimal DirectFreight, decimal DirectCost, int Unallocated)> rows = [];

        void Update(Guid customer, string currency, Func<(int Shipments, decimal Freight, int Direct, decimal DirectFreight, decimal DirectCost, int Unallocated), (int, decimal, int, decimal, decimal, int)> change)
        {
            var key = (customer, currency);
            rows[key] = change(rows.GetValueOrDefault(key));
        }

        foreach (TripFinancialInput input in inputs)
        {
            foreach (ShipmentFreight s in input.Shipments)
            {
                Update(s.CustomerPartyId, s.Currency, r => (r.Shipments + s.Count, r.Freight + s.Amount, r.Direct, r.DirectFreight, r.DirectCost, r.Unallocated));
            }

            List<Guid> customers = [.. input.Shipments.Select(s => s.CustomerPartyId).Distinct()];
            if (customers.Count > 1)
            {
                foreach ((Guid customer, string currency) in input.Shipments.Select(s => (s.CustomerPartyId, s.Currency)).Distinct())
                {
                    Update(customer, currency, r => (r.Shipments, r.Freight, r.Direct, r.DirectFreight, r.DirectCost, r.Unallocated + 1));
                }
            }
            else if (customers.Count == 1 && byTrip.TryGetValue(input.TripId, out TripProfit? profit) && profit.Currency is string tripCurrency && !profit.IsMixed)
            {
                Update(customers[0], tripCurrency, r => (r.Shipments, r.Freight, r.Direct + 1, r.DirectFreight + (profit.Freight ?? 0m), r.DirectCost + (profit.Cost ?? 0m), r.Unallocated));
            }
        }

        return [.. rows
            .OrderBy(p => p.Key.Item2, StringComparer.Ordinal).ThenBy(p => p.Key.Item1)
            .Select(p =>
            {
                var r = p.Value;
                bool hasDirect = r.Direct > 0;
                decimal? margin = hasDirect ? Round(r.DirectFreight - r.DirectCost) : null;
                return new CustomerProfit(
                    p.Key.Item1, p.Key.Item2, r.Shipments, Round(r.Freight), r.Direct,
                    hasDirect ? Round(r.DirectCost) : null, margin, hasDirect ? Percent(margin!.Value, r.DirectFreight) : null, r.Unallocated);
            })];
    }

    /// <summary>
    /// Güzergâh x para birimi kırılımı (<see cref="ByCustomer"/> ile aynı kural): tek güzergâhlı ve tek para birimli seferin maliyeti o güzergâha doğrudan yazılır;
    /// çok güzergâhlı seferin maliyeti dağıtılmaz, "dağıtılmayan sefer" sayılır. Güzergâhı olmayan (<c>Route</c> boş) sevkiyatlar sayılmaz.
    /// Görünen ad, anahtar başına şehir metinlerinin ordinal en küçüğüdür (girdi sırasından bağımsız).
    /// </summary>
    public static List<RouteProfit> ByRoute(IReadOnlyList<TripFinancialInput> inputs, IReadOnlyList<TripProfit> profits)
    {
        Dictionary<Guid, TripProfit> byTrip = profits.ToDictionary(p => p.TripId);
        Dictionary<(RouteKey, string), (int Shipments, decimal Freight, int Direct, decimal DirectFreight, decimal DirectCost, int Unallocated)> rows = [];
        Dictionary<string, string> originNames = new(StringComparer.Ordinal);
        Dictionary<string, string> destinationNames = new(StringComparer.Ordinal);

        void Update(RouteKey route, string currency, Func<(int Shipments, decimal Freight, int Direct, decimal DirectFreight, decimal DirectCost, int Unallocated), (int, decimal, int, decimal, decimal, int)> change)
        {
            var key = (route, currency);
            rows[key] = change(rows.GetValueOrDefault(key));
        }

        static void KeepMinimum(Dictionary<string, string> names, string key, string text)
        {
            if (!names.TryGetValue(key, out string? current) || string.CompareOrdinal(text, current) < 0)
            {
                names[key] = text;
            }
        }

        foreach (TripFinancialInput input in inputs)
        {
            List<ShipmentFreight> routed = [.. input.Shipments.Where(s => s.Route is not null)];
            foreach (ShipmentFreight s in routed)
            {
                RouteKey route = s.Route!.Value;
                KeepMinimum(originNames, route.OriginKey, s.OriginCity);
                KeepMinimum(destinationNames, route.DestinationKey, s.DestinationCity);
                Update(route, s.Currency, r => (r.Shipments + s.Count, r.Freight + s.Amount, r.Direct, r.DirectFreight, r.DirectCost, r.Unallocated));
            }

            List<RouteKey> routes = [.. routed.Select(s => s.Route!.Value).Distinct()];
            if (routes.Count > 1)
            {
                foreach ((RouteKey route, string currency) in routed.Select(s => (s.Route!.Value, s.Currency)).Distinct())
                {
                    Update(route, currency, r => (r.Shipments, r.Freight, r.Direct, r.DirectFreight, r.DirectCost, r.Unallocated + 1));
                }
            }
            else if (routes.Count == 1 && byTrip.TryGetValue(input.TripId, out TripProfit? profit) && profit.Currency is string tripCurrency && !profit.IsMixed)
            {
                Update(routes[0], tripCurrency, r => (r.Shipments, r.Freight, r.Direct + 1, r.DirectFreight + (profit.Freight ?? 0m), r.DirectCost + (profit.Cost ?? 0m), r.Unallocated));
            }
        }

        return [.. rows
            .OrderBy(p => p.Key.Item2, StringComparer.Ordinal)
            .ThenByDescending(p => p.Value.Freight)
            .ThenBy(p => p.Key.Item1.OriginKey, StringComparer.Ordinal).ThenBy(p => p.Key.Item1.OriginCountry, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Item1.DestinationKey, StringComparer.Ordinal).ThenBy(p => p.Key.Item1.DestinationCountry, StringComparer.Ordinal)
            .Select(p =>
            {
                var r = p.Value;
                RouteKey route = p.Key.Item1;
                bool hasDirect = r.Direct > 0;
                decimal? margin = hasDirect ? Round(r.DirectFreight - r.DirectCost) : null;
                return new RouteProfit(
                    route, originNames[route.OriginKey], destinationNames[route.DestinationKey], p.Key.Item2, r.Shipments, Round(r.Freight), r.Direct,
                    hasDirect ? Round(r.DirectCost) : null, margin, hasDirect ? Percent(margin!.Value, r.DirectFreight) : null, r.Unallocated);
            })];
    }

    private static void Add(Dictionary<string, decimal> map, string currency, decimal amount) => map[currency] = map.GetValueOrDefault(currency) + amount;

    private static List<CurrencyAmount> ToList(Dictionary<string, decimal> map) =>
        [.. map.Where(p => p.Value != 0m).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new CurrencyAmount(p.Key, Round(p.Value)))];

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal? Percent(decimal margin, decimal freight) => freight == 0m ? null : Round(margin / freight * 100m);
}
