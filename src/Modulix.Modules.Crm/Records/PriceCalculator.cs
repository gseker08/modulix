using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Records;

// Salt okunur fiyat hesabı: veri yalnızca Records katmanından okunur (ModuleDataAccessRulesTests); hiçbir şey kaydedilmez.
internal sealed class PriceCalculator(IModuleData data, IExchangeRateReader rates, TimeProvider time) : IPriceCalculator
{
    public async Task<PriceCalculationOutcome> CalculateAsync(PriceCalculationRequest request, CancellationToken cancellationToken)
    {
        var at = request.At ?? time.GetUtcNow();
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        var currency = (request.Currency ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length != 3)
        {
            return PriceCalculationOutcome.Fail(PriceCalculationErrors.InvalidRequest, "Üç harfli para birimi kodu gerekir.");
        }

        if (request.ManualDiscountPercent is < 0 or > 100)
        {
            return PriceCalculationOutcome.Fail(PriceCalculationErrors.InvalidRequest, "Elle indirim 0 ile 100 arasında olmalıdır.");
        }

        var product = await data.Set<Product>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.ProductId, cancellationToken);
        if (product is null)
        {
            return PriceCalculationOutcome.Fail(PriceCalculationErrors.ProductNotFound, "Ürün bulunamadı.");
        }

        if (!CatalogRules.IsSellable(product.Status, product.SaleStart, product.SaleEnd, day))
        {
            return PriceCalculationOutcome.Fail(PriceCalculationErrors.NotSellable, $"'{product.Code}' bu tarihte satışa uygun değil (durum ya da satış tarihi).");
        }

