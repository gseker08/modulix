namespace Modulix.Modules.Logistics.Domain;

/// <summary>Güzergâh anahtarı: şehirler <see cref="LaneNormalizer.Key"/>, ülkeler normalize edilmiş büyük harf (aksan katlama yok).</summary>
public readonly record struct RouteKey(string OriginKey, string OriginCountry, string DestinationKey, string DestinationCountry);

/// <summary>
/// Bir müşterinin bir para biriminde navlunu (gruplanmış; <paramref name="Count"/> sevkiyat adedi). Sondaki isteğe bağlı alanlar güzergâh içindir:
/// <paramref name="Route"/> boşsa sevkiyat güzergâh kırılımına girmez; şehir metinleri normalize edilmiş (görünen ad adayı) metinlerdir.
/// <paramref name="WeightKg"/> ve <paramref name="HasMissingWeight"/> yalnız ağırlığa göre dağıtım içindir.
/// </summary>
public readonly record struct ShipmentFreight(
    Guid CustomerPartyId, decimal Amount, string Currency, int Count = 1, RouteKey? Route = null, string OriginCity = "", string DestinationCity = "",
    decimal WeightKg = 0m, bool HasMissingWeight = false);

/// <summary>Ortak sefer maliyetinin satırlara dağıtım tipi.</summary>
public enum CostAllocation
{
    None,
    Freight,
    Weight,
    Equal,
}

/// <summary>Dağıtım tipinin anahtarları (firma ayarı, sorgu parametresi ve yanıt aynı metni kullanır).</summary>
public static class CostAllocations
{
    public const string None = "none";
    public const string Freight = "freight";
    public const string Weight = "weight";
    public const string Equal = "equal";

    /// <summary>Rapor yanıtında: tip istenmedi, her sefer kendi tipiyle (boşsa firma ayarıyla) dağıtıldı. Sefere ya da ayara yazılmaz.</summary>
    public const string Trip = "trip";

    /// <summary>Sefere ve firma ayarına yazılabilen değerler.</summary>
    public static IReadOnlyList<string> All { get; } = [None, Freight, Weight, Equal];

    public static bool TryParse(string? key, out CostAllocation allocation)
    {
        (bool known, allocation) = key switch
        {
            None => (true, CostAllocation.None),
            Freight => (true, CostAllocation.Freight),
            Weight => (true, CostAllocation.Weight),
            Equal => (true, CostAllocation.Equal),
            _ => (false, CostAllocation.None),
        };
        return known;
    }

    public static string Key(CostAllocation allocation) => allocation switch
    {
        CostAllocation.Freight => Freight,
        CostAllocation.Weight => Weight,
        CostAllocation.Equal => Equal,
        _ => None,
    };
}

public readonly record struct CurrencyAmount(string Currency, decimal Amount);

