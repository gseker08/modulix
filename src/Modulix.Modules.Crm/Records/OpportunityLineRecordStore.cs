using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Fırsat ürün satırları: "crm.opportunity-line". Okuma ve yazma fırsat izinleriyle ve fırsatın veri kapsamıyla olur (rakip satırı kalıbı).
/// Satır tutarı sunucuda hesaplanır; tutar kaynağı "Lines" ise fırsat tutarı satırla aynı işlemde yeniden hesaplanır
/// (<see cref="OpportunityLineTotals"/>). Kapanmış fırsatın satırı eklenemez, değiştirilemez, silinemez. Fiyat, indirim ve satır tutarı
/// hassas alandır (<c>crm.opportunity-amounts.read</c>): izni olmayan bunları göndermez, birim fiyat fırsatın fiyat listesinden çözülür.
/// Katalog fiyatlı satıra indirim listesinin hacim indirimi sunucuda uygulanır (elle fiyatlı satıra uygulanmaz).
/// </summary>
internal sealed class OpportunityLineRecordStore(CrmStoreContext context, IPriceCalculator calculator) : CrmRecordStore<OpportunityLine>(context)
{
    private bool creating;
    private Opportunity? opportunity;

    public override string EntityKey => CrmModule.Entities.OpportunityLine;

    protected override string ReadPermission => CrmModule.Permissions.OpportunitiesRead;

