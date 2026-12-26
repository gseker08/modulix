using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Hosting;
using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Profitability;

/// <summary>
/// Sefer kârlılığı raporu (ADR-0038 K11, dilim 9b ilk adım). Yalnız tamamlanmış seferler; kur çevrimi yoktur; hiçbir yere yazmaz (CSV hariç denetim kaydı).
/// Üç izin (navlun, sefer, masraf okuma) birlikte gerekir; biri eksikse hiçbir veri dönmez.
/// </summary>
public interface ITripProfitability
{
    /// <summary>Aralıktaki sefer satırları (sayfalı) ve para birimi başına toplamlar. Toplamlar sayfadan bağımsızdır.</summary>
    Task<RecordResult<TripProfitabilityDto>> TripsAsync(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>
    /// Müşteri x para birimi kırılımı. <paramref name="allocation"/> verilirse bütün seferlerin ortak maliyeti o tiple dağıtılır; boşsa her sefer
    /// kendi tipiyle, tipi olmayan sefer firma ayarıyla dağıtılır.
    /// </summary>
    Task<RecordResult<CustomerProfitabilityDto>> CustomersAsync(DateOnly from, DateOnly to, string? allocation, CancellationToken cancellationToken);

    /// <summary>Güzergâh (alış/teslim şehir + ülke) x para birimi kırılımı.</summary>
    Task<RecordResult<RouteProfitabilityDto>> RoutesAsync(DateOnly from, DateOnly to, string? allocation, CancellationToken cancellationToken);

    /// <summary>Sefer tablosunun CSV'si; denetim kaydı (süzgeç + satır sayısı, tutar yok) yazılır.</summary>
    Task<RecordResult<string>> ExportAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>Güzergâh kırılımının CSV'si; denetim kaydı (süzgeç + satır sayısı, tutar yok) yazılır.</summary>
    Task<RecordResult<string>> ExportRoutesAsync(DateOnly from, DateOnly to, string? allocation, CancellationToken cancellationToken);
}

/// <summary>Rapor aralığı kuralları (uç ve servis aynı sınırı kullanır).</summary>
public static class ProfitabilityRange
{
    /// <summary>Aralıktaki en çok gün sayısı (iki uç dahil).</summary>
    public const int MaxDays = 366;