/// <summary>Bir seferin kârlılık girdisi (entity'den bağımsız).</summary>
public sealed record TripFinancialInput(
    Guid TripId,
    decimal? Settlement,
    string? SettlementCurrency,
    IReadOnlyList<ShipmentFreight> Shipments,
    IReadOnlyList<CurrencyAmount> ApprovedExpenses,
    int PendingExpenseCount,
    int UnpricedShipmentCount,
    CostAllocation? Allocation = null);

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
    int UnallocatedTripCount,
    int AllocatedTripCount,
    decimal? AllocatedFreight,
    decimal? AllocatedCost,
    decimal? TotalMargin,
    decimal? TotalMarginPercent);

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
    int UnallocatedTripCount,
    int AllocatedTripCount,
    decimal? AllocatedFreight,
    decimal? AllocatedCost,
    decimal? TotalMargin,
    decimal? TotalMarginPercent);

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
    /// Maliyeti ağırlıklarla orantılı böler: paylar kuruşa aşağı kesilir, kalan en büyük paya (eşitlikte listede önce gelene) eklenir; hiçbir pay negatif
    /// olmaz ve toplam maliyete eşittir. Liste sabit anahtar sırasında verilmelidir. Ağırlık toplamı sıfırsa, maliyet ya da bir ağırlık negatifse dağıtılamaz (<c>null</c>).
    /// </summary>
    public static List<decimal>? Allocate(decimal cost, IReadOnlyList<decimal> weights)
    {
        // Negatif maliyet ya da negatif ağırlık negatif pay üretir; böyle sefer dağıtılmaz.
        decimal total = weights.Sum();
        if (total <= 0m || cost < 0m || weights.Any(w => w < 0m))
        {
            return null;
        }

        List<decimal> shares = [.. weights.Select(w => Math.Round(cost * w / total, 2, MidpointRounding.ToZero))];
        shares[shares.IndexOf(shares.Max())] += cost - shares.Sum();
        return shares;
    }

    /// <summary>
    /// Müşteri x para birimi kırılımı. Tek müşterili ve tek para birimli seferin maliyeti o müşteriye yazılır (doğrudan); çok müşterili seferin maliyeti
    /// <paramref name="allocation"/> tipine göre dağıtılır; dağıtılamıyorsa yalnız "dağıtılmayan sefer" olarak sayılır.
    /// <paramref name="useTripAllocation"/> açıksa seferin kendi tipi (<see cref="TripFinancialInput.Allocation"/>) önceliklidir ve
    /// <paramref name="allocation"/> yalnız tipi boş seferlere uygulanır.
    /// </summary>
    public static List<CustomerProfit> ByCustomer(
        IReadOnlyList<TripFinancialInput> inputs, IReadOnlyList<TripProfit> profits, CostAllocation allocation = CostAllocation.None,
        bool useTripAllocation = false)
    {
        Dictionary<Guid, TripProfit> byTrip = profits.ToDictionary(p => p.TripId);
        Dictionary<(Guid, string), Sums> rows = [];

        void Update(Guid customer, string currency, Func<Sums, Sums> change)
        {
            var key = (customer, currency);
            rows[key] = change(rows.GetValueOrDefault(key));
        }

        foreach (TripFinancialInput input in inputs)
        {
            foreach (ShipmentFreight s in input.Shipments)
            {
                Update(s.CustomerPartyId, s.Currency, r => r with { Shipments = r.Shipments + s.Count, Freight = r.Freight + s.Amount });
            }

            List<Guid> customers = [.. input.Shipments.Select(s => s.CustomerPartyId).Distinct()];
            if (customers.Count > 1)
            {
                List<IGrouping<Guid, ShipmentFreight>> recipients = [.. input.Shipments.GroupBy(s => s.CustomerPartyId).OrderBy(g => g.Key)];
                if (byTrip.TryGetValue(input.TripId, out TripProfit? shared) && AllocateTrip(input, shared, recipients, Effective(input, allocation, useTripAllocation)) is { } allocated)
                {
                    foreach ((Guid customer, decimal freight, decimal cost) in allocated)
                    {
                        Update(customer, shared.Currency!, r => r.Allocate(freight, cost));
                    }
                }
                else
                {
                    foreach ((Guid customer, string currency) in input.Shipments.Select(s => (s.CustomerPartyId, s.Currency)).Distinct())
                    {
                        Update(customer, currency, r => r with { Unallocated = r.Unallocated + 1 });
                    }
                }
            }
            else if (customers.Count == 1 && byTrip.TryGetValue(input.TripId, out TripProfit? profit) && profit.Currency is string tripCurrency && !profit.IsMixed)
            {
                Update(customers[0], tripCurrency, r => r.AddDirect(profit));
            }
        }

        return [.. rows
            .OrderBy(p => p.Key.Item2, StringComparer.Ordinal).ThenBy(p => p.Key.Item1)
            .Select(p =>
            {
                Sums r = p.Value;
                bool hasDirect = r.Direct > 0;
                decimal? margin = hasDirect ? Round(r.DirectFreight - r.DirectCost) : null;
                (decimal? totalMargin, decimal? totalPercent) = r.Total();
                return new CustomerProfit(
                    p.Key.Item1, p.Key.Item2, r.Shipments, Round(r.Freight), r.Direct,
                    hasDirect ? Round(r.DirectCost) : null, margin, hasDirect ? Percent(margin!.Value, r.DirectFreight) : null, r.Unallocated,
                    r.Allocated, r.Allocated > 0 ? Round(r.AllocatedFreight) : null, r.Allocated > 0 ? Round(r.AllocatedCost) : null, totalMargin, totalPercent);
            })];
    }

    /// <summary>
    /// Güzergâh x para birimi kırılımı (<see cref="ByCustomer"/> ile aynı kural): tek güzergâhlı ve tek para birimli seferin maliyeti o güzergâha doğrudan yazılır;
    /// çok güzergâhlı seferin maliyeti <paramref name="allocation"/> tipine göre dağıtılır, dağıtılamıyorsa "dağıtılmayan sefer" sayılır. Güzergâhı olmayan (<c>Route</c> boş) sevkiyatlar sayılmaz.
    /// Görünen ad, anahtar başına şehir metinlerinin ordinal en küçüğüdür (girdi sırasından bağımsız).
    /// </summary>
    public static List<RouteProfit> ByRoute(
        IReadOnlyList<TripFinancialInput> inputs, IReadOnlyList<TripProfit> profits, CostAllocation allocation = CostAllocation.None,
        bool useTripAllocation = false)
    {
        Dictionary<Guid, TripProfit> byTrip = profits.ToDictionary(p => p.TripId);
        Dictionary<(RouteKey, string), Sums> rows = [];
        Dictionary<string, string> originNames = new(StringComparer.Ordinal);
        Dictionary<string, string> destinationNames = new(StringComparer.Ordinal);

        void Update(RouteKey route, string currency, Func<Sums, Sums> change)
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
                Update(route, s.Currency, r => r with { Shipments = r.Shipments + s.Count, Freight = r.Freight + s.Amount });
            }

            List<RouteKey> routes = [.. routed.Select(s => s.Route!.Value).Distinct()];
            if (routes.Count > 1)
            {
                List<IGrouping<RouteKey, ShipmentFreight>> recipients = [.. routed.GroupBy(s => s.Route!.Value)
                    .OrderBy(g => g.Key.OriginKey, StringComparer.Ordinal).ThenBy(g => g.Key.OriginCountry, StringComparer.Ordinal)
                    .ThenBy(g => g.Key.DestinationKey, StringComparer.Ordinal).ThenBy(g => g.Key.DestinationCountry, StringComparer.Ordinal)];
                if (byTrip.TryGetValue(input.TripId, out TripProfit? shared) && AllocateTrip(input, shared, recipients, Effective(input, allocation, useTripAllocation)) is { } allocated)
                {
                    foreach ((RouteKey route, decimal freight, decimal cost) in allocated)
                    {
                        Update(route, shared.Currency!, r => r.Allocate(freight, cost));
                    }
                }
                else
                {
                    foreach ((RouteKey route, string currency) in routed.Select(s => (s.Route!.Value, s.Currency)).Distinct())
                    {
                        Update(route, currency, r => r with { Unallocated = r.Unallocated + 1 });
                    }
                }
            }
            else if (routes.Count == 1 && byTrip.TryGetValue(input.TripId, out TripProfit? profit) && profit.Currency is string tripCurrency && !profit.IsMixed)
            {
                Update(routes[0], tripCurrency, r => r.AddDirect(profit));
            }
        }

        return [.. rows
            .OrderBy(p => p.Key.Item2, StringComparer.Ordinal)
            .ThenByDescending(p => p.Value.Freight)
            .ThenBy(p => p.Key.Item1.OriginKey, StringComparer.Ordinal).ThenBy(p => p.Key.Item1.OriginCountry, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Item1.DestinationKey, StringComparer.Ordinal).ThenBy(p => p.Key.Item1.DestinationCountry, StringComparer.Ordinal)
            .Select(p =>
            {
                Sums r = p.Value;
                RouteKey route = p.Key.Item1;
                bool hasDirect = r.Direct > 0;
                decimal? margin = hasDirect ? Round(r.DirectFreight - r.DirectCost) : null;
                (decimal? totalMargin, decimal? totalPercent) = r.Total();
                return new RouteProfit(
                    route, originNames[route.OriginKey], destinationNames[route.DestinationKey], p.Key.Item2, r.Shipments, Round(r.Freight), r.Direct,
                    hasDirect ? Round(r.DirectCost) : null, margin, hasDirect ? Percent(margin!.Value, r.DirectFreight) : null, r.Unallocated,
                    r.Allocated, r.Allocated > 0 ? Round(r.AllocatedFreight) : null, r.Allocated > 0 ? Round(r.AllocatedCost) : null, totalMargin, totalPercent);
            })];
    }

    private static CostAllocation Effective(TripFinancialInput input, CostAllocation allocation, bool useTripAllocation) =>
        useTripAllocation ? input.Allocation ?? allocation : allocation;

    // Ortak seferin alıcı başına kendi navlunu ve maliyet payı; dağıtılamıyorsa null. Alıcılar sabit anahtar sırasında gelir.
    private static List<(TKey Key, decimal Freight, decimal Cost)>? AllocateTrip<TKey>(
        TripFinancialInput input, TripProfit profit, IReadOnlyList<IGrouping<TKey, ShipmentFreight>> recipients, CostAllocation allocation)
    {
        // Navlunsuz sevkiyatın payı bilinemez: hiçbir tipte dağıtılmaz. Karışık ya da para birimi belirsiz sefer de dağıtılmaz.
        if (allocation == CostAllocation.None || profit.IsMixed || profit.Currency is null || input.UnpricedShipmentCount > 0
            || (allocation == CostAllocation.Weight && recipients.Any(g => g.Any(s => s.HasMissingWeight || s.WeightKg <= 0m))))
        {
            return null;
        }

        List<decimal> weights = [.. recipients.Select(g => allocation switch
        {
            CostAllocation.Freight => g.Sum(s => s.Amount),
            CostAllocation.Weight => g.Sum(s => s.WeightKg),
            _ => g.Sum(s => (decimal)s.Count),
        })];

        return Allocate(profit.Cost ?? 0m, weights) is { } shares
            ? [.. recipients.Select((g, i) => (g.Key, g.Sum(s => s.Amount), shares[i]))]
            : null;
    }

    // Kırılım satırının ara toplamları (müşteri ve güzergâh ortak).
    private readonly record struct Sums(
        int Shipments, decimal Freight, int Direct, decimal DirectFreight, decimal DirectCost, int Unallocated, int Allocated, decimal AllocatedFreight, decimal AllocatedCost)
    {
        public Sums AddDirect(TripProfit profit) =>
            this with { Direct = Direct + 1, DirectFreight = DirectFreight + (profit.Freight ?? 0m), DirectCost = DirectCost + (profit.Cost ?? 0m) };

        public Sums Allocate(decimal freight, decimal cost) =>
            this with { Allocated = Allocated + 1, AllocatedFreight = AllocatedFreight + freight, AllocatedCost = AllocatedCost + cost };

        public (decimal? Margin, decimal? Percent) Total()
        {
            if (Direct == 0 && Allocated == 0)
            {
                return (null, null);
            }

            decimal freight = DirectFreight + AllocatedFreight;
            decimal margin = Round(freight - DirectCost - AllocatedCost);
            return (margin, TripProfitability.Percent(margin, freight));
        }
    }

    private static void Add(Dictionary<string, decimal> map, string currency, decimal amount) => map[currency] = map.GetValueOrDefault(currency) + amount;

    private static List<CurrencyAmount> ToList(Dictionary<string, decimal> map) =>
        [.. map.Where(p => p.Value != 0m).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new CurrencyAmount(p.Key, Round(p.Value)))];

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal? Percent(decimal margin, decimal freight) => freight == 0m ? null : Round(margin / freight * 100m);
}