    protected override string WritePermission => CrmModule.Permissions.OpportunitiesWrite;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => CrmModule.Entities.Opportunity;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<OpportunityLine>> Fields { get; } =
    [
        Field.SharedId<OpportunityLine>("opportunityId", l => l.OpportunityId),
        Field.Count<OpportunityLine>("position", l => l.Position, (l, v) => l.Position = v),
        Field.Reference<OpportunityLine, Product>("productId", CrmMessages.Opportunity.LineProductNotFound, l => l.ProductId, (l, v) => l.ProductId = v),
        Field.Text<OpportunityLine>("productCode", OpportunityLine.CodeMaxLength, l => l.ProductCode, (l, v) => l.ProductCode = v),
        Field.Text<OpportunityLine>("name", OpportunityLine.NameMaxLength, l => l.Name, (l, v) => l.Name = v ?? string.Empty),
        Field.Reference<OpportunityLine, MeasureUnit>("unitId", "Birim bulunamadı.", l => l.UnitId, (l, v) => l.UnitId = v),
        Field.Text<OpportunityLine>("unitName", OpportunityLine.UnitNameMaxLength, l => l.UnitName, (l, v) => l.UnitName = v),
        Field.Quantity<OpportunityLine>("quantity", l => l.Quantity, (l, v) => l.Quantity = v ?? 0m),
        Field.Quantity<OpportunityLine>("unitPrice", l => l.UnitPrice, (l, v) => l.UnitPrice = v ?? 0m),
        Field.Choice<OpportunityLine>("discountKind", OpportunityLineMath.DiscountKinds, l => l.DiscountKind, (l, v) => l.DiscountKind = v),
        Field.Money<OpportunityLine>("discountValue", l => l.DiscountValue, (l, v) => l.DiscountValue = v ?? 0m),
        // Satır tutarı yalnızca sunucuda hesaplanır; istemciden gelen değer yok sayılır.
        Field.Money<OpportunityLine>("lineTotal", l => l.LineTotal, (l, v) => l.LineTotal = v ?? 0m).AsSystem(),
        Field.Text<OpportunityLine>("description", OpportunityLine.TextMaxLength, l => l.Description, (l, v) => l.Description = v),
        Field.ReadOnlyFlag<OpportunityLine>("priceOverridden", l => l.PriceOverridden),
        Field.Id<OpportunityLine>("volumeDiscountListId", l => l.VolumeDiscountListId, (_, _) => { }).AsSystem(),
        Field.Text<OpportunityLine>("volumeDiscountListName", DiscountList.NameMaxLength, l => l.VolumeDiscountListName, (_, _) => { }).AsSystem(),
        Field.Rate<OpportunityLine>("volumeDiscountPercent", l => l.VolumeDiscountPercent, (_, _) => { }).AsSystem(),
        Field.Quantity<OpportunityLine>("volumeDiscountUnitAmount", l => l.VolumeDiscountUnitAmount, (_, _) => { }).AsSystem(),
        Field.Money<OpportunityLine>("volumeDiscount", l => l.VolumeDiscount, (_, _) => { }).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<OpportunityLine>> Filters { get; } =
        new Dictionary<string, RecordFilter<OpportunityLine>>
        {
            ["opportunityId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.OpportunityId == id) : null,
            ["productId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.ProductId == id) : null,
        };

    protected override IOrderedQueryable<OpportunityLine> Order(IQueryable<OpportunityLine> source) =>
        source.OrderBy(l => l.OpportunityId).ThenBy(l => l.Position).ThenBy(l => l.CreatedAt);

    protected override IQueryable<OpportunityLine> Search(IQueryable<OpportunityLine> source, string term) =>
        source.Where(l => l.Name.Contains(term) || (l.ProductCode != null && l.ProductCode.Contains(term)));

    protected override IQueryable<OpportunityLine> ScopeToOwners(IQueryable<OpportunityLine> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(id => (Guid?)id).ToList();
        var opportunities = Context.Data.Set<Opportunity>();
        return source.Where(l => opportunities.Any(o => o.Id == l.OpportunityId && ids.Contains(o.OwnerId)));
    }

    protected override Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken) =>
        OpportunityLinks.InScopeAsync(Context, record, owners, cancellationToken);

    protected override Guid? ParentIdOf(RecordData record) => OpportunityLinks.ParentId(record);

    protected override Expression<Func<OpportunityLine, bool>>? SharedParentFilter(List<Guid> sharedParentIds) =>
        l => sharedParentIds.Contains(l.OpportunityId);

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        OpportunityLine entity, JsonObject values, CancellationToken cancellationToken)
    {
        var opportunityId = FieldNamed("opportunityId").Parse(values["opportunityId"]).Value as Guid?;
        if (opportunityId is null)
        {
            throw new RecordValidationException([new RecordFieldError("opportunityId", ServerMessages.Validation.Required)]);
        }

        // Görülemeyen fırsat "bulunamadı", görülen ama güncelleme kapsamı dışındaki 403.
        await OpportunityLinks.RequireEditableAsync(Context, opportunityId.Value, cancellationToken);

        creating = true;
        entity.OpportunityId = opportunityId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(OpportunityLine entity, JsonObject values, CancellationToken cancellationToken)
    {
        bool isNew = creating;
        creating = false;

        var parent = await LoadParentAsync(entity.OpportunityId, cancellationToken);
        if (OpportunityStatus.IsClosed(parent.Status))
        {
            throw new RecordValidationException([new RecordFieldError("opportunityId", CrmMessages.Opportunity.LinesLocked)]);
        }

        var original = isNew
            ? null
            : await Context.Data.Set<OpportunityLine>().AsNoTracking().Where(l => l.Id == entity.Id)
                .Select(l => new StoredLine(l.ProductId, l.UnitId, l.Quantity, l.UnitPrice, l.PriceOverridden))
                .SingleOrDefaultAsync(cancellationToken);

        if (isNew && await Context.Data.Set<OpportunityLine>().CountAsync(l => l.OpportunityId == parent.Id, cancellationToken) >= OpportunityLine.MaxLinesPerOpportunity)
        {
            throw new RecordValidationException([new RecordFieldError("opportunityId", CrmMessages.Opportunity.LineLimit(OpportunityLine.MaxLinesPerOpportunity))]);
        }

        bool canAmounts = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.OpportunityAmountsRead, cancellationToken);
        bool productChanged = entity.ProductId is not null && (isNew || original?.ProductId != entity.ProductId);
        bool unitChanged = !isNew && original?.UnitId != entity.UnitId;

        var errors = new List<RecordFieldError>();
        entity.Name = (entity.Name ?? string.Empty).Trim();

        if (entity.ProductId is { } productId)
        {
            var product = await Context.Data.Set<Product>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken);
            if (product is null)
            {
                errors.Add(new RecordFieldError("productId", CrmMessages.Opportunity.LineProductNotFound));
            }
            else if (productChanged && product.Status != CatalogRules.StatusActive)
            {
                errors.Add(new RecordFieldError("productId", CrmMessages.Opportunity.LineProductNotSellable));
            }
            else
            {
                // Ürün kopyası satırda saklanır: katalog değişse de satır değişmez.
                entity.ProductCode = product.Code;
                if (entity.Name.Length == 0 || (productChanged && !values.ContainsKey("name")))
                {
                    entity.Name = product.Name;
                }

                if (productChanged && entity.UnitId is null)
                {
                    entity.UnitId = product.BaseUnitId;
                }
            }
        }
        else if (entity.Name.Length == 0)
        {
            errors.Add(new RecordFieldError("name", CrmMessages.Opportunity.LineNameRequired));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        if (entity.UnitId is { } unitId && (isNew || unitChanged || productChanged || string.IsNullOrEmpty(entity.UnitName)))
        {
            entity.UnitName = await Context.Data.Set<MeasureUnit>().AsNoTracking().Where(u => u.Id == unitId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken);
        }

        // Tutar izni olmayan fiyat ve indirim gönderemez (alanlar gizli): yeni satırda indirim yoktur. Katalog fiyatı ve hacim indirimi her
        // kullanıcı için sunucuda çözülür.
        if (!canAmounts && isNew)
        {
            entity.DiscountKind = OpportunityLineMath.None;
            entity.DiscountValue = 0m;
        }

        if (entity.ProductId is null)
        {
            // Ürünsüz (serbest) satırın katalog fiyatı ve hacim indirimi yoktur.
            entity.PriceOverridden = null;
            ClearVolumeDiscount(entity);
        }
        else
        {
            await PriceAsync(entity, parent, original, values["unitPrice"] is not null ? entity.UnitPrice : null, canAmounts, cancellationToken);
        }

        if (entity.DiscountKind == OpportunityLineMath.None)
        {
            entity.DiscountValue = 0m;
        }

        var (total, errorField, error) = OpportunityLineMath.Calculate(
            entity.Quantity, entity.UnitPrice, entity.DiscountKind, entity.DiscountValue, entity.VolumeDiscount);
        if (errorField is not null)
        {
            throw new RecordValidationException([new RecordFieldError(errorField, error!)]);
        }

        entity.LineTotal = total;

        if (isNew && entity.Position == 0)
        {
            int? last = await Context.Data.Set<OpportunityLine>().Where(l => l.OpportunityId == parent.Id).Select(l => (int?)l.Position).MaxAsync(cancellationToken);
            entity.Position = (last ?? 0) + 1;
        }

        await OpportunityLineTotals.RecalculateAsync(Context.Data, parent, entity, null, cancellationToken);
    }

    protected override async Task BeforeDeleteAsync(OpportunityLine entity, CancellationToken cancellationToken)
    {
        var parent = await LoadParentAsync(entity.OpportunityId, cancellationToken);
        if (OpportunityStatus.IsClosed(parent.Status))
        {
            throw new RecordConflictException(CrmMessages.Opportunity.LinesLocked);
        }

        await OpportunityLineTotals.RecalculateAsync(Context.Data, parent, null, entity.Id, cancellationToken);
    }

    // Üst fırsat izlenen kayıt olarak yüklenir: tutar aynı işlemde yazılır. Görünürlük ve kapsam yazma yolunda ayrıca denetlenmiştir.
    private async Task<Opportunity> LoadParentAsync(Guid opportunityId, CancellationToken cancellationToken)
    {
        if (opportunity?.Id == opportunityId)
        {
            return opportunity;
        }

        await OpportunityLinks.RequireEditableAsync(Context, opportunityId, cancellationToken);
        opportunity = await Context.Data.Set<Opportunity>().SingleOrDefaultAsync(o => o.Id == opportunityId, cancellationToken)
            ?? throw new RecordValidationException([new RecordFieldError("opportunityId", CrmMessages.Opportunity.NotFound)]);
        return opportunity;
    }

    // Fiyat ve hacim indirimi teklif satırıyla aynı kuraldan geçer (LinePricing); elle fiyat yetkisi tutar iznidir.
    private async Task PriceAsync(
        OpportunityLine entity, Opportunity parent, StoredLine? original, decimal? suppliedPrice, bool canAmounts, CancellationToken cancellationToken)
    {
        decimal quantity = entity.Quantity <= 0m ? 1m : entity.Quantity;
        PriceCalculationLine? line = await CalculatePriceAsync(entity.ProductId!.Value, quantity, entity.UnitId, parent, cancellationToken);
        LinePriceInput input = new(
            IsNew: original is null,
            ProductChanged: original is not null && original.ProductId != entity.ProductId,
            UnitChanged: original is not null && original.UnitId != entity.UnitId,
            QuantityChanged: original is not null && original.Quantity != entity.Quantity,
            PackageRoleChanged: false,
            SuppliedPrice: suppliedPrice,
            StoredPrice: original?.UnitPrice,
            StoredOverridden: original?.PriceOverridden,
            CatalogPrice: line is null ? null : LinePricing.UnitPriceOf(line.ListTotal, quantity),
            PreviousCatalogPrice: null,
            CanManual: canAmounts)
        {
            RepricesInsteadOfDenying = true,
        };

        // Fiyat listesi yoksa ya da fiyat çözülemiyorsa: yeni satırda ya da ürün değişiminde 0, aksi halde saklı fiyat korunur.
        if (line is null && !input.Explicit)
        {
            if (input.IsNew || input.ProductChanged)
            {
                entity.UnitPrice = suppliedPrice is null ? 0m : original?.UnitPrice ?? 0m;
                entity.PriceOverridden = suppliedPrice is not null;
                ClearVolumeDiscount(entity);
            }
            else
            {
                entity.UnitPrice = original!.UnitPrice;
                entity.PriceOverridden = original.PriceOverridden;
                if (input.PriceRelevant)
                {
                    ClearVolumeDiscount(entity);
                }
            }

            return;
        }

        // Bu alandan önceki satır: fiyatın elle mi verildiği eski miktar ve birimin güncel katalog fiyatıyla anlaşılır.
        if (original is not null && LinePricing.NeedsPreviousCatalogPrice(input))
        {
            PriceCalculationLine? previous = await CalculatePriceAsync(
                entity.ProductId!.Value, original.Quantity, original.UnitId, parent, cancellationToken);
            input = input with
            {
                PreviousCatalogPrice = previous is null ? null : LinePricing.UnitPriceOf(previous.ListTotal, original.Quantity),
            };
        }

        LinePriceDecision decision = LinePricing.Decide(input);
        if (decision.Denied)
        {
            throw new RecordValidationException([new RecordFieldError("unitPrice", CrmMessages.Quote.ManualPriceDenied)]);
        }

        entity.UnitPrice = decision.UnitPrice;
        entity.PriceOverridden = decision.Overridden;
        if (decision.Discount == LineVolumeAction.Clear)
        {
            ClearVolumeDiscount(entity);
        }
        else if (decision.Discount == LineVolumeAction.Apply && line is not null)
        {
            entity.VolumeDiscountListId = line.VolumeDiscountListId;
            entity.VolumeDiscountListName = line.VolumeDiscountListName;
            entity.VolumeDiscountPercent = line.VolumeDiscountPercent;
            entity.VolumeDiscountUnitAmount = line.VolumeDiscountAmount;
            entity.VolumeDiscount = line.VolumeDiscountListId is null ? 0m : line.ListTotal - line.DiscountedTotal;
        }
    }

    // Katalog hesabı fırsatın fiyat listesinden yapılır (para birimi fırsatınki); liste ya da fiyat yoksa null.
    private async Task<PriceCalculationLine?> CalculatePriceAsync(
        Guid productId, decimal quantity, Guid? unitId, Opportunity parent, CancellationToken cancellationToken)
    {
        if (parent.PriceListId is not { } priceListId)
        {
            return null;
        }

        PriceCalculationOutcome result = await calculator.CalculateAsync(
            new PriceCalculationRequest(productId, quantity, parent.Currency, unitId, null, priceListId, parent.CompanyId), cancellationToken);
        return result.Line;
    }

    private static void ClearVolumeDiscount(OpportunityLine entity)
    {
        entity.VolumeDiscountListId = null;
        entity.VolumeDiscountListName = null;
        entity.VolumeDiscountPercent = 0m;
        entity.VolumeDiscountUnitAmount = 0m;
        entity.VolumeDiscount = 0m;
    }

    private sealed record StoredLine(Guid? ProductId, Guid? UnitId, decimal Quantity, decimal UnitPrice, bool? PriceOverridden);
}
