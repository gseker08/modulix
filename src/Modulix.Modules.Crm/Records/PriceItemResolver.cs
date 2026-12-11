using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Records;

// Veri yalnızca Records katmanından okunur (ModuleDataAccessRulesTests); hiçbir şey kaydedilmez.
internal sealed class PriceItemResolver(IModuleData data) : IPriceItemResolver
{
    public async Task<PriceItemResult> ResolveAsync(PriceItemRequest request, CancellationToken cancellationToken)
    {
        Product? product = await data.Set<Product>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.ProductId, cancellationToken);
        if (product is null)
        {
            return PriceItemResult.Fail(PriceCalculationErrors.ProductNotFound, "Ürün bulunamadı.");
        }

        try
        {
            if (request.Method == PricingRules.PricingAmount)
            {
                throw new PricingException(PricingErrors.InvalidRule, "Tutar yönteminde hesap yapılmaz.");
            }

            // Taban tutar ürünün TEMEL birimi başınadır; para birimi liste para birimiyle aynı olmalıdır (kur uydurulmaz).
            bool ofList = request.Method == PricingRules.PricingPercentOfList;
            bool current = request.Method is PricingRules.PricingMarkupCurrentCost or PricingRules.PricingMarginCurrentCost;
            string? baseCurrency = ofList ? product.ListPriceCurrency : product.CostCurrency;
            if (!string.Equals(baseCurrency, request.ListCurrency, StringComparison.OrdinalIgnoreCase)
                && (ofList ? product.ListPrice : current ? product.Cost : product.StandardCost) is not null)
            {
                throw new PricingException(PricingErrors.CurrencyMismatch,
                    $"'{product.Code}' ürününün para birimi liste para biriminden ({request.ListCurrency}) farklı; kur uygulanmaz.");
            }

            decimal basePrice;
            try
            {
                basePrice = PriceItemFormula.Compute(request.Method, request.Percent, product.ListPrice, product.Cost, product.StandardCost);
            }
            catch (PricingException ex)
            {
                throw new PricingException(ex.Code, $"'{product.Code}': {ex.Message}");
            }

            decimal factor = 1m;
            if (request.UnitId is { } unitId && unitId != product.BaseUnitId)
            {
                var factors = await data.Set<MeasureUnit>().AsNoTracking().Where(u => u.Id == unitId || u.Id == product.BaseUnitId)
                    .ToDictionaryAsync(u => u.Id, u => u.FactorToBase, cancellationToken);
                if (!factors.TryGetValue(unitId, out decimal itemFactor) || !factors.TryGetValue(product.BaseUnitId, out decimal baseFactor) || baseFactor <= 0m)
                {
                    throw new PricingException(PricingErrors.InvalidUnit, "Birim bulunamadı.");
                }

                factor = itemFactor / baseFactor;
            }

            decimal unrounded = basePrice * factor;
            decimal rounded = PriceItemFormula.Round(unrounded, request.RoundingPolicy, request.RoundingOption, request.RoundingAmount);
            return new PriceItemResult(rounded, rounded / factor, rounded - unrounded, Describe(request), null, null);
        }
        catch (PricingException ex)
        {
            return PriceItemResult.Fail(ex.Code, ex.Message);
        }
    }

    public async Task<string?> ListCurrencyAsync(Guid priceListId, CancellationToken cancellationToken) =>
        await data.Set<PriceList>().AsNoTracking().Where(l => l.Id == priceListId).Select(l => l.Currency).SingleOrDefaultAsync(cancellationToken);

    // Yöntem metni yalnızca yöntem adı ve yüzdeyi söyler; maliyet/liste fiyatı tutarı yazılmaz.
    private static string Describe(PriceItemRequest request) => request.Method switch
    {
        PricingRules.PricingPercentOfList => $"Liste fiyatının %{request.Percent:0.####}'i",
        PricingRules.PricingMarkupCurrentCost => $"Güncel maliyet üstü kâr %{request.Percent:0.####}",
        PricingRules.PricingMarginCurrentCost => $"Güncel maliyete göre marj %{request.Percent:0.####}",
        PricingRules.PricingMarkupStandardCost => $"Standart maliyet üstü kâr %{request.Percent:0.####}",
        _ => $"Standart maliyete göre marj %{request.Percent:0.####}",
    };
}
