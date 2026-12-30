using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Records;

/// <summary>Vergi oranı (ADR-0018). Aynı kod için geçerlilik aralıkları çakışamaz; oran 0–100.</summary>
internal sealed class TaxRateRecordStore(CrmStoreContext context) : CrmRecordStore<TaxRate>(context)
{
    public override string EntityKey => CrmModule.Entities.TaxRate;

    protected override string ReadPermission => CrmModule.Permissions.PricesRead;

    protected override string WritePermission => CrmModule.Permissions.PricesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<TaxRate>> Fields { get; } =
    [
        Field.Text<TaxRate>("code", TaxRate.CodeMaxLength, t => t.Code, (t, v) => t.Code = v!, required: true),
        Field.Text<TaxRate>("name", TaxRate.NameMaxLength, t => t.Name, (t, v) => t.Name = v!, required: true),
        Field.Rate<TaxRate>("ratePercent", t => t.RatePercent, (t, v) => { if (v is { } rate) { t.RatePercent = rate; } }),
        Field.Date<TaxRate>("validFrom", t => t.ValidFrom == default ? null : t.ValidFrom, (t, v) => { if (v is { } day) { t.ValidFrom = day; } }),
        Field.Date<TaxRate>("validTo", t => t.ValidTo, (t, v) => t.ValidTo = v),
        Field.Flag<TaxRate>("isActive", t => t.IsActive, (t, v) => t.IsActive = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<TaxRate>> Filters { get; } =
        new Dictionary<string, RecordFilter<TaxRate>>
        {
            ["code"] = (q, v, _) => q.Where(t => t.Code == v),
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(t => t.IsActive == active) : null,
        };

    protected override IOrderedQueryable<TaxRate> Order(IQueryable<TaxRate> source) => source.OrderBy(t => t.Code).ThenByDescending(t => t.ValidFrom);

    protected override IQueryable<TaxRate> Search(IQueryable<TaxRate> source, string term) =>
        source.Where(t => t.Code.Contains(term) || t.Name.Contains(term));

    protected override async Task AppliedAsync(TaxRate entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        entity.Code = entity.Code.Trim();
        if (entity.ValidFrom == default)
        {
            errors.Add(new RecordFieldError("validFrom", CrmMessages.Pricing.ValidFromRequired));
        }
        else if (entity.ValidTo is { } to && to <= entity.ValidFrom)
        {
            errors.Add(new RecordFieldError("validTo", CrmMessages.Activity.EndAfterStart));
        }
        else
        {
            // Aralıklar [başlangıç, bitiş) çakışamaz.
            var others = await Context.Data.Set<TaxRate>().AsNoTracking()
                .Where(t => t.Id != entity.Id && t.Code == entity.Code).Select(t => new { t.ValidFrom, t.ValidTo }).ToListAsync(cancellationToken);
            if (others.Any(o => (o.ValidTo is null || entity.ValidFrom < o.ValidTo) && (entity.ValidTo is null || o.ValidFrom < entity.ValidTo)))
            {
                errors.Add(new RecordFieldError("validFrom", CrmMessages.Pricing.TaxRateOverlap));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(TaxRate entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<Product>().AnyAsync(p => p.TaxCategory == entity.Code, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.TaxRateInUse);
        }
    }
}

/// <summary>
/// Fiyat listesi başlığı (ADR-0018). Taslak → Yayımlandı → Arşiv. Yayımlanmış listede başlığın hiçbir alanı değişmez (yalnızca arşive
/// alınır; satırlar ayrıca düzenlenir); yayımlarken en az bir satır ve geçerli (çakışmayan) kademeler gerekir. Silme yalnızca satırsız taslakta.
/// </summary>
internal sealed class PriceListRecordStore(CrmStoreContext context) : CrmRecordStore<PriceList>(context)
{
    public override string EntityKey => CrmModule.Entities.PriceList;

    protected override string ReadPermission => CrmModule.Permissions.PricesRead;

    protected override string WritePermission => CrmModule.Permissions.PricesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<PriceList>> Fields { get; } =
    [
        Field.Text<PriceList>("name", PriceList.NameMaxLength, l => l.Name, (l, v) => l.Name = v!, required: true),
        Field.Currency<PriceList>("currency", l => l.Currency, (l, v) => l.Currency = v),
        Field.Choice<PriceList>("scope", PricingRules.Scopes, l => l.Scope, (l, v) => l.Scope = v),
        Field.Reference<PriceList, Company>("companyId", "Firma bulunamadı.", l => l.CompanyId, (l, v) => l.CompanyId = v),
        Field.Text<PriceList>("segment", 100, l => l.Segment, (l, v) => l.Segment = v),
        Field.ReadOnly<PriceList>("segmentField", l => l.SegmentField),
        Field.Time<PriceList>("validFrom", l => l.ValidFrom, (l, v) => l.ValidFrom = v),
        Field.Time<PriceList>("validTo", l => l.ValidTo, (l, v) => l.ValidTo = v),
        Field.Choice<PriceList>("status", PricingRules.ListStatuses, l => l.Status, (l, v) => l.Status = v),
        Field.Choice<PriceList>("tierMethod", PricingRules.TierMethods, l => l.TierMethod, (l, v) => l.TierMethod = v),
        Field.Time<PriceList>("publishedAt", l => l.PublishedAt, (_, _) => { }),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<PriceList>> Filters { get; } =
        new Dictionary<string, RecordFilter<PriceList>>
        {
            ["ids"] = (q, v, _) => FilterValue.Ids(v) is { } ids ? q.Where(l => ids.Contains(l.Id)) : null,
            ["status"] = (q, v, _) => PricingRules.ListStatuses.Contains(v) ? q.Where(l => l.Status == v) : null,
            ["scope"] = (q, v, _) => PricingRules.Scopes.Contains(v) ? q.Where(l => l.Scope == v) : null,
            ["companyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.CompanyId == id) : null,
            ["currency"] = (q, v, _) => v.Trim().ToUpperInvariant() is { Length: 3 } code ? q.Where(l => l.Currency == code) : null,
        };

    protected override IOrderedQueryable<PriceList> Order(IQueryable<PriceList> source) => source.OrderBy(l => l.Status).ThenBy(l => l.Name);

    // Liste başlıklarına göre sıralama (sort=name, sort=-validTo ...). Varsayılan sıra durum + ad; "status" anahtarı da aynı sırayı verir.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "name", "-name", "status", "-status", "currency", "-currency", "scope", "-scope", "validFrom", "-validFrom", "validTo", "-validTo",
    ];

    protected override IOrderedQueryable<PriceList> Order(IQueryable<PriceList> source, string? sort) => sort switch
    {
        "name" => source.OrderBy(l => l.Name),
        "-name" => source.OrderByDescending(l => l.Name),
        "-status" => source.OrderByDescending(l => l.Status).ThenBy(l => l.Name),
        "currency" => source.OrderBy(l => l.Currency).ThenBy(l => l.Name),
        "-currency" => source.OrderByDescending(l => l.Currency).ThenBy(l => l.Name),
        "scope" => source.OrderBy(l => l.Scope).ThenBy(l => l.Name),
        "-scope" => source.OrderByDescending(l => l.Scope).ThenBy(l => l.Name),
        "validFrom" => source.OrderBy(l => l.ValidFrom == null).ThenBy(l => l.ValidFrom).ThenBy(l => l.Name),
        "-validFrom" => source.OrderBy(l => l.ValidFrom == null).ThenByDescending(l => l.ValidFrom).ThenBy(l => l.Name),
        "validTo" => source.OrderBy(l => l.ValidTo == null).ThenBy(l => l.ValidTo).ThenBy(l => l.Name),
        "-validTo" => source.OrderBy(l => l.ValidTo == null).ThenByDescending(l => l.ValidTo).ThenBy(l => l.Name),
        _ => Order(source),
    };

    protected override IQueryable<PriceList> Search(IQueryable<PriceList> source, string term) =>
        source.Where(l => l.Name.Contains(term) || (l.Segment != null && l.Segment.Contains(term)));

    protected override async Task AppliedAsync(PriceList entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        var stored = await Context.Data.Set<PriceList>().AsNoTracking().Where(l => l.Id == entity.Id).SingleOrDefaultAsync(cancellationToken);

        if (stored is not null && !PricingRules.CanTransition(stored.Status, entity.Status))
        {
            errors.Add(new RecordFieldError("status", CrmMessages.Pricing.StatusTransition(stored.Status, entity.Status)));
        }
        else if (stored is not null && stored.Status != PricingRules.ListDraft && Changed(stored, entity))
        {
            errors.Add(new RecordFieldError("status", CrmMessages.Pricing.PriceListLocked));
        }

        if (entity.Scope == PricingRules.ScopeCustomer && entity.CompanyId is null)
        {
            errors.Add(new RecordFieldError("companyId", CrmMessages.Pricing.CustomerListCompany));
        }

        if (entity.Scope == PricingRules.ScopeSegment && string.IsNullOrWhiteSpace(entity.Segment))
        {
            errors.Add(new RecordFieldError("segment", CrmMessages.Pricing.SegmentRequired));
        }
        else if (entity.Scope == PricingRules.ScopeSegment
            && (!string.Equals(stored?.Segment, entity.Segment, StringComparison.Ordinal) || await IsOutdatedDraftAsync(stored!, entity, cancellationToken)))
        {
            // Yeni yazılan değer ve alanı eskimiş taslak geçerli fiyat alanının listesinden denetlenir ve o alana bağlanır. Aksi
            // halde değer ve alanı korunur (kayıtta duran eski serbest metin dahil).
            await AssignSegmentAsync(entity, errors, cancellationToken);
        }

        if (entity.Scope != PricingRules.ScopeCustomer)
        {
            entity.CompanyId = null;
        }

        if (entity.Scope != PricingRules.ScopeSegment)
        {
            entity.Segment = null;
            entity.SegmentField = null;
        }

        if (entity.ValidFrom is { } from && entity.ValidTo is { } to && from >= to)
        {
            errors.Add(new RecordFieldError("validTo", CrmMessages.Activity.EndAfterStart));
        }

        if (errors.Count == 0 && entity.Status == PricingRules.ListPublished && stored?.Status != PricingRules.ListPublished)
        {
            await ValidateForPublishAsync(entity, errors, cancellationToken);
            entity.PublishedAt = DateTimeOffset.UtcNow;
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    // Taslağın alanı geçerli fiyat alanından farklı mı? Arşive alma alanı değiştirmez.
    private async Task<bool> IsOutdatedDraftAsync(PriceList stored, PriceList entity, CancellationToken cancellationToken) =>
        stored.Status == PricingRules.ListDraft && entity.Status != PricingRules.ListArchived
        && (stored.SegmentField ?? SegmentationRules.FieldCustomerGroup)
            != (await SegmentationReader.ReadAsync(Context.Data, cancellationToken)).PricingField;

    private async Task AssignSegmentAsync(PriceList entity, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        var segmentation = await SegmentationReader.ReadAsync(Context.Data, cancellationToken);
        string? key;
        bool? active;
        if (segmentation.PricingField == SegmentationRules.FieldCustomerClass)
        {
            var found = segmentation.FindClass(entity.Segment!);
            (key, active) = (found?.Key, found?.Active);
        }
        else
        {
            var listKey = segmentation.PricingField == SegmentationRules.FieldSalesChannel ? CrmModule.Lists.SalesChannel : CrmModule.Lists.CustomerGroup;
            var found = (await Context.ChoiceLists.GetAsync(listKey, cancellationToken)).Find(entity.Segment!);
            (key, active) = (found?.Key, found?.Active);
        }

        if (key is null || active != true)
        {
            errors.Add(new RecordFieldError("segment", key is null ? ServerMessages.Validation.NotInList : ServerMessages.Validation.Retired));
            return;
        }

        entity.Segment = key;
        entity.SegmentField = segmentation.PricingField;
    }

    private static bool Changed(PriceList stored, PriceList entity) =>
        stored.Name != entity.Name || stored.Currency != entity.Currency || stored.Scope != entity.Scope || stored.CompanyId != entity.CompanyId
        || stored.Segment != entity.Segment || stored.ValidFrom != entity.ValidFrom || stored.ValidTo != entity.ValidTo
        || stored.TierMethod != entity.TierMethod;

    // Yayım: kademeler (kalem birimleri temel birime çevrilerek) doğrulanır, sonra Amount dışı her kalemin fiyatı hesaplanıp
    // UnitPrice olarak dondurulur; yayımdan sonra maliyet/liste fiyatı değişse de fiyat, satır yeniden kaydedilmedikçe değişmez.
    // Yayım sırasında kalem satırlarına ayrı denetim satırı yazılmaz: dondurma, liste yayım kaydının denetim satırı içinde aynı işlemde yapılır.
    private async Task ValidateForPublishAsync(PriceList entity, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        List<PriceListItem> items = await Context.Data.Set<PriceListItem>().Where(i => i.PriceListId == entity.Id).ToListAsync(cancellationToken);
        if (items.Count == 0)
        {
            errors.Add(new RecordFieldError("status", CrmMessages.Pricing.PublishNeedsLines));
            return;
        }

        List<Guid> productIds = [.. items.Select(i => i.ProductId).Distinct()];
        Dictionary<Guid, Product> products = await Context.Data.Set<Product>().AsNoTracking().Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        Dictionary<Guid, decimal> factors = await Context.Data.Set<MeasureUnit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FactorToBase, cancellationToken);
        var resolver = new PriceItemResolver(Context.Data);

        foreach (var byProduct in items.GroupBy(i => i.ProductId))
        {
            Product product = products[byProduct.Key];
            try
            {
                PriceListEntry entry = PriceListItemRecordStore.EntryOf(entity, byProduct, PriceListItemRecordStore.Scale(factors, product.BaseUnitId));
                PriceSelector.ValidateTiers(entry);
                if (entity.TierMethod == PricingRules.MethodGraduated)
                {
                    EnsureContiguous([.. entry.Tiers.OrderBy(t => t.MinQuantity)]);
                }
            }
            catch (PricingException ex)
            {
                errors.Add(new RecordFieldError("status", ex.Message));
                return;
            }

            foreach (PriceListItem item in byProduct.Where(i => i.PricingMethod != PricingRules.PricingAmount))
            {
                PriceItemResult result = await resolver.ResolveAsync(
                    new PriceItemRequest(entity.Currency, item.ProductId, item.UnitId, item.PricingMethod, item.Percent,
                        item.RoundingPolicy, item.RoundingOption, item.RoundingAmount),
                    cancellationToken);
                if (!result.IsSuccess)
                {
                    // Maliyet tutarı iletide yer almaz; yalnızca ürün kodu ve hata iletisi.
                    errors.Add(new RecordFieldError("status", CrmMessages.Pricing.PublishItemFailed(product.Code, result.ErrorMessage!)));
                    return;
                }

                item.UnitPrice = result.ItemUnitPrice!.Value;
                item.Touch();
            }
        }
    }

    // Kademeli (Graduated) listede bantlar boşluksuz olmalı; aksi halde miktar karşılanamaz (temel birimde).
    internal static void EnsureContiguous(IReadOnlyList<PriceTier> tiers)
    {
        for (int i = 1; i < tiers.Count; i++)
        {
            if (tiers[i - 1].MaxQuantity != tiers[i].MinQuantity)
            {
                throw new PricingException(PricingErrors.TierOverlap, CrmMessages.Pricing.TierGap.Text);
            }
        }
    }

    protected override async Task BeforeDeleteAsync(PriceList entity, CancellationToken cancellationToken)
    {
        if (entity.Status != PricingRules.ListDraft)
        {
            throw new RecordConflictException(CrmMessages.Pricing.PublishedDelete);
        }

        if (await Context.Data.Set<PriceListItem>().AnyAsync(i => i.PriceListId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.ListHasLines);
        }
    }
}

/// <summary>
/// Fiyat listesi satırı (kademe). Taslak ve yayımlanmış listede eklenir/değişir/silinir, arşivde değişmez; yayımlanmış listede Amount dışı
/// fiyat kayıtta yeniden hesaplanır. Satır başka listeye taşınamaz; ürün başına kademeler çakışamaz.
/// </summary>
internal sealed class PriceListItemRecordStore(CrmStoreContext context) : CrmRecordStore<PriceListItem>(context)
{
    public override string EntityKey => CrmModule.Entities.PriceListItem;

    protected override string ReadPermission => CrmModule.Permissions.PricesRead;

    protected override string WritePermission => CrmModule.Permissions.PricesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<PriceListItem>> Fields { get; } =
    [
        Field.Reference<PriceListItem, PriceList>("priceListId", CrmMessages.Pricing.PriceListNotFound, i => i.PriceListId == Guid.Empty ? null : i.PriceListId,
            (i, v) => i.PriceListId = v ?? Guid.Empty, required: true),
        Field.Reference<PriceListItem, Product>("productId", "Ürün bulunamadı.", i => i.ProductId == Guid.Empty ? null : i.ProductId,
            (i, v) => i.ProductId = v ?? Guid.Empty, required: true),
        Field.ReadOnly<PriceListItem>("productCode", i => i.Product?.Code),
        Field.ReadOnly<PriceListItem>("productName", i => i.Product?.Name),
        Field.Quantity<PriceListItem>("minQuantity", i => i.MinQuantity, (i, v) => i.MinQuantity = v ?? 0m),
        Field.Quantity<PriceListItem>("maxQuantity", i => i.MaxQuantity, (i, v) => i.MaxQuantity = v),
        Field.Quantity<PriceListItem>("unitPrice", i => i.UnitPrice, (i, v) => i.UnitPrice = v ?? 0m),
        Field.Flag<PriceListItem>("isFree", i => i.IsFree, (i, v) => i.IsFree = v),
        Field.Reference<PriceListItem, MeasureUnit>("unitId", "Birim bulunamadı.", i => i.UnitId, (i, v) => i.UnitId = v),
        Field.ReadOnly<PriceListItem>("unitCode", i => i.Unit?.Code),
        Field.Choice<PriceListItem>("pricingMethod", PricingRules.PricingMethods, i => i.PricingMethod, (i, v) => i.PricingMethod = v),
        // Tek sütun (Percent), iki kayıt alanı: maliyet tabanlı yöntemde yüzde yalnızca costPercent'ten (hassas alan) okunur/yazılır.
        PercentField("percent", i => !PricingRules.IsCostBased(i.PricingMethod) ? i.Percent : null,
            (i, v) => { if (!PricingRules.IsCostBased(i.PricingMethod)) { i.Percent = v; } }),
        PercentField("costPercent", i => PricingRules.IsCostBased(i.PricingMethod) ? i.Percent : null,
            (i, v) => { if (PricingRules.IsCostBased(i.PricingMethod)) { i.Percent = v; } }),
        Field.Choice<PriceListItem>("roundingPolicy", PricingRules.RoundingPolicies, i => i.RoundingPolicy, (i, v) => i.RoundingPolicy = v),
        Field.OptionalChoice<PriceListItem>("roundingOption", PricingRules.RoundingOptions, i => i.RoundingOption, (i, v) => i.RoundingOption = v),
        Field.Money<PriceListItem>("roundingAmount", i => i.RoundingAmount, (i, v) => i.RoundingAmount = v),
        Field.Choice<PriceListItem>("quantitySelling", PricingRules.QuantitySellingOptions, i => i.QuantitySelling, (i, v) => i.QuantitySelling = v),
        Field.Reference<PriceListItem, DiscountList>("discountListId", CrmMessages.Pricing.DiscountListNotFound, i => i.DiscountListId, (i, v) => i.DiscountListId = v),
    ];

    // Yöntem yüzdesi: 0 ile 99999,9999 arası, en çok 4 ondalık (liste yüzdesi 100'ü aşabilir; aralık yöntemine göre AppliedAsync'te denetlenir).
    private static RecordField<PriceListItem> PercentField(string name, Func<PriceListItem, decimal?> get, Action<PriceListItem, decimal?> set) =>
        new(name, required: false, nullable: true, node =>
            {
                if (node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<decimal>(out decimal value))
                {
                    return ParsedValue.Fail(ServerMessages.Validation.Number);
                }

                return value is < 0 or > 99_999.9999m || decimal.Round(value, 4) != value
                    ? ParsedValue.Fail(ServerMessages.Validation.Rate)
                    : ParsedValue.Of(value);
            },
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (decimal?)v));

    protected override IReadOnlyDictionary<string, RecordFilter<PriceListItem>> Filters { get; } =
        new Dictionary<string, RecordFilter<PriceListItem>>
        {
            ["priceListId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(i => i.PriceListId == id) : null,
            ["productId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(i => i.ProductId == id) : null,
            ["discountListId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(i => i.DiscountListId == id) : null,
        };

    protected override IQueryable<PriceListItem> Load(IQueryable<PriceListItem> source) => source.Include(i => i.Product).Include(i => i.Unit);

    protected override IOrderedQueryable<PriceListItem> Order(IQueryable<PriceListItem> source) =>
        source.OrderBy(i => i.Product!.Code).ThenBy(i => i.MinQuantity);

    protected override IQueryable<PriceListItem> Search(IQueryable<PriceListItem> source, string term) =>
        source.Where(i => i.Product!.Code.Contains(term) || i.Product.Name.Contains(term));

    /// <summary>
    /// Bir ürünün bir listedeki kademelerinden fiyat seçici girişi. Aralık ve fiyat kalem biriminde saklanır; Min/Max temel birime çevrilir,
    /// <c>PriceUnitFactor</c> (temel birim / kalem birimi) fiyatı bölmeden seçiciye taşınır.
    /// </summary>
    internal static PriceListEntry EntryOf(PriceList list, IEnumerable<PriceListItem> tiers, Func<Guid?, decimal> scale) =>
        new(list.Id, (int)Math.Min(list.Version, int.MaxValue), list.Currency, ScopeOf(list), list.Status == PricingRules.ListPublished,
            list.ValidFrom, list.ValidTo, MethodOf(list.TierMethod),
            [.. tiers.Select(t => new PriceTier(t.MinQuantity * scale(t.UnitId), t.MaxQuantity * scale(t.UnitId), t.UnitPrice, t.IsFree, scale(t.UnitId), t.Id))]);

    /// <summary>Kalem birimi katsayısı / ürün temel birim katsayısı; kalem birimi boşsa (temel birim) ya da bilinmiyorsa 1.</summary>
    internal static Func<Guid?, decimal> Scale(IReadOnlyDictionary<Guid, decimal> factors, Guid baseUnitId) =>
        unitId => unitId is { } id && factors.TryGetValue(id, out decimal factor) && factors.TryGetValue(baseUnitId, out decimal baseFactor) && baseFactor > 0m
            ? factor / baseFactor
            : 1m;

    internal static TierMethod MethodOf(string method) => method switch
    {
        PricingRules.MethodGraduated => TierMethod.Graduated,
        PricingRules.MethodFlat => TierMethod.Flat,
        _ => TierMethod.Volume,
    };

    internal static PriceListScope ScopeOf(PriceList list) => list.Scope switch
    {
        PricingRules.ScopeCustomer => PriceListScope.Customer,
        PricingRules.ScopeSegment => PriceListScope.SegmentOrChannel,
        _ => PriceListScope.TenantDefault,
    };

    protected override async Task AppliedAsync(PriceListItem entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        var stored = await Context.Data.Set<PriceListItem>().AsNoTracking().Where(i => i.Id == entity.Id)
            .Select(i => new { i.PriceListId, i.ProductId, i.PricingMethod, i.DiscountListId }).SingleOrDefaultAsync(cancellationToken);
        if (stored is not null && stored.PriceListId != entity.PriceListId)
        {
            throw new RecordValidationException([new RecordFieldError("priceListId", CrmMessages.Pricing.LineListFixed)]);
        }

        var list = await Context.Data.Set<PriceList>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == entity.PriceListId, cancellationToken);
        if (list is null)
        {
            throw new RecordValidationException([new RecordFieldError("priceListId", CrmMessages.Pricing.PriceListNotFound)]);
        }

        if (list.Status == PricingRules.ListArchived)
        {
            errors.Add(new RecordFieldError("priceListId", CrmMessages.Pricing.ArchivedLinesLocked));
        }

        var product = await Context.Data.Set<Product>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == entity.ProductId, cancellationToken);
        if (product is null)
        {
            throw new RecordValidationException([new RecordFieldError("productId", "Ürün bulunamadı.")]);
        }

        bool amount = entity.PricingMethod == PricingRules.PricingAmount;
        bool costBased = PricingRules.IsCostBased(entity.PricingMethod);
        string percentField = costBased ? "costPercent" : "percent";

        // Birim: ürünün temel birimiyle aynı birim grubunda olmalı (grup yoksa GroupKey).
        if (entity.UnitId is { } unitId && unitId != product.BaseUnitId)
        {
            var pair = await Context.Data.Set<MeasureUnit>().AsNoTracking().Where(u => u.Id == unitId || u.Id == product.BaseUnitId)
                .Select(u => new { u.Id, u.UnitGroupId, u.GroupKey }).ToListAsync(cancellationToken);
            var unit = pair.FirstOrDefault(u => u.Id == unitId);
            var baseUnit = pair.FirstOrDefault(u => u.Id == product.BaseUnitId);
            if (unit is null || baseUnit is null
                || (unit.UnitGroupId, unit.UnitGroupId is null ? unit.GroupKey : null) != (baseUnit.UnitGroupId, baseUnit.UnitGroupId is null ? baseUnit.GroupKey : null))
            {
                errors.Add(new RecordFieldError("unitId", CrmMessages.Pricing.ItemUnitGroup));
            }
        }

        // İndirim listesi: yeni ya da değişen bağda liste etkin olmalı; Amount türü fiyat listesiyle aynı para biriminde olmalı.
        if (entity.DiscountListId is { } discountListId)
        {
            var discount = await Context.Data.Set<DiscountList>().AsNoTracking().Where(d => d.Id == discountListId)
                .Select(d => new { d.IsActive, d.Kind, d.Currency }).SingleOrDefaultAsync(cancellationToken);
            if (discount is null)
            {
                errors.Add(new RecordFieldError("discountListId", CrmMessages.Pricing.DiscountListNotFound));
            }
            else
            {
                if (stored?.DiscountListId != discountListId && !discount.IsActive)
                {
                    errors.Add(new RecordFieldError("discountListId", CrmMessages.Pricing.DiscountListInactive));
                }

                if (discount.Kind == PricingRules.DiscountKindAmount && !string.Equals(discount.Currency, list.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new RecordFieldError("discountListId", CrmMessages.Pricing.DiscountListCurrency));
                }
            }
        }

        if (amount)
        {
            // Tutar yönteminde yüzde ve yuvarlama anlamsızdır; boşa çekilir.
            entity.Percent = null;
            entity.RoundingPolicy = PricingRules.RoundingNone;
            entity.RoundingOption = null;
            entity.RoundingAmount = null;
        }
        else
        {
            if (entity.IsFree)
            {
                errors.Add(new RecordFieldError("isFree", CrmMessages.Pricing.ItemFreeAmountOnly));
            }

            if (list.TierMethod == PricingRules.MethodFlat)
            {
                errors.Add(new RecordFieldError("pricingMethod", CrmMessages.Pricing.ItemFlatAmountOnly));
            }

            if (entity.Percent is null)
            {
                errors.Add(new RecordFieldError(percentField, CrmMessages.Pricing.ItemPercentRequired));
            }

            if (entity.RoundingPolicy == PricingRules.RoundingNone)
            {
                if (entity.RoundingOption is not null)
                {
                    errors.Add(new RecordFieldError("roundingOption", "Yuvarlama yokken seçenek girilemez."));
                }

                if (entity.RoundingAmount is not null)
                {
                    errors.Add(new RecordFieldError("roundingAmount", "Yuvarlama yokken tutar girilemez."));
                }
            }
            else
            {
                if (entity.RoundingOption is null)
                {
                    errors.Add(new RecordFieldError("roundingOption", "Yuvarlama için seçenek zorunludur."));
                }

                if (entity.RoundingAmount is null)
                {
                    errors.Add(new RecordFieldError("roundingAmount", "Yuvarlama için tutar zorunludur."));
                }
            }

            // Fiyat taslakta hesaplanmaz (0 saklanır), yayımda dondurulur; yayımlanmış listede aşağıda kayıt anında hesaplanır.
            entity.UnitPrice = 0m;
        }

        // Kayıtlı yöntem maliyet tabanlıysa saklı yüzde hassastır: maliyet izni olmayan kullanıcı kalemi değiştiremez
        // (yöntemi liste yüzdesine çevirip saklı yüzdeyi "percent" alanında okuyamaz, hesabı da bozamaz).
        bool touchesCost = costBased || (stored is not null && PricingRules.IsCostBased(stored.PricingMethod));
        if (touchesCost && !await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.ProductCostsRead, cancellationToken))
        {
            errors.Add(new RecordFieldError("pricingMethod", CrmMessages.Pricing.ItemCostPermission));
        }
        else if (!amount && errors.Count == 0)
        {
            // Yüzde aralığı, eksik maliyet/liste fiyatı, para birimi farkı ve yuvarlama sonucu gerçek ürün verisiyle denetlenir (kur uydurulmaz).
            PriceItemResult result = await new PriceItemResolver(Context.Data).ResolveAsync(
                new PriceItemRequest(list.Currency, entity.ProductId, entity.UnitId, entity.PricingMethod, entity.Percent,
                    entity.RoundingPolicy, entity.RoundingOption, entity.RoundingAmount),
                cancellationToken);
            if (!result.IsSuccess)
            {
                errors.Add(new RecordFieldError(result.ErrorCode == PricingErrors.InvalidRate ? percentField : "pricingMethod", result.ErrorMessage!));
            }
            else if (list.Status == PricingRules.ListPublished)
            {
                entity.UnitPrice = result.ItemUnitPrice!.Value;
            }
        }

        if (entity.IsFree)
        {
            entity.UnitPrice = 0m;
        }

        if (entity.MaxQuantity is { } max && max <= entity.MinQuantity)
        {
            errors.Add(new RecordFieldError("maxQuantity", CrmMessages.Pricing.MaxAboveMin));
        }

        if (errors.Count == 0)
        {
            // Kademe örtüşmesi kalem birimlerinden bağımsız, temel birime çevrilmiş aralıklarla denetlenir.
            var siblings = await Context.Data.Set<PriceListItem>().AsNoTracking()
                .Where(i => i.PriceListId == entity.PriceListId && i.ProductId == entity.ProductId && i.Id != entity.Id).ToListAsync(cancellationToken);
            Dictionary<Guid, decimal> factors = await Context.Data.Set<MeasureUnit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FactorToBase, cancellationToken);
            try
            {
                PriceListEntry entry = EntryOf(list, [.. siblings, entity], Scale(factors, product.BaseUnitId));
                PriceSelector.ValidateTiers(entry);
                if (IsPublishedGraduated(list))
                {
                    PriceListRecordStore.EnsureContiguous([.. entry.Tiers.OrderBy(t => t.MinQuantity)]);
                }
            }
            catch (PricingException ex)
            {
                errors.Add(new RecordFieldError("minQuantity", ex.Message));
            }

            // Ürün değiştiyse eski ürünün kalan bantları da boşluksuz kalmalı.
            if (IsPublishedGraduated(list) && stored is not null && stored.ProductId != entity.ProductId
                && !await RemainingTiersContiguousAsync(list, stored.ProductId, entity.Id, cancellationToken))
            {
                errors.Add(new RecordFieldError("productId", CrmMessages.Pricing.TierGap));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(PriceListItem entity, CancellationToken cancellationToken)
    {
        PriceList? list = await Context.Data.Set<PriceList>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == entity.PriceListId, cancellationToken);
        if (list is null || list.Status == PricingRules.ListArchived)
        {
            throw new RecordConflictException(CrmMessages.Pricing.ArchivedLinesLocked);
        }

        if (list.Status != PricingRules.ListPublished)
        {
            return;
        }

        // Yayımlanmış liste satırsız kalamaz.
        if (!await Context.Data.Set<PriceListItem>().AnyAsync(i => i.PriceListId == entity.PriceListId && i.Id != entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.PublishedLastLine);
        }

        if (IsPublishedGraduated(list) && !await RemainingTiersContiguousAsync(list, entity.ProductId, entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.TierGap);
        }
    }

    private static bool IsPublishedGraduated(PriceList list) =>
        list.Status == PricingRules.ListPublished && list.TierMethod == PricingRules.MethodGraduated;

    // Verilen satır çıkarılınca ürünün listede kalan bantları (temel birimde) boşluksuz mu?
    private async Task<bool> RemainingTiersContiguousAsync(PriceList list, Guid productId, Guid excludedId, CancellationToken cancellationToken)
    {
        List<PriceListItem> remaining = await Context.Data.Set<PriceListItem>().AsNoTracking()
            .Where(i => i.PriceListId == list.Id && i.ProductId == productId && i.Id != excludedId).ToListAsync(cancellationToken);
        Guid baseUnitId = await Context.Data.Set<Product>().AsNoTracking().Where(p => p.Id == productId).Select(p => p.BaseUnitId)
            .SingleOrDefaultAsync(cancellationToken);
        Dictionary<Guid, decimal> factors = await Context.Data.Set<MeasureUnit>().AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FactorToBase, cancellationToken);
        try
        {
            PriceListRecordStore.EnsureContiguous([.. EntryOf(list, remaining, Scale(factors, baseUnitId)).Tiers.OrderBy(t => t.MinQuantity)]);
            return true;
        }
        catch (PricingException)
        {
            return false;
        }
    }
}

/// <summary>Paket bileşeni (ADR-0018). Bileşen kendisi olamaz; doğrudan ya da dolaylı döngü reddedilir; bir paket-bileşen çifti bir kez bulunur.</summary>
internal sealed class ProductComponentRecordStore(CrmStoreContext context) : CrmRecordStore<ProductComponent>(context)
{
    public override string EntityKey => CrmModule.Entities.ProductComponent;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<ProductComponent>> Fields { get; } =
    [
        Field.Reference<ProductComponent, Product>("packageId", "Paket ürünü bulunamadı.", c => c.PackageId == Guid.Empty ? null : c.PackageId,
            (c, v) => c.PackageId = v ?? Guid.Empty, required: true),
        Field.Reference<ProductComponent, Product>("componentId", "Bileşen ürünü bulunamadı.", c => c.ComponentId == Guid.Empty ? null : c.ComponentId,
            (c, v) => c.ComponentId = v ?? Guid.Empty, required: true),
        Field.ReadOnly<ProductComponent>("componentCode", c => c.Component?.Code),
        Field.ReadOnly<ProductComponent>("componentName", c => c.Component?.Name),
        Field.Decimal<ProductComponent>("quantity", c => c.Quantity, (c, v) => { if (v is { } q) { c.Quantity = q; } }),
        Field.Flag<ProductComponent>("isOptional", c => c.IsOptional, (c, v) => c.IsOptional = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ProductComponent>> Filters { get; } =
        new Dictionary<string, RecordFilter<ProductComponent>>
        {
            ["packageId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.PackageId == id) : null,
            ["componentId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.ComponentId == id) : null,
        };

    protected override IQueryable<ProductComponent> Load(IQueryable<ProductComponent> source) => source.Include(c => c.Component);

    protected override IOrderedQueryable<ProductComponent> Order(IQueryable<ProductComponent> source) => source.OrderBy(c => c.Component!.Code);

    protected override IQueryable<ProductComponent> Search(IQueryable<ProductComponent> source, string term) =>
        source.Where(c => c.Component!.Code.Contains(term) || c.Component.Name.Contains(term));

    protected override async Task AppliedAsync(ProductComponent entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        if (entity.PackageId == entity.ComponentId)
        {
            errors.Add(new RecordFieldError("componentId", CrmMessages.Pricing.PackageSelf));
        }
        else
        {
            if (await Context.Data.Set<ProductComponent>().AnyAsync(c => c.Id != entity.Id && c.PackageId == entity.PackageId && c.ComponentId == entity.ComponentId, cancellationToken))
            {
                errors.Add(new RecordFieldError("componentId", CrmMessages.Pricing.ComponentExists));
            }

            var edges = await Context.Data.Set<ProductComponent>().AsNoTracking().Where(c => c.Id != entity.Id)
                .Select(c => new { c.PackageId, c.ComponentId }).ToListAsync(cancellationToken);
            var graph = edges.GroupBy(e => e.PackageId).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)[.. g.Select(e => e.ComponentId)]);
            graph[entity.PackageId] = [.. graph.GetValueOrDefault(entity.PackageId) ?? [], entity.ComponentId];
            try
            {
                PackageCalculator.EnsureNoCycle(entity.PackageId, graph);
            }
            catch (PricingException ex)
            {
                errors.Add(new RecordFieldError("componentId", ex.Message));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}

/// <summary>
/// İlişkili ürün: kendine ilişki, aynı (ürün, ilişkili, tür) ve aynı türde ters yönde TwoWay çakışması reddedilir.
/// Ürünler tenant süzgeçli Reference alanlarıyla doğrulanır (başka tenant ürünü bulunamaz).
/// </summary>
internal sealed class ProductRelationshipRecordStore(CrmStoreContext context) : CrmRecordStore<ProductRelationship>(context)
{
    public override string EntityKey => CrmModule.Entities.ProductRelationship;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<ProductRelationship>> Fields { get; } =
    [
        Field.Reference<ProductRelationship, Product>("productId", "Ürün bulunamadı.", r => r.ProductId == Guid.Empty ? null : r.ProductId,
            (r, v) => r.ProductId = v ?? Guid.Empty, required: true),
        Field.Reference<ProductRelationship, Product>("relatedProductId", "İlişkili ürün bulunamadı.", r => r.RelatedProductId == Guid.Empty ? null : r.RelatedProductId,
            (r, v) => r.RelatedProductId = v ?? Guid.Empty, required: true),
        Field.ReadOnly<ProductRelationship>("relatedProductCode", r => r.RelatedProduct?.Code),
        Field.ReadOnly<ProductRelationship>("relatedProductName", r => r.RelatedProduct?.Name),
        Field.Choice<ProductRelationship>("type", ProductRelationshipRules.Types, r => r.Type, (r, v) => r.Type = v),
        Field.Choice<ProductRelationship>("direction", ProductRelationshipRules.Directions, r => r.Direction, (r, v) => r.Direction = v),
        Field.Date<ProductRelationship>("validTo", r => r.ValidTo, (r, v) => r.ValidTo = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ProductRelationship>> Filters { get; } =
        new Dictionary<string, RecordFilter<ProductRelationship>>
        {
            ["productId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(r => r.ProductId == id) : null,
            ["relatedProductId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(r => r.RelatedProductId == id) : null,
            ["type"] = (q, v, _) => ProductRelationshipRules.Types.Contains(v) ? q.Where(r => r.Type == v) : null,
        };

    protected override IQueryable<ProductRelationship> Load(IQueryable<ProductRelationship> source) => source.Include(r => r.RelatedProduct);

    protected override IOrderedQueryable<ProductRelationship> Order(IQueryable<ProductRelationship> source) =>
        source.OrderBy(r => r.Type).ThenBy(r => r.RelatedProduct!.Code);

    protected override IQueryable<ProductRelationship> Search(IQueryable<ProductRelationship> source, string term) =>
        source.Where(r => r.RelatedProduct!.Code.Contains(term) || r.RelatedProduct.Name.Contains(term));

    protected override async Task AppliedAsync(ProductRelationship entity, JsonObject values, CancellationToken cancellationToken)
    {
        if (entity.ProductId == entity.RelatedProductId)
        {
            throw new RecordValidationException([new RecordFieldError("relatedProductId", CrmMessages.Pricing.RelationshipSelf)]);
        }

        var errors = new List<RecordFieldError>();
        var set = Context.Data.Set<ProductRelationship>();
        if (await set.AnyAsync(r => r.Id != entity.Id && r.ProductId == entity.ProductId && r.RelatedProductId == entity.RelatedProductId && r.Type == entity.Type, cancellationToken))
        {
            errors.Add(new RecordFieldError("relatedProductId", CrmMessages.Pricing.RelationshipExists));
        }
        else
        {
            var reverse = await set.AsNoTracking().Where(r => r.ProductId == entity.RelatedProductId && r.RelatedProductId == entity.ProductId && r.Type == entity.Type)
                .Select(r => r.Direction).ToListAsync(cancellationToken);
            if (reverse.Count > 0 && (entity.Direction == ProductRelationshipRules.TwoWay || reverse.Contains(ProductRelationshipRules.TwoWay)))
            {
                errors.Add(new RecordFieldError("relatedProductId", CrmMessages.Pricing.RelationshipReverse));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}

/// <summary>İndirim politikası (ADR-0018): yüzde ya da tutar (tam biri); tutar için para birimi zorunlu; geçerlilik aralığı sıralı.</summary>
internal sealed class DiscountPolicyRecordStore(CrmStoreContext context) : CrmRecordStore<DiscountPolicy>(context)
{
    public override string EntityKey => CrmModule.Entities.DiscountPolicy;

    protected override string ReadPermission => CrmModule.Permissions.PricesRead;

    protected override string WritePermission => CrmModule.Permissions.PricesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<DiscountPolicy>> Fields { get; } =
    [
        Field.Text<DiscountPolicy>("name", DiscountPolicy.NameMaxLength, d => d.Name, (d, v) => d.Name = v!, required: true),
        Field.Rate<DiscountPolicy>("percent", d => d.Percent, (d, v) => d.Percent = v),
        Field.Money<DiscountPolicy>("amount", d => d.Amount, (d, v) => d.Amount = v),
        Field.OptionalCurrency<DiscountPolicy>("currency", d => d.Currency, (d, v) => d.Currency = v),
        Field.Count<DiscountPolicy>("priority", d => d.Priority, (d, v) => d.Priority = v),
        Field.Flag<DiscountPolicy>("stackable", d => d.Stackable, (d, v) => d.Stackable = v),
        Field.Rate<DiscountPolicy>("maxTotalPercent", d => d.MaxTotalPercent, (d, v) => d.MaxTotalPercent = v),
        Field.Rate<DiscountPolicy>("approvalAbovePercent", d => d.ApprovalAbovePercent, (d, v) => d.ApprovalAbovePercent = v),
        Field.Date<DiscountPolicy>("validFrom", d => d.ValidFrom, (d, v) => d.ValidFrom = v),
        Field.Date<DiscountPolicy>("validTo", d => d.ValidTo, (d, v) => d.ValidTo = v),
        Field.Flag<DiscountPolicy>("isActive", d => d.IsActive, (d, v) => d.IsActive = v),
        Field.Text<DiscountPolicy>("customerGroup", ChoiceValueKeys.MaxLength, d => d.CustomerGroup, (d, v) => d.CustomerGroup = v),
        Field.Flag<DiscountPolicy>("autoApply", d => d.AutoApply, (d, v) => d.AutoApply = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DiscountPolicy>> Filters { get; } =
        new Dictionary<string, RecordFilter<DiscountPolicy>>
        {
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(d => d.IsActive == active) : null,
        };

    protected override IOrderedQueryable<DiscountPolicy> Order(IQueryable<DiscountPolicy> source) => source.OrderBy(d => d.Priority).ThenBy(d => d.Name);

    protected override IQueryable<DiscountPolicy> Search(IQueryable<DiscountPolicy> source, string term) => source.Where(d => d.Name.Contains(term));

    protected override async Task AppliedAsync(DiscountPolicy entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        await AssignCustomerGroupAsync(entity, errors, cancellationToken);
        if (entity.AutoApply && entity.CustomerGroup is null)
        {
            errors.Add(new RecordFieldError("autoApply", CrmMessages.Pricing.AutoApplyNeedsGroup));
        }

        if ((entity.Percent is null) == (entity.Amount is null))
        {
            errors.Add(new RecordFieldError("percent", CrmMessages.Pricing.PercentOrAmount));
        }

        if (entity.Percent is 0)
        {
            errors.Add(new RecordFieldError("percent", CrmMessages.Pricing.PercentPositive));
        }

        if (entity.Amount is 0)
        {
            errors.Add(new RecordFieldError("amount", CrmMessages.Pricing.AmountPositive));
        }

        if (entity.Amount is not null && string.IsNullOrEmpty(entity.Currency))
        {
            errors.Add(new RecordFieldError("currency", CrmMessages.Pricing.AmountCurrency));
        }

        if (entity.Amount is null)
        {
            entity.Currency = null;
        }

        if (entity.ValidFrom is { } from && entity.ValidTo is { } to && from > to)
        {
            errors.Add(new RecordFieldError("validTo", ServerMessages.Validation.EndBeforeStart));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    // Grup değiştiyse seçim listesinde etkin olmalıdır ve listedeki anahtarla yazılır; değişmeyen (kullanımdan kalkmış) değer korunur.
    private async Task AssignCustomerGroupAsync(DiscountPolicy entity, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entity.CustomerGroup))
        {
            entity.CustomerGroup = null;
            return;
        }

        string? stored = await Context.Data.Set<DiscountPolicy>().AsNoTracking().Where(d => d.Id == entity.Id)
            .Select(d => d.CustomerGroup).SingleOrDefaultAsync(cancellationToken);
        if (string.Equals(stored, entity.CustomerGroup, StringComparison.OrdinalIgnoreCase))
        {
            entity.CustomerGroup = stored;
            return;
        }

        var found = (await Context.ChoiceLists.GetAsync(CrmModule.Lists.CustomerGroup, cancellationToken)).Find(entity.CustomerGroup);
        if (found is null || !found.Active)
        {
            errors.Add(new RecordFieldError("customerGroup", found is null ? ServerMessages.Validation.NotInList : ServerMessages.Validation.Retired));
            return;
        }

        entity.CustomerGroup = found.Key;
    }
}

/// <summary>
/// İndirim listesi (hacim indirimi): ad tenant'ta benzersiz; tür Percent ya da Amount (Amount'ta para birimi zorunlu, Percent'te boş).
/// Aralığı olan listenin türü ve para birimi değişmez; fiyat kalemine bağlı liste silinemez; silinen listenin aralıkları da gider.
/// </summary>
internal sealed class DiscountListRecordStore(CrmStoreContext context) : CrmRecordStore<DiscountList>(context)
{
    public override string EntityKey => CrmModule.Entities.DiscountList;

    protected override string ReadPermission => CrmModule.Permissions.PricesRead;

    protected override string WritePermission => CrmModule.Permissions.PricesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<DiscountList>> Fields { get; } =
    [
        Field.Text<DiscountList>("name", DiscountList.NameMaxLength, d => d.Name, (d, v) => d.Name = v!, required: true),
        Field.Choice<DiscountList>("kind", PricingRules.DiscountKinds, d => d.Kind, (d, v) => d.Kind = v),
        Field.OptionalCurrency<DiscountList>("currency", d => d.Currency, (d, v) => d.Currency = v),
        Field.Flag<DiscountList>("isActive", d => d.IsActive, (d, v) => d.IsActive = v),
        CatalogFields.ReadOnlyCount<DiscountList>("rangeCount", d => d.Ranges.Count),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DiscountList>> Filters { get; } =
        new Dictionary<string, RecordFilter<DiscountList>>
        {
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(d => d.IsActive == active) : null,
            ["kind"] = (q, v, _) => PricingRules.DiscountKinds.Contains(v) ? q.Where(d => d.Kind == v) : null,
        };

    protected override IQueryable<DiscountList> Load(IQueryable<DiscountList> source) => source.Include(d => d.Ranges);

    protected override IOrderedQueryable<DiscountList> Order(IQueryable<DiscountList> source) => source.OrderBy(d => d.Name);

    protected override IQueryable<DiscountList> Search(IQueryable<DiscountList> source, string term) => source.Where(d => d.Name.Contains(term));

    protected override async Task AppliedAsync(DiscountList entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        entity.Name = entity.Name.Trim();
        if (await Context.Data.Set<DiscountList>().AnyAsync(d => d.Id != entity.Id && d.Name == entity.Name, cancellationToken))
        {
            errors.Add(new RecordFieldError("name", CrmMessages.Pricing.DiscountListNameTaken));
        }

        if (entity.Kind == PricingRules.DiscountKindAmount)
        {
            if (string.IsNullOrEmpty(entity.Currency))
            {
                errors.Add(new RecordFieldError("currency", CrmMessages.Pricing.AmountCurrency));
            }
        }
        else
        {
            entity.Currency = null;
        }

        var stored = await Context.Data.Set<DiscountList>().AsNoTracking().Where(d => d.Id == entity.Id)
            .Select(d => new { d.Kind, d.Currency }).SingleOrDefaultAsync(cancellationToken);
        if (stored is not null && (stored.Kind != entity.Kind || stored.Currency != entity.Currency)
            && (await Context.Data.Set<DiscountListRange>().AnyAsync(r => r.DiscountListId == entity.Id, cancellationToken)
                || await Context.Data.Set<PriceListItem>().AnyAsync(i => i.DiscountListId == entity.Id, cancellationToken)))
        {
            errors.Add(new RecordFieldError("kind", CrmMessages.Pricing.DiscountListLocked));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(DiscountList entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<PriceListItem>().AnyAsync(i => i.DiscountListId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.DiscountListInUse);
        }
    }
}

/// <summary>İndirim aralığı: listenin diğer aralıklarıyla birlikte <see cref="VolumeRangeRules.Validate"/> ile denetlenir (örtüşme, uçlar, değer sınırı).</summary>
internal sealed class DiscountListRangeRecordStore(CrmStoreContext context) : CrmRecordStore<DiscountListRange>(context)
{
    public override string EntityKey => CrmModule.Entities.DiscountListRange;

    protected override string ReadPermission => CrmModule.Permissions.PricesRead;

    protected override string WritePermission => CrmModule.Permissions.PricesWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<DiscountListRange>> Fields { get; } =
    [
        Field.Reference<DiscountListRange, DiscountList>("discountListId", CrmMessages.Pricing.DiscountListNotFound,
            r => r.DiscountListId == Guid.Empty ? null : r.DiscountListId, (r, v) => r.DiscountListId = v ?? Guid.Empty, required: true),
        Field.Decimal<DiscountListRange>("beginQuantity", r => r.BeginQuantity, (r, v) => r.BeginQuantity = v ?? 0m),
        Field.Decimal<DiscountListRange>("endQuantity", r => r.EndQuantity, (r, v) => r.EndQuantity = v),
        Field.Decimal<DiscountListRange>("value", r => r.Value, (r, v) => r.Value = v ?? 0m),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<DiscountListRange>> Filters { get; } =
        new Dictionary<string, RecordFilter<DiscountListRange>>
        {
            ["discountListId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(r => r.DiscountListId == id) : null,
        };

    protected override IOrderedQueryable<DiscountListRange> Order(IQueryable<DiscountListRange> source) =>
        source.OrderBy(r => r.DiscountListId).ThenBy(r => r.BeginQuantity);

    // Aralıkta aranacak metin alanı yok; arama yalnızca listeyi süzgeçsiz bırakır.
    protected override IQueryable<DiscountListRange> Search(IQueryable<DiscountListRange> source, string term) => source;

    protected override async Task AppliedAsync(DiscountListRange entity, JsonObject values, CancellationToken cancellationToken)
    {
        string? kind = await Context.Data.Set<DiscountList>().AsNoTracking().Where(d => d.Id == entity.DiscountListId)
            .Select(d => d.Kind).SingleOrDefaultAsync(cancellationToken);
        if (kind is null)
        {
            throw new RecordValidationException([new RecordFieldError("discountListId", CrmMessages.Pricing.DiscountListNotFound)]);
        }

        var siblings = await Context.Data.Set<DiscountListRange>().AsNoTracking()
            .Where(r => r.DiscountListId == entity.DiscountListId && r.Id != entity.Id)
            .Select(r => new VolumeDiscountRange(r.BeginQuantity, r.EndQuantity, r.Value)).ToListAsync(cancellationToken);
        try
        {
            VolumeRangeRules.Validate(kind, [.. siblings, new VolumeDiscountRange(entity.BeginQuantity, entity.EndQuantity, entity.Value)]);
        }
        catch (PricingException ex)
        {
            string field = ex.Code switch
            {
                PricingErrors.InvalidRate => "value",
                PricingErrors.TierOverlap => "beginQuantity",
                _ => entity.EndQuantity is { } end && end < entity.BeginQuantity ? "endQuantity" : "beginQuantity",
            };
            throw new RecordValidationException([new RecordFieldError(field, ex.Message)]);
        }
    }
}