    public static bool IsValid(DateOnly from, DateOnly to) => to >= from && to.DayNumber - from.DayNumber + 1 <= MaxDays;
}

internal sealed class TripProfitabilityService(
    LogisticsStoreContext context, ICurrentAccess access, IRecordExportAudit exportAudit, ITenantSettingReader settings) : ITripProfitability
{
    /// <summary>Aralıkta işlenecek en çok tamamlanmış sefer; aşılırsa kısmi veri verilmez.</summary>
    public const int TripLimit = 5000;

    private sealed record TripHead(Guid Id, string Number, DateOnly PlannedStart, Guid? CarrierPartyId, decimal? SettlementAmount, string? SettlementCurrency, string? CostAllocation);

    private sealed record ShipmentGroup(
        Guid TripId, Guid CustomerPartyId, string? FreightCurrency, string? PickupCity, string? PickupCountry, string? DeliveryCity, string? DeliveryCountry, decimal Amount, int Count,
        decimal Weight, int MissingWeightCount);

    private sealed record Report(
        IReadOnlyList<TripHead> Heads, IReadOnlyList<TripFinancialInput> Inputs, IReadOnlyList<TripProfit> Profits);

    public async Task<RecordResult<TripProfitabilityDto>> TripsAsync(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<TripProfitabilityDto>(from, to, cancellationToken);
        if (loaded.Error is not null)
        {
            return RecordResult<TripProfitabilityDto>.Fail(loaded.Error);
        }

        Report report = loaded.Report!;
        int safePage = Math.Max(page, 1);
        int safeSize = Math.Clamp(pageSize, 1, 100);
        var pageIndexes = Enumerable.Range(0, report.Heads.Count).Skip((safePage - 1) * safeSize).Take(safeSize).ToList();
        var names = await NamesAsync(pageIndexes.Select(i => report.Heads[i].CarrierPartyId).OfType<Guid>(), cancellationToken);

        List<TripProfitRowDto> items = [.. pageIndexes.Select(i => ToRow(report, i, names))];
        List<ProfitTotalDto> totals = [.. TripProfitability.Totals(report.Profits)
            .Select(t => new ProfitTotalDto(t.Currency, t.TripCount, t.Freight, t.Cost, t.Margin, t.MarginPercent))];

        return RecordResult<TripProfitabilityDto>.Ok(new TripProfitabilityDto(
            from, to, safePage, safeSize, report.Heads.Count, report.Profits.Count(p => p.IsMixed), report.Profits.Count(p => p.Currency is null && !p.IsMixed),
            items, totals));
    }

    public async Task<RecordResult<CustomerProfitabilityDto>> CustomersAsync(DateOnly from, DateOnly to, string? allocation, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<CustomerProfitabilityDto>(from, to, cancellationToken);
        if (loaded.Error is not null)
        {
            return RecordResult<CustomerProfitabilityDto>.Fail(loaded.Error);
        }

        // İzin denetimi (LoadAsync) her zaman önce gelir: yetkisiz istek geçersiz parametreyle de 403 alır.
        var resolved = await AllocationAsync(allocation, cancellationToken);
        if (resolved.Error is not null)
        {
            return RecordResult<CustomerProfitabilityDto>.Fail(resolved.Error);
        }

        List<CustomerProfit> rows = TripProfitability.ByCustomer(
            loaded.Report!.Inputs, loaded.Report.Profits, resolved.Choice.Effective, resolved.Choice.UseTripAllocation);
        var names = await NamesAsync(rows.Select(r => r.CustomerPartyId), cancellationToken);
        List<CustomerProfitRowDto> items = [.. rows
            .Select(r => new CustomerProfitRowDto(
                r.CustomerPartyId, names.GetValueOrDefault(r.CustomerPartyId), r.Currency, r.ShipmentCount, r.Freight, r.DirectTripCount,
                r.DirectCost, r.DirectMargin, r.DirectMarginPercent, r.UnallocatedTripCount,
                r.AllocatedTripCount, r.AllocatedFreight, r.AllocatedCost, r.TotalMargin, r.TotalMarginPercent))
            .OrderBy(r => r.Currency, StringComparer.Ordinal).ThenBy(r => r.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.CustomerPartyId)];

        return RecordResult<CustomerProfitabilityDto>.Ok(new CustomerProfitabilityDto(
            from, to, items, resolved.Choice.Key, CostAllocations.Key(resolved.Choice.Default)));
    }

    public async Task<RecordResult<RouteProfitabilityDto>> RoutesAsync(DateOnly from, DateOnly to, string? allocation, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<RouteProfitabilityDto>(from, to, cancellationToken);
        if (loaded.Error is not null)
        {
            return RecordResult<RouteProfitabilityDto>.Fail(loaded.Error);
        }

        var resolved = await AllocationAsync(allocation, cancellationToken);
        if (resolved.Error is not null)
        {
            return RecordResult<RouteProfitabilityDto>.Fail(resolved.Error);
        }

        List<RouteProfitRowDto> items = await RouteRowsAsync(loaded.Report!, resolved.Choice, cancellationToken);
        return RecordResult<RouteProfitabilityDto>.Ok(new RouteProfitabilityDto(
            from, to, items, resolved.Choice.Key, CostAllocations.Key(resolved.Choice.Default)));
    }

    public async Task<RecordResult<string>> ExportRoutesAsync(DateOnly from, DateOnly to, string? allocation, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<string>(from, to, cancellationToken);
        if (loaded.Error is not null)
        {
            return RecordResult<string>.Fail(loaded.Error);
        }

        var resolved = await AllocationAsync(allocation, cancellationToken);
        if (resolved.Error is not null)
        {
            return RecordResult<string>.Fail(resolved.Error);
        }

        List<RouteProfitRowDto> rows = await RouteRowsAsync(loaded.Report!, resolved.Choice, cancellationToken);
        string[] columns =
        [
            "originCity", "originCountry", "destinationCity", "destinationCountry", "currency", "shipmentCount", "freight", "directTripCount", "directCost",
            "directMargin", "directMarginPercent", "unallocatedTripCount", "laneCount", "allocatedTripCount", "allocatedFreight", "allocatedCost",
            "totalMargin", "totalMarginPercent",
        ];
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', columns));
        foreach (RouteProfitRowDto row in rows)
        {
            string[] cells =
            [
                row.OriginCity,
                row.OriginCountry,
                row.DestinationCity,
                row.DestinationCountry,
                row.Currency,
                row.ShipmentCount.ToString(CultureInfo.InvariantCulture),
                Money(row.Freight),
                row.DirectTripCount.ToString(CultureInfo.InvariantCulture),
                Money(row.DirectCost),
                Money(row.DirectMargin),
                Money(row.DirectMarginPercent),
                row.UnallocatedTripCount.ToString(CultureInfo.InvariantCulture),
                row.LaneCount.ToString(CultureInfo.InvariantCulture),
                row.AllocatedTripCount.ToString(CultureInfo.InvariantCulture),
                Money(row.AllocatedFreight),
                Money(row.AllocatedCost),
                Money(row.TotalMargin),
                Money(row.TotalMarginPercent),
            ];
            csv.AppendLine(string.Join(',', cells.Select(CsvText.Escape)));
        }

        await RecordExportAsync("logistics.profitability.routes", rows.Count, from, to, cancellationToken, resolved.Choice.Key);
        return RecordResult<string>.Ok(csv.ToString());
    }

    public async Task<RecordResult<string>> ExportAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<string>(from, to, cancellationToken);
        if (loaded.Error is not null)
        {
            return RecordResult<string>.Fail(loaded.Error);
        }

        Report report = loaded.Report!;
        var names = await NamesAsync(report.Heads.Select(h => h.CarrierPartyId).OfType<Guid>(), cancellationToken);

        string[] columns =
        [
            "number", "plannedStart", "carrier", "type", "shipmentCount", "unpricedShipmentCount", "pendingExpenseCount", "currency", "freight", "cost", "margin", "marginPercent",
        ];
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', columns));
        for (int i = 0; i < report.Heads.Count; i++)
        {
            TripProfitRowDto row = ToRow(report, i, names);
            string[] cells =
            [
                row.Number,
                row.PlannedStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                row.CarrierName ?? string.Empty,
                row.Subcontracted ? "subcontracted" : "own",
                row.ShipmentCount.ToString(CultureInfo.InvariantCulture),
                row.UnpricedShipmentCount.ToString(CultureInfo.InvariantCulture),
                row.PendingExpenseCount.ToString(CultureInfo.InvariantCulture),
                row.Currency ?? string.Empty,
                row.IsMixed ? Join(row.FreightByCurrency) : Money(row.Freight),
                row.IsMixed ? Join(row.CostByCurrency) : Money(row.Cost),
                Money(row.Margin),
                Money(row.MarginPercent),
            ];
            csv.AppendLine(string.Join(',', cells.Select(CsvText.Escape)));
        }

        await RecordExportAsync("logistics.profitability", report.Heads.Count, from, to, cancellationToken);
        return RecordResult<string>.Ok(csv.ToString());
    }

