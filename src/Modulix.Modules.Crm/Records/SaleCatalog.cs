using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Records;

// Salt okunur satış kataloğu: ürünler boru hattından (izin, kapsam, modül) okunur, fiyat mevcut fiyat hesabından gelir; hiçbir şey kaydedilmez.
internal sealed class SaleCatalog(IRecordPipeline pipeline, IPriceCalculator prices, ICurrentAccess access, IModuleData data, TimeProvider time) : ISaleCatalog
{
    private const int MaxTake = 50;

    public async Task<IReadOnlyList<SaleCatalogItem>?> SearchAsync(string? term, int take, CancellationToken cancellationToken)
    {
        var search = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        if (search is { Length: > RecordQuery.MaxSearchLength })
        {
            search = search[..RecordQuery.MaxSearchLength];
        }

        var page = await pipeline.QueryAsync(
            new RecordQuery(CrmModule.Entities.Product, 1, RecordQuery.MaxPageSize, search,
                new Dictionary<string, string> { ["sellableOn"] = Today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }),
            cancellationToken);
        if (!page.IsSuccess)
        {
            return null;
        }

        var candidates = page.Value!.Items.Where(r => Text(r.Values, "chargeType") != CatalogRules.ChargeRecurring).ToList();
        var ids = candidates.Select(r => r.Id).ToList();
        var packages = await data.Set<ProductComponent>().AsNoTracking().Where(c => ids.Contains(c.PackageId)).Select(c => c.PackageId).Distinct()
            .ToListAsync(cancellationToken);
        var selected = candidates.Where(r => !packages.Contains(r.Id)).Take(Math.Clamp(take, 1, MaxTake)).ToList();
        var rates = await RatesAsync([.. selected.Select(r => Text(r.Values, "taxCategory")).OfType<string>().Distinct()], cancellationToken);

        return [.. selected.Select(r => Item(r, RateOf(Text(r.Values, "taxCategory"), rates)))];
    }

    public async Task<SaleCatalogPrice?> PriceAsync(Guid productId, decimal quantity, string currency, Guid? partyId, CancellationToken cancellationToken)
    {
        var record = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Product, productId), cancellationToken);
        if (!record.IsSuccess)
        {
            return null;
        }

        var values = record.Value!.Values;
        var taxCategory = Text(values, "taxCategory");
        var rate = RateOf(taxCategory, await RatesAsync(taxCategory is null ? [] : [taxCategory], cancellationToken));
        var item = Item(record.Value, rate);
        var sellable = CatalogRules.IsSellable(Text(values, "status") ?? string.Empty, Date(values, "saleStart"), Date(values, "saleEnd"), Today())
            && Text(values, "chargeType") != CatalogRules.ChargeRecurring
            && !await data.Set<ProductComponent>().AsNoTracking().AnyAsync(c => c.PackageId == productId, cancellationToken);
        if (!sellable)
        {
            return new SaleCatalogPrice(item, null, null, SaleCatalogWarnings.NotSellable);
        }

        if (rate is null)
        {
            return new SaleCatalogPrice(item, null, null, SaleCatalogWarnings.NoTaxRate);
        }

        if (!(await access.GetPermissionsAsync(cancellationToken)).Contains(CrmModule.Permissions.PricesRead))
        {
            return new SaleCatalogPrice(item, null, null, SaleCatalogWarnings.NoPricePermission);
        }

        // Müşteriye özel liste CRM firma kimliğiyle bağlıdır; ortak müşteri eşlenemiyorsa varsayılan listeler kullanılır.
        var companyId = partyId is { } party ? await CompanyOfAsync(party, cancellationToken) : null;
        var outcome = await prices.CalculateAsync(new PriceCalculationRequest(productId, quantity, currency, CompanyId: companyId), cancellationToken);
        return outcome.Line is { Quantity: > 0 } line
            ? new SaleCatalogPrice(item, decimal.Round(line.DiscountedTotal / line.Quantity, 6), line.PriceListName, null)
            : new SaleCatalogPrice(item, null, null, SaleCatalogWarnings.NoPrice);
    }

    /// <summary>Firma boru hattından çözülür (izin ve veri kapsamı); görünmeyen firmanın özel listesi kullanılmaz.</summary>
    private async Task<Guid?> CompanyOfAsync(Guid partyId, CancellationToken cancellationToken)
    {
        var page = await pipeline.QueryAsync(
            new RecordQuery(CrmModule.Entities.Company, 1, 1, null, new Dictionary<string, string> { ["partyId"] = partyId.ToString() }), cancellationToken);
        return page.IsSuccess && page.Value!.Items.Count > 0 ? page.Value.Items[0].Id : null;
    }

    /// <summary>Vergi kodu olmayan ürün vergisizdir; kodun geçerli oranı yoksa null (0 sayılmaz).</summary>
    private static decimal? RateOf(string? taxCategory, Dictionary<string, decimal> rates) =>
        string.IsNullOrWhiteSpace(taxCategory) ? 0m : rates.TryGetValue(taxCategory, out var rate) ? rate : null;

    private DateOnly Today() => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    private async Task<Dictionary<string, decimal>> RatesAsync(IReadOnlyList<string> codes, CancellationToken cancellationToken)
    {
        var day = Today();
        var rates = await data.Set<TaxRate>().AsNoTracking()
            .Where(t => codes.Contains(t.Code) && t.IsActive && t.ValidFrom <= day && (t.ValidTo == null || day < t.ValidTo))
            .OrderByDescending(t => t.ValidFrom).ToListAsync(cancellationToken);
        return rates.GroupBy(t => t.Code).ToDictionary(g => g.Key, g => g.First().RatePercent);
    }

    private static SaleCatalogItem Item(RecordData record, decimal? taxRate) => new(
        record.Id, Text(record.Values, "code") ?? string.Empty, Text(record.Values, "name") ?? string.Empty, Text(record.Values, "kind") ?? CatalogRules.KindProduct,
        Text(record.Values, "baseUnitCode"), taxRate, record.Values["priceIncludesTax"] is JsonValue flag && flag.TryGetValue<bool>(out var included) && included);

    private static string? Text(JsonObject values, string field) => values[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static DateOnly? Date(JsonObject values, string field) =>
        DateOnly.TryParseExact(Text(values, field), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