        try
        {
            return await CalculateCoreAsync(request, product, currency, at, day, cancellationToken);
        }
        catch (PricingException ex)
        {
            return PriceCalculationOutcome.Fail(ex.Code, ex.Message);
        }
    }

    private async Task<PriceCalculationOutcome> CalculateCoreAsync(
        PriceCalculationRequest request, Product product, string currency, DateTimeOffset at, DateOnly day, CancellationToken cancellationToken)
    {
        var log = new List<string>();

        // 1) Birim: satış birimindeki miktar ürünün temel birimine çevrilir; fiyat listesi temel birim başınadır.
        var units = await data.Set<MeasureUnit>().AsNoTracking().ToListAsync(cancellationToken);
        var converter = new UnitConverter(units.Select(u => new UnitDefinition(u.Id.ToString(), u.GroupKey, u.FactorToBase)), product.BaseUnitId.ToString());
        var saleUnitId = request.UnitId ?? product.BaseUnitId;
        UnitConverter.ValidateQuantity(request.Quantity, product.QuantityPrecision);
        var baseQuantity = converter.ToBase(request.Quantity, saleUnitId.ToString());
        log.Add($"Miktar {request.Quantity} → temel birimde {baseQuantity}.");

        // 2) Fiyat seçimi: yalnızca yayımlanmış, para birimi uyumlu ve kapsamı eşleşen listeler.
        var segment = string.IsNullOrWhiteSpace(request.Segment) ? null : request.Segment.Trim();

        // Fiyatı belirleyen alan segmentasyon ayarındandır (varsayılan müşteri grubu). İstekte değer yoksa firmanın o alandaki değeri
        // kullanılır (tenant süzgeci sorguda geçerlidir); açık liste seçiliyken gerekmez.
        var pricingField = (await SegmentationReader.ReadAsync(data, cancellationToken)).PricingField;
        if (segment is null && request.PriceListId is null && request.CompanyId is { } companyId)
        {
            var company = data.Set<Company>().AsNoTracking().Where(c => c.Id == companyId);
            segment = await (pricingField switch
            {
                SegmentationRules.FieldCustomerClass => company.Select(c => c.CustomerClass),
                SegmentationRules.FieldSalesChannel => company.Select(c => c.SalesChannel),
                _ => company.Select(c => c.CustomerGroup),
            }).SingleOrDefaultAsync(cancellationToken);
        }

        var lists = await data.Set<PriceList>().AsNoTracking()
            .Where(l => l.Status == PricingRules.ListPublished && l.Currency == currency
                && (l.Id == request.PriceListId
                    || l.Scope == PricingRules.ScopeDefault
                    || (l.Scope == PricingRules.ScopeCustomer && request.CompanyId != null && l.CompanyId == request.CompanyId)
                    || (l.Scope == PricingRules.ScopeSegment && segment != null && l.Segment == segment
                        && (l.SegmentField ?? SegmentationRules.FieldCustomerGroup) == pricingField)))
            .ToListAsync(cancellationToken);
        var listIds = lists.Select(l => l.Id).ToList();
        var items = await data.Set<PriceListItem>().AsNoTracking()
            .Where(i => i.ProductId == product.Id && listIds.Contains(i.PriceListId)).ToListAsync(cancellationToken);
        var scale = PriceListItemRecordStore.Scale(units.ToDictionary(u => u.Id, u => u.FactorToBase), product.BaseUnitId);
        var entries = lists
            .Select(l => PriceListItemRecordStore.EntryOf(l, items.Where(i => i.PriceListId == l.Id), scale) with
            {
                Scope = l.Id == request.PriceListId ? PriceListScope.Explicit : PriceListItemRecordStore.ScopeOf(l),
            })
            .Where(e => e.Tiers.Count > 0)
            .ToList();
        var selection = PriceSelector.Select(entries, baseQuantity, currency, at, request.PriceListId);
        log.AddRange(selection.Explanation);

        // Satılabilir miktar: seçilen kademenin kalemine göre, kalem birimine çevrilmiş miktarda denetlenir (açıklamaya maliyet girmez).
        var sourceItem = selection.Tier?.SourceId is { } sourceId ? items.FirstOrDefault(i => i.Id == sourceId) : null;
        if (sourceItem is not null)
        {
            PriceItemFormula.ValidateQuantity(sourceItem.QuantitySelling, Math.Round(baseQuantity / scale(sourceItem.UnitId), 8), product.QuantityPrecision);
        }

        var chosen = lists.Single(l => l.Id == selection.List.ListId);

        // 3) İndirim: politikalar öncelik sırasıyla ardışık; elle indirim sona eklenir.
        var policies = await LoadPoliciesAsync(request.DiscountPolicyIds, request.CompanyId, currency, day, cancellationToken);
        var rules = policies.Select(p => new DiscountRule(p.Id, p.Name, p.Priority, p.Percent, p.Amount, p.Stackable)).ToList();
        if (request.ManualDiscountPercent is > 0)
        {
            rules.Add(new DiscountRule(Guid.Empty, "Elle indirim", int.MaxValue, request.ManualDiscountPercent, null));
        }

        var cap = policies.Where(p => p.MaxTotalPercent is not null).Select(p => p.MaxTotalPercent).Min();

        // Hacim indirimi (indirim listesi): politikalardan önce, seçilen kademenin kalemindeki listeyle uygulanır.
        var volume = await ApplyVolumeDiscountAsync(sourceItem, selection.IsFree, selection.Total, baseQuantity, scale, log, cancellationToken);
        var discount = DiscountEngine.Apply(volume.Total, rules, cap);
        log.AddRange(discount.Explanation);

        var thresholds = policies.Where(p => p.ApprovalAbovePercent is not null).Select(p => p.ApprovalAbovePercent!.Value).ToList();
        decimal? threshold = thresholds.Count > 0 ? thresholds.Min() : request.ManualDiscountPercent is > 0 ? 0m : null;
        var approval = threshold is { } limit && DiscountEngine.RequiresApproval(discount.EffectivePercent, limit);

        // 4) Vergi: oran tarih aralığıyla tenant tablosundan; kategori verilmişse oran bulunmalı, yoksa hata.
        var (taxRate, taxLog) = await ResolveTaxAsync(product, day, cancellationToken);
        log.Add(taxLog);
        var amounts = LineTotals.Calculate(discount.Final, taxRate, product.PriceIncludesTax);

        // 5) Gösterim para birimi: yalnızca kayıtlı kurla; kur yoksa hata (tahmini kur uydurulmaz).
        var display = await ConvertAsync(request.DisplayCurrency, currency, amounts, day, cancellationToken);
        if (display is not null)
        {
            log.Add($"Gösterim: 1 {currency} = {display.Rate} {display.Currency} ({display.RateDate:yyyy-MM-dd} kuru).");
        }

        var components = await data.Set<ProductComponent>().AsNoTracking().Where(c => c.PackageId == product.Id).Include(c => c.Component)
            .Select(c => new PricedComponent(c.ComponentId, c.Component!.Code, c.Component.Name, c.Quantity * baseQuantity, c.IsOptional)).ToListAsync(cancellationToken);

        return new PriceCalculationOutcome(new PriceCalculationLine(
            product.Id, product.Code, product.Name, request.Quantity, saleUnitId, baseQuantity, currency, chosen.Id, chosen.Version, chosen.Name,
            MoneyRounding.Round(selection.Total), selection.IsFree, discount.Final, discount.EffectivePercent, discount.CapApplied, approval,
            taxRate, product.PriceIncludesTax, amounts.Net, amounts.Tax, amounts.Gross, [.. policies.Select(p => p.Id)], components, display,
            at, log, volume.ListId, volume.ListName, volume.Percent, volume.Amount, volume.Total == selection.Total ? 0m : MoneyRounding.Round(volume.Total)), null, null);
    }

    private sealed record VolumeResult(Guid? ListId, string? ListName, decimal Percent, decimal Amount, decimal Total);

    private async Task<VolumeResult> ApplyVolumeDiscountAsync(
        PriceListItem? sourceItem, bool isFree, decimal total, decimal baseQuantity, Func<Guid?, decimal> scale, List<string> log, CancellationToken cancellationToken)
    {
        var none = new VolumeResult(null, null, 0m, 0m, total);
        if (sourceItem?.DiscountListId is not { } listId)
        {
            return none;
        }

        var list = await data.Set<DiscountList>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == listId, cancellationToken);
        if (list is null || !list.IsActive)
        {
            log.Add("Bağlı indirim listesi pasif ya da yok; hacim indirimi uygulanmadı.");
            return none;
        }

        if (isFree)
        {
            log.Add($"Bedelsiz kademe; '{list.Name}' hacim indirimi uygulanmadı.");
            return none;
        }

        var ranges = await data.Set<DiscountListRange>().AsNoTracking().Where(r => r.DiscountListId == listId).ToListAsync(cancellationToken);
        var itemQuantity = Math.Round(baseQuantity / scale(sourceItem.UnitId), 8);
        var picked = VolumeDiscount.Pick([.. ranges.Select(r => new VolumeDiscountRange(r.BeginQuantity, r.EndQuantity, r.Value))], itemQuantity);
        if (picked is null)
        {
            log.Add($"Miktar {itemQuantity}, '{list.Name}' listesinde hiçbir aralığa düşmedi; hacim indirimi yok.");
            return none;
        }

        var discounted = VolumeDiscount.Apply(list.Kind, picked.Value, total, itemQuantity);
        var isPercent = list.Kind == PricingRules.DiscountKindPercent;
        log.Add(isPercent
            ? $"Hacim indirimi '{list.Name}': %{picked.Value} (miktar {itemQuantity}); {MoneyRounding.Round(total)} → {discounted}."
            : $"Hacim indirimi '{list.Name}': birim başına {picked.Value} {list.Currency} (miktar {itemQuantity}); {MoneyRounding.Round(total)} → {discounted}.");
        return new VolumeResult(list.Id, list.Name, isPercent ? picked.Value : 0m, isPercent ? 0m : picked.Value, discounted);
    }

    private async Task<List<DiscountPolicy>> LoadPoliciesAsync(IReadOnlyList<Guid>? ids, Guid? companyId, string currency, DateOnly day, CancellationToken cancellationToken)
    {
        if (ids is not { Count: > 0 })
        {
            return [];
        }

        var wanted = ids.Distinct().ToList();
        var found = await data.Set<DiscountPolicy>().AsNoTracking().Where(d => wanted.Contains(d.Id)).ToListAsync(cancellationToken);

        // Firma seçiliyse gruplu politika yalnız grubu eşleşen firmaya uygulanır; firma yoksa grup denetlenmez.
        var group = companyId is { } company && found.Any(d => d.CustomerGroup is not null)
            ? await data.Set<Company>().AsNoTracking().Where(c => c.Id == company).Select(c => c.CustomerGroup).SingleOrDefaultAsync(cancellationToken)
            : null;
        foreach (var id in wanted)
        {
            var policy = found.SingleOrDefault(d => d.Id == id);
            if (policy is null || !policy.IsActive || (policy.ValidFrom is { } from && day < from) || (policy.ValidTo is { } to && day > to))
            {
                throw new PricingException(PriceCalculationErrors.InvalidRequest, "Seçilen indirim politikası bulunamadı ya da bu tarihte geçerli değil.");
            }

            if (companyId is not null && !QuotePolicyDiscount.MatchesGroup(policy.CustomerGroup, group))
            {
                throw new PricingException(PriceCalculationErrors.InvalidRequest, $"'{policy.Name}' indirimi bu firmanın müşteri grubuna uygulanamaz.");
            }

            if (policy.Amount is not null && policy.Currency != currency)
            {
                throw new PricingException(PricingErrors.CurrencyMismatch, $"'{policy.Name}' tutar indirimi {policy.Currency} cinsindendir.");
            }
        }

        return found;
    }

    private async Task<(decimal Rate, string Log)> ResolveTaxAsync(Product product, DateOnly day, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(product.TaxCategory))
        {
            return (0m, "Ürünün vergi kategorisi yok; vergi %0 uygulandı.");
        }

        var rate = await data.Set<TaxRate>().AsNoTracking()
            .Where(t => t.Code == product.TaxCategory && t.IsActive && t.ValidFrom <= day && (t.ValidTo == null || day < t.ValidTo))
            .OrderByDescending(t => t.ValidFrom).FirstOrDefaultAsync(cancellationToken)
            ?? throw new PricingException(PriceCalculationErrors.TaxRateNotFound, $"'{product.TaxCategory}' vergi kodu için {day:yyyy-MM-dd} tarihinde geçerli oran yok.");
        return (rate.RatePercent, $"Vergi %{rate.RatePercent} ({rate.Code}), {(product.PriceIncludesTax ? "fiyata dahil" : "fiyata ek")}.");
    }

    private async Task<DisplayAmounts?> ConvertAsync(string? target, string source, LineAmounts amounts, DateOnly day, CancellationToken cancellationToken)
    {
        var to = target?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(to) || to == source)
        {
            return null;
        }

        // Kurlar Core ana verisidir (ADR-0049 dilim 5a): doğrudan kur, yoksa ters kur; hiçbiri yoksa kur uydurulmaz.
        var quote = await rates.FindAsync(source, to, day, cancellationToken)
            ?? throw new PricingException(PriceCalculationErrors.RateNotFound, $"{source} → {to} için {day:yyyy-MM-dd} tarihine kadar kayıtlı kur yok.");
        var rate = quote.Rate;
        var rateDate = quote.RateDate;
        return new DisplayAmounts(to, rate, rateDate, MoneyRounding.Round(amounts.Net * rate), MoneyRounding.Round(amounts.Tax * rate), MoneyRounding.Round(amounts.Gross * rate));
    }
}