    // Denetim kaydı yalnız süzgeç ve satır sayısını taşır; tutar yazılmaz.
    private Task RecordExportAsync(string key, int count, DateOnly from, DateOnly to, CancellationToken cancellationToken, string? allocation = null)
    {
        Dictionary<string, string> filters = new()
        {
            ["from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        if (allocation is not null)
        {
            filters["allocation"] = allocation;
        }

        return exportAudit.RecordAsync(key, count, filters, null, cancellationToken);
    }

    // İstek parametresi > seferin kendi tipi > firma ayarı (kaydedilmemişse tanımın varsayılanı: navlun payı). Bilinmeyen parametre hatadır; bilinmeyen kayıtlı ayar "none" sayılır.
    private async Task<(AllocationChoice Choice, RecordError? Error)> AllocationAsync(string? requested, CancellationToken cancellationToken)
    {
        CostAllocation? forced = null;
        if (!string.IsNullOrWhiteSpace(requested))
        {
            if (!CostAllocations.TryParse(requested, out CostAllocation allocation))
            {
                return (default, new RecordError(
                    RecordErrorCode.ValidationFailed,
                    LogisticsMessages.Profitability.InvalidAllocation,
                    [new RecordFieldError("allocation", LogisticsMessages.Profitability.InvalidAllocation.Text)]));
            }

            forced = allocation;
        }

        string? configured = await settings.GetValueAsync(LogisticsModule.SettingKeys.CostAllocation, cancellationToken);
        _ = CostAllocations.TryParse(configured, out CostAllocation fallback);
        return (new AllocationChoice(forced, fallback), null);
    }

    // Requested: istekte açıkça verilen tip (bütün seferlere uygulanır); boşsa her sefer kendi tipi, o da boşsa Default (firma ayarı).
    private readonly record struct AllocationChoice(CostAllocation? Requested, CostAllocation Default)
    {
        public CostAllocation Effective => Requested ?? Default;

        public bool UseTripAllocation => Requested is null;

        public string Key => Requested is { } requested ? CostAllocations.Key(requested) : CostAllocations.Trip;
    }

    // ByRoute sıralaması belirleyicidir (para birimi, navlun azalan, anahtarlar); DTO eşlemesi sırayı korur.
    private async Task<List<RouteProfitRowDto>> RouteRowsAsync(Report report, AllocationChoice choice, CancellationToken cancellationToken)
    {
        List<RouteProfit> routes = TripProfitability.ByRoute(report.Inputs, report.Profits, choice.Effective, choice.UseTripAllocation);
        Dictionary<RouteKey, RouteLanes> lanes = await RouteLanesAsync(routes, cancellationToken);
        return [.. routes.Select(r =>
        {
            RouteLanes match = lanes.GetValueOrDefault(r.Route);
            return new RouteProfitRowDto(
                r.OriginCity, r.Route.OriginCountry, r.DestinationCity, r.Route.DestinationCountry, r.Currency, r.ShipmentCount, r.Freight,
                r.DirectTripCount, r.DirectCost, r.DirectMargin, r.DirectMarginPercent, r.UnallocatedTripCount, match.LaneId, match.Count,
                r.AllocatedTripCount, r.AllocatedFreight, r.AllocatedCost, r.TotalMargin, r.TotalMarginPercent);
        })];
    }

    // Güzergâh okuma izni yoksa güzergâh tablosu hiç sorgulanmaz. Tek sorgu; tenant süzgeci kayıt deposu bağlamı üzerinden uygulanır. SQL süzgeci aday kümesini
    // daraltır (veritabanı harmanlaması daha gevşek olabilir), birebir eşitlik bellekte rota anahtarıyla kurulur.
    private async Task<Dictionary<RouteKey, RouteLanes>> RouteLanesAsync(IReadOnlyList<RouteProfit> routes, CancellationToken cancellationToken)
    {
        var granted = await access.GetPermissionsAsync(cancellationToken);
        if (routes.Count == 0 || !granted.Contains(LogisticsModule.Permissions.LanesRead))
        {
            return [];
        }

        List<string> origins = [.. routes.Select(r => r.Route.OriginKey).Distinct(StringComparer.Ordinal)];
        List<string> destinations = [.. routes.Select(r => r.Route.DestinationKey).Distinct(StringComparer.Ordinal)];
        var lanes = await context.Data.Set<Lane>().AsNoTracking()
            .Where(l => l.IsActive && origins.Contains(l.OriginKey) && destinations.Contains(l.DestinationKey))
            .Select(l => new { l.Id, l.OriginKey, l.OriginCountry, l.DestinationKey, l.DestinationCountry })
            .ToListAsync(cancellationToken);

        return LaneMatch.ByRoute(lanes.Select(l => (l.Id, new RouteKey(l.OriginKey, l.OriginCountry, l.DestinationKey, l.DestinationCountry))));
    }

    private async Task<(Report? Report, RecordError? Error)> LoadAsync<T>(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        // İzin denetimi her şeyden önce: üçü birlikte gerekir, kısmi veri yok.
        var granted = await access.GetPermissionsAsync(cancellationToken);
        if (!granted.Contains(LogisticsModule.Permissions.FreightRead)
            || !granted.Contains(LogisticsModule.Permissions.TripsRead)
            || !granted.Contains(LogisticsModule.Permissions.ExpensesRead))
        {
            return (null, new RecordError(RecordErrorCode.PermissionDenied, LogisticsMessages.Profitability.Forbidden));
        }

        if (!ProfitabilityRange.IsValid(from, to))
        {
            return (null, new RecordError(
                RecordErrorCode.ValidationFailed,
                LogisticsMessages.Profitability.RangeTooLong(ProfitabilityRange.MaxDays.ToString(CultureInfo.InvariantCulture)),
                [new RecordFieldError("to", LogisticsMessages.Profitability.RangeTooLong(ProfitabilityRange.MaxDays.ToString(CultureInfo.InvariantCulture)).Text)]));
        }

        // Rapora okunabilen seferler (sürücü dahil) girer; görünen seferin navlun ve masraf toplamları bölünmez.
        IQueryable<Trip> trips = (await LogisticsOwnerScope.ReadableTripsAsync(context, cancellationToken))
            .Where(t => t.Status == Trip.Statuses.Completed && t.PlannedStart >= from && t.PlannedStart <= to);

        List<TripHead> heads = await trips
            .OrderByDescending(t => t.PlannedStart).ThenBy(t => t.Number).ThenBy(t => t.Id)
            .Select(t => new TripHead(t.Id, t.Number, t.PlannedStart, t.CarrierPartyId, t.SettlementAmount, t.SettlementCurrency, t.CostAllocation))
            .Take(TripLimit + 1)
            .ToListAsync(cancellationToken);
        if (heads.Count > TripLimit)
        {
            return (null, new RecordError(
                RecordErrorCode.ValidationFailed,
                LogisticsMessages.Profitability.TooManyTrips(TripLimit.ToString(CultureInfo.InvariantCulture)),
                [new RecordFieldError("to", LogisticsMessages.Profitability.TooManyTrips(TripLimit.ToString(CultureInfo.InvariantCulture)).Text)]));
        }

        var shipments = context.ScopedSet<Shipment>().Where(s => s.Status != Shipment.Statuses.Cancelled);
        var shipmentGroups = await (
            from s in shipments.Where(s => s.FreightAmount != null)
            join t in trips on s.TripId equals (Guid?)t.Id
            group s by new { t.Id, s.CustomerPartyId, s.FreightCurrency, s.PickupCity, s.PickupCountry, s.DeliveryCity, s.DeliveryCountry } into g
            select new ShipmentGroup(g.Key.Id, g.Key.CustomerPartyId, g.Key.FreightCurrency, g.Key.PickupCity, g.Key.PickupCountry, g.Key.DeliveryCity, g.Key.DeliveryCountry, g.Sum(x => x.FreightAmount ?? 0m), g.Count(),
                g.Sum(x => x.WeightKg ?? 0m), g.Sum(x => x.WeightKg == null || x.WeightKg <= 0m ? 1 : 0)))
            .ToListAsync(cancellationToken);
        var unpriced = await (
            from s in shipments.Where(s => s.FreightAmount == null)
            join t in trips on s.TripId equals (Guid?)t.Id
            group s by t.Id into g
            select new { TripId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var expenses = context.ScopedSet<TripExpense>();
        var approved = await (
            from e in expenses.Where(e => e.Status == TripExpense.Statuses.Approved)
            join t in trips on e.TripId equals t.Id
            group e by new { t.Id, e.Currency } into g
            select new { TripId = g.Key.Id, g.Key.Currency, Amount = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);
        var pending = await (
            from e in expenses.Where(e => e.Status == TripExpense.Statuses.Pending)
            join t in trips on e.TripId equals t.Id
            group e by t.Id into g
            select new { TripId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var shipmentsByTrip = shipmentGroups.ToLookup(g => g.TripId);
        var approvedByTrip = approved.ToLookup(g => g.TripId);
        var unpricedByTrip = unpriced.ToDictionary(g => g.TripId, g => g.Count);
        var pendingByTrip = pending.ToDictionary(g => g.TripId, g => g.Count);

        List<TripFinancialInput> inputs = [.. heads.Select(h => new TripFinancialInput(
            h.Id,
            h.SettlementAmount,
            h.SettlementCurrency,
            [.. shipmentsByTrip[h.Id].Select(ToFreight)],
            [.. approvedByTrip[h.Id].Select(g => new CurrencyAmount(g.Currency, g.Amount))],
            pendingByTrip.GetValueOrDefault(h.Id),
            unpricedByTrip.GetValueOrDefault(h.Id),
            CostAllocations.TryParse(h.CostAllocation, out CostAllocation own) ? own : null))];
        List<TripProfit> profits = [.. inputs.Select(TripProfitability.Compute)];

        return (new Report(heads, inputs, profits), null);
    }

    // Güzergâh anahtarı bellekte üretilir (Türkçe küçük harf SQL'e çevrilemez); boş şehir sevkiyatı düşürmez, boş anahtarlı güzergâh olur.
    private static ShipmentFreight ToFreight(ShipmentGroup g)
    {
        string originCity = LaneNormalizer.Normalize(g.PickupCity);
        string destinationCity = LaneNormalizer.Normalize(g.DeliveryCity);
        var route = new RouteKey(
            LaneNormalizer.Key(g.PickupCity), LaneNormalizer.Normalize(g.PickupCountry).ToUpperInvariant(),
            LaneNormalizer.Key(g.DeliveryCity), LaneNormalizer.Normalize(g.DeliveryCountry).ToUpperInvariant());
        return new ShipmentFreight(g.CustomerPartyId, g.Amount, g.FreightCurrency ?? string.Empty, g.Count, route, originCity, destinationCity, g.Weight, g.MissingWeightCount > 0);
    }

    private static TripProfitRowDto ToRow(Report report, int index, IReadOnlyDictionary<Guid, string> names)
    {
        TripHead head = report.Heads[index];
        TripFinancialInput input = report.Inputs[index];
        TripProfit profit = report.Profits[index];
        return new TripProfitRowDto(
            head.Id, head.Number, head.PlannedStart, head.CarrierPartyId, head.CarrierPartyId is Guid c ? names.GetValueOrDefault(c) : null,
            head.CarrierPartyId is not null, input.Shipments.Sum(s => s.Count), input.UnpricedShipmentCount, input.PendingExpenseCount,
            profit.Currency, profit.IsMixed, profit.Freight, profit.Cost, profit.Margin, profit.MarginPercent,
            [.. profit.FreightByCurrency.Select(m => new MoneyDto(m.Currency, m.Amount))],
            [.. profit.CostByCurrency.Select(m => new MoneyDto(m.Currency, m.Amount))]);
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        List<Guid> distinct = [.. ids.Distinct()];
        if (distinct.Count == 0)
        {
            return [];
        }

        return (await context.Data.Set<Party>().AsNoTracking().Where(p => distinct.Contains(p.Id)).Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken))
            .ToDictionary(p => p.Id, p => p.Name);
    }

    private static string Money(decimal? value) => value is decimal v ? v.ToString("F2", CultureInfo.InvariantCulture) : string.Empty;

    private static string Join(IReadOnlyList<MoneyDto> amounts) =>
        string.Join("; ", amounts.Select(a => a.Amount.ToString("F2", CultureInfo.InvariantCulture) + " " + a.Currency));
}
