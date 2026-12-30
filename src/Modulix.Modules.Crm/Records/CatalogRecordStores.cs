using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Ürün kategorisi (ADR-0018). Üst kategori seçilirse alt kategoridir; döngü ve kullanılan kategorinin silinmesi reddedilir.</summary>
internal sealed class ProductCategoryRecordStore(CrmStoreContext context) : CrmRecordStore<ProductCategory>(context)
{
    private const int MaxDepth = 50;

    public override string EntityKey => CrmModule.Entities.ProductCategory;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<ProductCategory>> Fields { get; } =
    [
        Field.Text<ProductCategory>("name", ProductCategory.NameMaxLength, c => c.Name, (c, v) => c.Name = v!, required: true),
        Field.Reference<ProductCategory, ProductCategory>("parentId", "Üst aile bulunamadı.", c => c.ParentId, (c, v) => c.ParentId = v),
        Field.Flag<ProductCategory>("isActive", c => c.IsActive, (c, v) => c.IsActive = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ProductCategory>> Filters { get; } =
        new Dictionary<string, RecordFilter<ProductCategory>>
        {
            ["parentId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(c => c.ParentId == id) : null,
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(c => c.IsActive == active) : null,
        };

    protected override IOrderedQueryable<ProductCategory> Order(IQueryable<ProductCategory> source) => source.OrderBy(c => c.Name);

    protected override IQueryable<ProductCategory> Search(IQueryable<ProductCategory> source, string term) =>
        source.Where(c => c.Name.Contains(term));

    protected override async Task AppliedAsync(ProductCategory entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Döngü: üst zincirde kategorinin kendisi olamaz.
        Guid? current = entity.ParentId;
        for (int depth = 0; current is { } id; depth++)
        {
            if (id == entity.Id || depth > MaxDepth)
            {
                throw new RecordValidationException([new RecordFieldError("parentId", CrmMessages.Pricing.CategoryCycle)]);
            }

            current = await Context.Data.Set<ProductCategory>().AsNoTracking().Where(c => c.Id == id).Select(c => c.ParentId).SingleOrDefaultAsync(cancellationToken);
        }

        // Ürün ailesi özellikleri: taşınan alt ağacın anahtarları yeni üst zincirle çakışamaz, geçersiz kılmaları sahipsiz kalamaz.
        Guid? storedParentId = await Context.Data.Set<ProductCategory>().AsNoTracking().Where(c => c.Id == entity.Id)
            .Select(c => c.ParentId).SingleOrDefaultAsync(cancellationToken);
        if (storedParentId != entity.ParentId && await Context.Data.Set<ProductFamilyProperty>().AnyAsync(cancellationToken))
        {
            List<FamilyNode> nodes = await FamilyLoader.LoadNodesAsync(Context.Data, cancellationToken);
            List<FamilyPropertyRow> properties = await FamilyLoader.LoadPropertiesAsync(Context.Data, cancellationToken);
            IReadOnlyList<string> conflicts = FamilyPropertyResolver.FindMoveConflicts(entity.Id, entity.ParentId, nodes, properties);
            if (conflicts.Count > 0)
            {
                throw new RecordValidationException([new RecordFieldError("parentId", CrmMessages.Pricing.FamilyMoveConflict(string.Join(", ", conflicts)))]);
            }

            IReadOnlyList<string> orphaned = FamilyPropertyResolver.FindOrphanedOverrides(
                entity.Id, entity.ParentId, nodes, properties, await FamilyLoader.LoadOverridesAsync(Context.Data, cancellationToken));
            if (orphaned.Count > 0)
            {
                throw new RecordValidationException([new RecordFieldError("parentId", CrmMessages.Pricing.FamilyMoveOrphansOverrides(string.Join(", ", orphaned)))]);
            }
        }
    }

    protected override async Task BeforeDeleteAsync(ProductCategory entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<ProductCategory>().AnyAsync(c => c.ParentId == entity.Id, cancellationToken)
            || await Context.Data.Set<Product>().AnyAsync(p => p.CategoryId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.CategoryInUse);
        }

        if (await Context.Data.Set<ProductFamilyProperty>().AnyAsync(p => p.FamilyId == entity.Id, cancellationToken)
            || await Context.Data.Set<ProductFamilyPropertyOverride>().AnyAsync(o => o.FamilyId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.FamilyHasProperties);
        }
    }
}

/// <summary>
/// Birim grubu (Dynamics "Unit Group"). Grup ve temel birimi tek istekte oluşturulur (<c>baseUnitCode</c>, <c>baseUnitName</c> yalnız oluştururken
/// verilir); temel birim ayrı bir audit satırı almaz, grubun kaydıyla aynı işlemde yazılır. Anahtar (<c>key</c>) addan sunucuda üretilir ve değişmez.
/// Birimi olan grup silinemez, pasifleştirilir; yalnız tek birimi temel birimse ve ürün kullanmıyorsa silinir (temel birim de gider).
/// </summary>
internal sealed class UnitGroupRecordStore(CrmStoreContext context) : CrmRecordStore<UnitGroup>(context)
{
    // Oluşturmada AppliedAsync'te okunan temel birim; CreatedAsync grup kaydından hemen önce birimi aynı işleme ekler.
    private readonly Dictionary<Guid, (string Code, string Name)> pendingBases = [];

    public override string EntityKey => CrmModule.Entities.UnitGroup;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<UnitGroup>> Fields { get; } =
    [
        Field.Text<UnitGroup>("name", UnitGroup.NameMaxLength, g => g.Name, (g, v) => g.Name = v!, required: true),
        Field.ReadOnly<UnitGroup>("key", g => g.Key),
        Field.Flag<UnitGroup>("isActive", g => g.IsActive, (g, v) => g.IsActive = v),
        CatalogFields.ReadOnlyCount<UnitGroup>("unitCount", g => g.Units.Count),
        CatalogFields.ReadOnlyFlag<UnitGroup>("hasBase", g => g.Units.Any(u => u.IsBase)),
        CatalogFields.CreateOnlyText<UnitGroup>("baseUnitCode", MeasureUnit.CodeMaxLength, g => g.Units.FirstOrDefault(u => u.IsBase)?.Code),
        CatalogFields.CreateOnlyText<UnitGroup>("baseUnitName", MeasureUnit.NameMaxLength, g => g.Units.FirstOrDefault(u => u.IsBase)?.Name),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<UnitGroup>> Filters { get; } =
        new Dictionary<string, RecordFilter<UnitGroup>>
        {
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(g => g.IsActive == active) : null,
        };

    protected override IQueryable<UnitGroup> Load(IQueryable<UnitGroup> source) => source.Include(g => g.Units);

    protected override IOrderedQueryable<UnitGroup> Order(IQueryable<UnitGroup> source) => source.OrderBy(g => g.Name);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = ["name", "-name", "key", "-key"];

    protected override IOrderedQueryable<UnitGroup> Order(IQueryable<UnitGroup> source, string? sort) => sort switch
    {
        "name" => source.OrderBy(g => g.Name),
        "-name" => source.OrderByDescending(g => g.Name),
        "key" => source.OrderBy(g => g.Key).ThenBy(g => g.Name),
        "-key" => source.OrderByDescending(g => g.Key).ThenBy(g => g.Name),
        _ => Order(source),
    };

    protected override IQueryable<UnitGroup> Search(IQueryable<UnitGroup> source, string term) =>
        source.Where(g => g.Name.Contains(term) || g.Key.Contains(term));

    protected override async Task AppliedAsync(UnitGroup entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        entity.Name = entity.Name.Trim();
        if (await Context.Data.Set<UnitGroup>().AnyAsync(g => g.Id != entity.Id && g.Name == entity.Name, cancellationToken))
        {
            errors.Add(new RecordFieldError("name", CrmMessages.Pricing.UnitGroupNameTaken));
        }

        bool isNew = !await Context.Data.Set<UnitGroup>().AsNoTracking().AnyAsync(g => g.Id == entity.Id, cancellationToken);
        if (isNew)
        {
            string code = Text(values, "baseUnitCode");
            string name = Text(values, "baseUnitName");
            if (code.Length == 0)
            {
                errors.Add(new RecordFieldError("baseUnitCode", ServerMessages.Validation.Required));
            }
            else if (await Context.Data.Set<MeasureUnit>().AnyAsync(u => u.Code == code, cancellationToken))
            {
                errors.Add(new RecordFieldError("baseUnitCode", CrmMessages.Pricing.UnitCodeTaken));
            }

            if (name.Length == 0)
            {
                errors.Add(new RecordFieldError("baseUnitName", ServerMessages.Validation.Required));
            }

            if (errors.Count == 0)
            {
                pendingBases[entity.Id] = (code, name);
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task CreatedAsync(UnitGroup entity, CancellationToken cancellationToken)
    {
        var taken = (await Context.Data.Set<UnitGroup>().AsNoTracking().Select(g => g.Key).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        entity.Key = UnitGroupRules.UniqueKey(UnitGroupRules.Slug(entity.Name), taken);

        if (pendingBases.Remove(entity.Id, out var baseUnit))
        {
            // Temel birim: miktar 1, katsayı 1, üst birimi yok. Grubun Units koleksiyonuna eklenir; grupla birlikte aynı işlemde yazılır.
            var unit = new MeasureUnit
            {
                Code = baseUnit.Code,
                Name = baseUnit.Name,
                GroupKey = entity.Key,
                UnitGroupId = entity.Id,
                Quantity = 1m,
                FactorToBase = 1m,
                IsBase = true,
            };
            entity.Units.Add(unit);
        }
    }

    protected override async Task BeforeDeleteAsync(UnitGroup entity, CancellationToken cancellationToken)
    {
        var units = await Context.Data.Set<MeasureUnit>().Where(u => u.UnitGroupId == entity.Id).ToListAsync(cancellationToken);
        if (units.Count > 1 || units.Any(u => !u.IsBase))
        {
            throw new RecordConflictException(CrmMessages.Pricing.UnitGroupHasUnits);
        }

        if (units.Count == 1)
        {
            if (await Context.Data.Set<Product>().AnyAsync(p => p.BaseUnitId == units[0].Id, cancellationToken))
            {
                throw new RecordConflictException(CrmMessages.Pricing.UnitGroupInUse);
            }

            Context.Data.Set<MeasureUnit>().Remove(units[0]);
        }
    }

    private static string Text(JsonObject values, string name) =>
        values.TryGetPropertyValue(name, out JsonNode? node) && node is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty;
}

/// <summary>
/// Ölçü birimi. Birim bir birim grubuna aittir; temel birim (grup başına bir tane) miktar 1'dir, diğer birim aynı gruptaki bir birimin katıdır
/// (<c>parentUnitId</c>, <c>quantity</c>) ve temel birime katsayı (<c>factorToBase</c>) sunucuda üst birimin katsayısı × miktar olarak hesaplanır.
/// Eski API uyumu: <c>unitGroupId</c> verilmezse grup <c>groupKey</c>'den bulunur (altı sabit anahtar için yoksa açılır); katsayısı verilen birim
/// temel birimin katı olur, temel birimi olmayan grupta katsayısı 1 olan birim temel birim olur. Ürün tarafından kullanılan birimin (ya da altındaki
/// zincirin) üst birimi, miktarı ve katsayısı değiştirilemez; üst birim olarak kullanılan, temel ve ürünün kullandığı birim silinemez.
/// </summary>
internal sealed class MeasureUnitRecordStore(CrmStoreContext context) : CrmRecordStore<MeasureUnit>(context)
{
    private sealed record StoredUnit(Guid? UnitGroupId, string GroupKey, Guid? ParentUnitId, decimal Quantity, decimal FactorToBase, bool IsBase);

    private sealed record GroupNode(Guid Id, Guid? ParentUnitId, decimal FactorToBase, bool IsBase);

    public override string EntityKey => CrmModule.Entities.MeasureUnit;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<MeasureUnit>> Fields { get; } =
    [
        Field.Text<MeasureUnit>("code", MeasureUnit.CodeMaxLength, u => u.Code, (u, v) => u.Code = v!, required: true),
        Field.Text<MeasureUnit>("name", MeasureUnit.NameMaxLength, u => u.Name, (u, v) => u.Name = v!, required: true),
        Field.Text<MeasureUnit>("groupKey", UnitGroup.KeyMaxLength, u => u.GroupKey, (u, v) => { if (v is not null) { u.GroupKey = v; } }),
        Field.Decimal<MeasureUnit>("factorToBase", u => u.FactorToBase, (u, v) => { if (v is { } f) { u.FactorToBase = f; } }),
        Field.Reference<MeasureUnit, UnitGroup>("unitGroupId", CrmMessages.Pricing.UnitGroupNotFound, u => u.UnitGroupId, (u, v) => u.UnitGroupId = v),
        Field.Reference<MeasureUnit, MeasureUnit>("parentUnitId", CrmMessages.Pricing.UnitParentOtherGroup, u => u.ParentUnitId, (u, v) => u.ParentUnitId = v),
        Field.Decimal<MeasureUnit>("quantity", u => u.Quantity, (u, v) => { if (v is { } q) { u.Quantity = q; } }),
        CatalogFields.ReadOnlyFlag<MeasureUnit>("isBase", u => u.IsBase),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<MeasureUnit>> Filters { get; } =
        new Dictionary<string, RecordFilter<MeasureUnit>>
        {
            ["groupKey"] = (q, v, _) => v.Length is > 0 and <= UnitGroup.KeyMaxLength ? q.Where(u => u.GroupKey == v) : null,
            ["unitGroupId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(u => u.UnitGroupId == id) : null,
        };

    protected override IOrderedQueryable<MeasureUnit> Order(IQueryable<MeasureUnit> source) => source.OrderBy(u => u.GroupKey).ThenBy(u => u.Code);

    // Liste başlıklarına göre sıralama (sort=code, sort=-name ...); eşitlikte koda göre.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        ["code", "-code", "name", "-name", "groupKey", "-groupKey", "factorToBase", "-factorToBase", "quantity", "-quantity"];

    protected override IOrderedQueryable<MeasureUnit> Order(IQueryable<MeasureUnit> source, string? sort) => sort switch
    {
        "code" => source.OrderBy(u => u.Code),
        "-code" => source.OrderByDescending(u => u.Code),
        "name" => source.OrderBy(u => u.Name).ThenBy(u => u.Code),
        "-name" => source.OrderByDescending(u => u.Name).ThenBy(u => u.Code),
        "groupKey" => source.OrderBy(u => u.GroupKey).ThenBy(u => u.Code),
        "-groupKey" => source.OrderByDescending(u => u.GroupKey).ThenBy(u => u.Code),
        "factorToBase" => source.OrderBy(u => u.FactorToBase).ThenBy(u => u.Code),
        "-factorToBase" => source.OrderByDescending(u => u.FactorToBase).ThenBy(u => u.Code),
        "quantity" => source.OrderBy(u => u.Quantity).ThenBy(u => u.Code),
        "-quantity" => source.OrderByDescending(u => u.Quantity).ThenBy(u => u.Code),
        _ => Order(source),
    };

    protected override IQueryable<MeasureUnit> Search(IQueryable<MeasureUnit> source, string term) =>
        source.Where(u => u.Code.Contains(term) || u.Name.Contains(term));

    protected override async Task AppliedAsync(MeasureUnit entity, JsonObject values, CancellationToken cancellationToken)
    {
        var data = Context.Data;
        var errors = new List<RecordFieldError>();
        entity.Code = entity.Code.Trim();
        if (await data.Set<MeasureUnit>().AnyAsync(u => u.Id != entity.Id && u.Code == entity.Code, cancellationToken))
        {
            errors.Add(new RecordFieldError("code", CrmMessages.Pricing.UnitCodeTaken));
        }

        var stored = await data.Set<MeasureUnit>().AsNoTracking().Where(u => u.Id == entity.Id)
            .Select(u => new StoredUnit(u.UnitGroupId, u.GroupKey, u.ParentUnitId, u.Quantity, u.FactorToBase, u.IsBase))
            .SingleOrDefaultAsync(cancellationToken);

        // İstekte verilen (boş olmayan) alanlar; tipli istek her alanı gönderdiği için null "verilmedi" demektir.
        Guid? requestedGroupId = Given(values, "unitGroupId") ? entity.UnitGroupId : null;
        Guid? requestedParent = Given(values, "parentUnitId") ? entity.ParentUnitId : null;
        string? requestedGroupKey = Given(values, "groupKey") ? entity.GroupKey : null;
        bool factorGiven = Given(values, "factorToBase");
        bool quantityGiven = Given(values, "quantity");

        // 1) Grup.
        UnitGroup? group = null;
        if (stored?.UnitGroupId is { } storedGroupId)
        {
            if (requestedGroupId is { } moved && moved != storedGroupId)
            {
                errors.Add(new RecordFieldError("unitGroupId", CrmMessages.Pricing.UnitGroupLocked));
            }
            else if (requestedGroupId is null && requestedGroupKey is not null && requestedGroupKey != stored.GroupKey)
            {
                errors.Add(new RecordFieldError("groupKey", CrmMessages.Pricing.UnitGroupLocked));
            }

            group = await data.Set<UnitGroup>().AsNoTracking().SingleAsync(g => g.Id == storedGroupId, cancellationToken);
        }
        else if (requestedGroupId is { } groupId)
        {
            group = await data.Set<UnitGroup>().AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        }
        else
        {
            string key = requestedGroupKey ?? stored?.GroupKey ?? entity.GroupKey;
            group = await data.Set<UnitGroup>().SingleOrDefaultAsync(g => g.Key == key, cancellationToken);
            if (group is null && UnitGroupRules.LegacyGroupNames.TryGetValue(key, out string? legacyName))
            {
                // Eski API yolu: altı sabit anahtardan biri için grup henüz yoksa açılır (ad doluysa anahtar eklenir).
                string name = await data.Set<UnitGroup>().AnyAsync(g => g.Name == legacyName, cancellationToken) ? $"{legacyName} ({key})" : legacyName;
                group = new UnitGroup { Key = key, Name = name };
                data.Set<UnitGroup>().Add(group);
            }
        }

        if (group is null)
        {
            errors.Add(new RecordFieldError(requestedGroupId is null ? "groupKey" : "unitGroupId", CrmMessages.Pricing.UnitGroupNotFound));
        }
        else if (stored is null && !group.IsActive)
        {
            // Pasif grup kullanıma kapalıdır: mevcut birimleri kalır, yeni birim eklenmez.
            errors.Add(new RecordFieldError(requestedGroupId is null ? "groupKey" : "unitGroupId", CrmMessages.Pricing.UnitGroupInactive));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        entity.UnitGroupId = group!.Id;
        entity.GroupKey = group.Key;
        bool newStyle = requestedGroupId is not null;

        // 2) Grubun öteki birimleri (kendisi hariç); eski sürümün grup bağlamadan yazdığı satırlar da anahtarla dahil edilir.
        Guid gid = group.Id;
        string gkey = group.Key;
        var nodes = await data.Set<MeasureUnit>().AsNoTracking()
            .Where(u => u.Id != entity.Id && (u.UnitGroupId == gid || (u.UnitGroupId == null && u.GroupKey == gkey)))
            .Select(u => new GroupNode(u.Id, u.ParentUnitId, u.FactorToBase, u.IsBase))
            .ToListAsync(cancellationToken);
        var parents = nodes.ToDictionary(n => n.Id, n => n.ParentUnitId);
        var factors = nodes.ToDictionary(n => n.Id, n => n.FactorToBase);
        GroupNode? baseNode = nodes.FirstOrDefault(n => n.IsBase);

        // 3) Üst birim, miktar, katsayı ve temel birim bilgisi.
        Guid? parent;
        decimal quantity;
        decimal factor;
        bool isBase;
        if (stored is { IsBase: true })
        {
            if (requestedParent is not null || (quantityGiven && entity.Quantity != 1m) || (factorGiven && entity.FactorToBase != 1m))
            {
                errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitBaseFixed));
            }

            (parent, quantity, factor, isBase) = (null, 1m, 1m, true);
        }
        else if (requestedParent is { } parentId)
        {
            (parent, quantity, isBase) = (parentId, entity.Quantity, false);
            factor = 0m;
            if (parentId == entity.Id || UnitGroupRules.WouldCycle(entity.Id, parentId, parents))
            {
                errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitParentCycle));
            }
            else if (!factors.TryGetValue(parentId, out decimal parentFactor))
            {
                errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitParentOtherGroup));
            }
            else if (UnitGroupRules.Depth(parentId, parents) + 1 + UnitGroupRules.SubtreeHeight(entity.Id, parents) > UnitGroupRules.MaxDepth)
            {
                errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitChainTooDeep));
            }
            else if (UnitGroupRules.ComputeFactor(parentFactor, quantity) is { } computed)
            {
                factor = computed;
            }
            else
            {
                errors.Add(new RecordFieldError("quantity", CrmMessages.Pricing.UnitFactorRange));
            }
        }
        else if (stored?.ParentUnitId is { } storedParent && factors.TryGetValue(storedParent, out decimal storedParentFactor))
        {
            // Üst birim verilmedi. Yeni biçim istemci her zaman verir; eski istemci katsayıyı değiştirir (miktar = katsayı / üst katsayı).
            parent = storedParent;
            isBase = false;
            quantity = stored.Quantity;
            factor = stored.FactorToBase;
            if (newStyle)
            {
                errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitParentRequired));
            }
            else if (factorGiven && entity.FactorToBase != stored.FactorToBase)
            {
                factor = entity.FactorToBase;
                quantity = factor / storedParentFactor;
                if (UnitGroupRules.ComputeFactor(storedParentFactor, quantity) != factor)
                {
                    errors.Add(new RecordFieldError("factorToBase", CrmMessages.Pricing.UnitFactorRange));
                }
            }
            else if (quantityGiven && !factorGiven && entity.Quantity != stored.Quantity)
            {
                quantity = entity.Quantity;
                if (UnitGroupRules.ComputeFactor(storedParentFactor, quantity) is { } computed)
                {
                    factor = computed;
                }
                else
                {
                    errors.Add(new RecordFieldError("quantity", CrmMessages.Pricing.UnitFactorRange));
                }
            }
        }
        else
        {
            // Üst birimsiz: yeni birim ya da temelsiz eski gruptaki (üstsüz) birim.
            factor = entity.FactorToBase;
            quantity = 1m;
            parent = null;
            isBase = false;
            if (stored is null)
            {
                if (baseNode is not null)
                {
                    if (newStyle)
                    {
                        errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitParentRequired));
                    }
                    else
                    {
                        // Eski API yolu: katsayısı olan birim temel birimin katıdır (temel birimin katsayısı 1'dir).
                        (parent, quantity) = (baseNode.Id, factor);
                    }
                }
                else if (factor == 1m)
                {
                    isBase = true;
                }
            }
            else if (newStyle && baseNode is not null && stored.ParentUnitId is null)
            {
                // Temelsiz eski grup sonradan temel birim kazandı: bu birim üst birim seçmeden kaydedilemez.
                errors.Add(new RecordFieldError("parentUnitId", CrmMessages.Pricing.UnitParentRequired));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // 4) Kullanılan birimin (ve zincirinin) üst/miktar/katsayısı kilitli; değişen katsayı alt birimlere yansır.
        if (stored is not null && (stored.ParentUnitId != parent || stored.Quantity != quantity || stored.FactorToBase != factor))
        {
            bool factorChanged = stored.FactorToBase != factor;
            IReadOnlyList<Guid> affected = factorChanged ? UnitGroupRules.Descendants(entity.Id, parents) : [entity.Id];
            if (await data.Set<Product>().AnyAsync(p => affected.Contains(p.BaseUnitId), cancellationToken)
                || await data.Set<PriceListItem>().AnyAsync(i => i.UnitId != null && affected.Contains(i.UnitId.Value), cancellationToken))
            {
                throw new RecordValidationException([new RecordFieldError("factorToBase", CrmMessages.Pricing.UnitInUseLocked)]);
            }

            if (affected.Count > 1)
            {
                var children = await data.Set<MeasureUnit>().Where(u => affected.Contains(u.Id) && u.Id != entity.Id).ToDictionaryAsync(u => u.Id, cancellationToken);
                var computedFactors = new Dictionary<Guid, decimal> { [entity.Id] = factor };
                foreach (Guid childId in affected.Skip(1))
                {
                    MeasureUnit child = children[childId];
                    if (child.ParentUnitId is not { } childParent
                        || UnitGroupRules.ComputeFactor(computedFactors[childParent], child.Quantity) is not { } childFactor)
                    {
                        throw new RecordValidationException([new RecordFieldError("quantity", CrmMessages.Pricing.UnitFactorRange)]);
                    }

                    computedFactors[childId] = childFactor;
                    if (child.FactorToBase != childFactor)
                    {
                        child.FactorToBase = childFactor;
                        child.Touch();
                    }
                }
            }
        }

        // 5) Temelsiz eski grup yeni bir temel birim kazanınca üstsüz birimler onun katı olur (geçiş betiğinin d adımıyla aynı).
        if (isBase && stored is null)
        {
            var orphans = await data.Set<MeasureUnit>()
                .Where(u => !u.IsBase && u.ParentUnitId == null && (u.UnitGroupId == gid || (u.UnitGroupId == null && u.GroupKey == gkey)))
                .ToListAsync(cancellationToken);
            foreach (MeasureUnit orphan in orphans)
            {
                orphan.ParentUnitId = entity.Id;
                orphan.Quantity = orphan.FactorToBase;
                orphan.Touch();
            }
        }

        entity.ParentUnitId = parent;
        entity.Quantity = quantity;
        entity.FactorToBase = factor;
        entity.IsBase = isBase;
        if (factor <= 0)
        {
            throw new RecordValidationException([new RecordFieldError("factorToBase", CrmMessages.Pricing.UnitFactorPositive)]);
        }
    }

    protected override async Task BeforeDeleteAsync(MeasureUnit entity, CancellationToken cancellationToken)
    {
        if (await Context.Data.Set<Product>().AnyAsync(p => p.BaseUnitId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.UnitInUse);
        }

        if (await Context.Data.Set<PriceListItem>().AnyAsync(i => i.UnitId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.UnitInPriceItem);
        }

        if (entity.IsBase)
        {
            throw new RecordConflictException(CrmMessages.Pricing.UnitBaseDelete);
        }

        if (await Context.Data.Set<MeasureUnit>().AnyAsync(u => u.ParentUnitId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.UnitHasChildren);
        }
    }

    private static bool Given(JsonObject values, string name) =>
        values.TryGetPropertyValue(name, out JsonNode? node) && node is not null
        && !(node.GetValueKind() == System.Text.Json.JsonValueKind.String && string.IsNullOrWhiteSpace(node.GetValue<string>()));
}

/// <summary>Katalog kayıt depolarının ortak alan türleri (salt okunur sayı/bayrak, yalnız oluştururken verilen metin).</summary>
internal static class CatalogFields
{
    /// <summary>Hesaplanan sayı: okunur, yazılamaz (gönderilen değer yok sayılır).</summary>
    public static RecordField<T> ReadOnlyCount<T>(string name, Func<T, int> get) =>
        new(name, required: false, nullable: true, _ => ParsedValue.Of(null), e => JsonValue.Create(get(e)), (_, _) => { }) { CreateOnly = true };

    /// <summary>Hesaplanan bayrak: okunur, yazılamaz (gönderilen değer yok sayılır).</summary>
    public static RecordField<T> ReadOnlyFlag<T>(string name, Func<T, bool> get) =>
        new(name, required: false, nullable: true, _ => ParsedValue.Of(null), e => JsonValue.Create(get(e)), (_, _) => { }) { CreateOnly = true };

    /// <summary>Yalnızca oluştururken verilen metin (depo <c>AppliedAsync</c>'te okur); sonradan farklı değer verilirse reddedilir.</summary>
    public static RecordField<T> CreateOnlyText<T>(string name, int maxLength, Func<T, string?> get) =>
        new(name, required: false, nullable: true, node =>
            {
                if (node.GetValueKind() != System.Text.Json.JsonValueKind.String)
                {
                    return ParsedValue.Fail(ServerMessages.Validation.Text);
                }

                string text = node.GetValue<string>().Trim();
                return text.Length > maxLength ? ParsedValue.Fail(ServerMessages.Validation.MaxLength(maxLength)) : ParsedValue.Of(text);
            },
            e => get(e), (_, _) => { })
        {
            CreateOnly = true,
        };
}

/// <summary>Ürün/hizmet kartı (ADR-0018). Maliyet hassas alandır; kullanılmış (taslak dışı) ürün silinmez, pasifleştirilir.</summary>
internal sealed class ProductRecordStore(CrmStoreContext context) : CrmRecordStore<Product>(context)
{
    public override string EntityKey => CrmModule.Entities.Product;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<Product>> Fields { get; } =
    [
        Field.Text<Product>("code", Product.CodeMaxLength, p => p.Code, (p, v) => p.Code = v!, required: true),
        Field.Text<Product>("name", Product.NameMaxLength, p => p.Name, (p, v) => p.Name = v!, required: true),
        Field.Text<Product>("description", Product.TextMaxLength, p => p.Description, (p, v) => p.Description = v),
        Field.Choice<Product>("kind", CatalogRules.Kinds, p => p.Kind, (p, v) => p.Kind = v),
        Field.Choice<Product>("status", CatalogRules.Statuses, p => p.Status, (p, v) => p.Status = v),
        Field.Reference<Product, ProductCategory>("categoryId", "Ürün ailesi bulunamadı.", p => p.CategoryId, (p, v) => p.CategoryId = v),
        Field.ReadOnly<Product>("categoryName", p => p.Category?.Name),
        Field.Reference<Product, MeasureUnit>("baseUnitId", "Birim bulunamadı.", p => p.BaseUnitId == Guid.Empty ? null : p.BaseUnitId,
            (p, v) => p.BaseUnitId = v ?? Guid.Empty, required: true),
        Field.ReadOnly<Product>("baseUnitCode", p => p.BaseUnit?.Code),
        Field.Text<Product>("externalCode", Product.ShortMaxLength, p => p.ExternalCode, (p, v) => p.ExternalCode = v),
        Field.Text<Product>("barcode", Product.ShortMaxLength, p => p.Barcode, (p, v) => p.Barcode = v),
        Field.Text<Product>("brand", Product.ShortMaxLength, p => p.Brand, (p, v) => p.Brand = v),
        Field.Text<Product>("model", Product.ShortMaxLength, p => p.Model, (p, v) => p.Model = v),
        Field.Text<Product>("tags", 200, p => p.Tags, (p, v) => p.Tags = v),
        Field.Date<Product>("saleStart", p => p.SaleStart, (p, v) => p.SaleStart = v),
        Field.Date<Product>("saleEnd", p => p.SaleEnd, (p, v) => p.SaleEnd = v),
        Field.Text<Product>("taxCategory", 30, p => p.TaxCategory, (p, v) => p.TaxCategory = v),
        Field.Flag<Product>("priceIncludesTax", p => p.PriceIncludesTax, (p, v) => p.PriceIncludesTax = v),
        Field.Count<Product>("quantityPrecision", p => p.QuantityPrecision, (p, v) => p.QuantityPrecision = v),
        Field.Money<Product>("cost", p => p.Cost, (p, v) => p.Cost = v),
        Field.Currency<Product>("costCurrency", p => p.CostCurrency, (p, v) => p.CostCurrency = v),
        Field.Money<Product>("listPrice", p => p.ListPrice, (p, v) => p.ListPrice = v),
        Field.OptionalCurrency<Product>("listPriceCurrency", p => p.ListPriceCurrency, (p, v) => p.ListPriceCurrency = v),
        Field.Money<Product>("standardCost", p => p.StandardCost, (p, v) => p.StandardCost = v),
        Field.Minutes<Product>("serviceDurationMinutes", 525_600, p => p.ServiceDurationMinutes, (p, v) => p.ServiceDurationMinutes = v),
        Field.OptionalChoice<Product>("deliveryMode", CatalogRules.DeliveryModes, p => p.DeliveryMode, (p, v) => p.DeliveryMode = v),
        Field.Choice<Product>("chargeType", CatalogRules.ChargeTypes, p => p.ChargeType, (p, v) => p.ChargeType = v),
        Field.OptionalChoice<Product>("recurringPeriod", CatalogRules.RecurringPeriods, p => p.RecurringPeriod, (p, v) => p.RecurringPeriod = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Product>> Filters { get; } =
        new Dictionary<string, RecordFilter<Product>>
        {
            ["status"] = (q, v, _) => CatalogRules.Statuses.Contains(v) ? q.Where(p => p.Status == v) : null,
            ["kind"] = (q, v, _) => CatalogRules.Kinds.Contains(v) ? q.Where(p => p.Kind == v) : null,
            ["categoryId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(p => p.CategoryId == id) : null,
            ["code"] = (q, v, _) => q.Where(p => p.Code == v),
            ["ids"] = (q, v, _) => FilterValue.Ids(v) is { } ids ? q.Where(p => ids.Contains(p.Id)) : null,
            ["sellableOn"] = (q, v, _) => FilterValue.Date(v) is { } day
                ? q.Where(p => p.Status == CatalogRules.StatusActive && (p.SaleStart == null || p.SaleStart <= day) && (p.SaleEnd == null || p.SaleEnd >= day))
                : null,
        };

    protected override IQueryable<Product> Load(IQueryable<Product> source) => source.Include(p => p.Category).Include(p => p.BaseUnit);

    protected override IOrderedQueryable<Product> Order(IQueryable<Product> source) => source.OrderBy(p => p.Code);

    // Liste başlıklarına göre sıralama (sort=code, sort=-name ...). Kategori adı için kategoriye (Load ile yüklenen ilişki) göre sıralanır.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "code", "-code", "name", "-name", "kind", "-kind", "status", "-status", "category", "-category", "brand", "-brand", "tags", "-tags",
    ];

    protected override IOrderedQueryable<Product> Order(IQueryable<Product> source, string? sort) => sort switch
    {
        "-code" => source.OrderByDescending(p => p.Code),
        "name" => source.OrderBy(p => p.Name).ThenBy(p => p.Code),
        "-name" => source.OrderByDescending(p => p.Name).ThenBy(p => p.Code),
        "kind" => source.OrderBy(p => p.Kind).ThenBy(p => p.Code),
        "-kind" => source.OrderByDescending(p => p.Kind).ThenBy(p => p.Code),
        "status" => source.OrderBy(p => p.Status).ThenBy(p => p.Code),
        "-status" => source.OrderByDescending(p => p.Status).ThenBy(p => p.Code),
        "category" => source.OrderBy(p => p.Category == null).ThenBy(p => p.Category!.Name).ThenBy(p => p.Code),
        "-category" => source.OrderBy(p => p.Category == null).ThenByDescending(p => p.Category!.Name).ThenBy(p => p.Code),
        "brand" => source.OrderBy(p => p.Brand == null).ThenBy(p => p.Brand).ThenBy(p => p.Code),
        "-brand" => source.OrderBy(p => p.Brand == null).ThenByDescending(p => p.Brand).ThenBy(p => p.Code),
        "tags" => source.OrderBy(p => p.Tags == null).ThenBy(p => p.Tags).ThenBy(p => p.Code),
        "-tags" => source.OrderBy(p => p.Tags == null).ThenByDescending(p => p.Tags).ThenBy(p => p.Code),
        _ => Order(source),
    };

    protected override IQueryable<Product> Search(IQueryable<Product> source, string term) =>
        source.Where(p => p.Code.Contains(term) || p.Name.Contains(term) || (p.Barcode != null && p.Barcode.Contains(term))
            || (p.ExternalCode != null && p.ExternalCode.Contains(term)) || (p.Tags != null && p.Tags.Contains(term)));

    protected override async Task AppliedAsync(Product entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        entity.Code = entity.Code.Trim();

        if (entity.SaleStart is { } start && entity.SaleEnd is { } end && end < start)
        {
            errors.Add(new RecordFieldError("saleEnd", CrmMessages.Pricing.SaleEndBeforeStart));
        }

        if (entity.QuantityPrecision is < 0 or > 4)
        {
            errors.Add(new RecordFieldError("quantityPrecision", CrmMessages.Pricing.QuantityPrecision));
        }

        if (entity.ChargeType == CatalogRules.ChargeRecurring && entity.RecurringPeriod is null)
        {
            errors.Add(new RecordFieldError("recurringPeriod", CrmMessages.Pricing.RecurringPeriodRequired));
        }
        else if (entity.ChargeType == CatalogRules.ChargeOneTime)
        {
            entity.RecurringPeriod = null;
        }

        if (entity.Kind == CatalogRules.KindProduct && entity.ServiceDurationMinutes is not null)
        {
            errors.Add(new RecordFieldError("serviceDurationMinutes", CrmMessages.Pricing.ServiceDurationServiceOnly));
        }

        if (entity.ListPrice is not null && string.IsNullOrEmpty(entity.ListPriceCurrency))
        {
            errors.Add(new RecordFieldError("listPriceCurrency", CrmMessages.Pricing.ListPriceCurrencyRequired));
        }

        if (entity.ListPrice is null)
        {
            entity.ListPriceCurrency = null;
        }

        if (await Context.Data.Set<Product>().AnyAsync(p => p.Id != entity.Id && p.Code == entity.Code, cancellationToken))
        {
            errors.Add(new RecordFieldError("code", CrmMessages.Pricing.ProductCodeTaken));
        }

        // Fiyat listesi kaleminde (kalem birimi) kullanılan ürünün temel birimi başka birim grubuna çevrilemez.
        Guid? storedBase = await Context.Data.Set<Product>().AsNoTracking().Where(p => p.Id == entity.Id).Select(p => (Guid?)p.BaseUnitId).SingleOrDefaultAsync(cancellationToken);
        if (storedBase is { } oldBase && oldBase != entity.BaseUnitId && entity.BaseUnitId != Guid.Empty
            && await Context.Data.Set<PriceListItem>().AnyAsync(i => i.ProductId == entity.Id && i.UnitId != null, cancellationToken))
        {
            var groups = await Context.Data.Set<MeasureUnit>().AsNoTracking().Where(u => u.Id == oldBase || u.Id == entity.BaseUnitId)
                .Select(u => new { u.Id, u.UnitGroupId, u.GroupKey }).ToListAsync(cancellationToken);
            var before = groups.FirstOrDefault(u => u.Id == oldBase);
            var after = groups.FirstOrDefault(u => u.Id == entity.BaseUnitId);
            if (before is not null && after is not null && (before.UnitGroupId, before.UnitGroupId is null ? before.GroupKey : null) != (after.UnitGroupId, after.UnitGroupId is null ? after.GroupKey : null))
            {
                errors.Add(new RecordFieldError("baseUnitId", CrmMessages.Pricing.ProductUnitGroupLocked));
            }
        }

        // Yaşam döngüsü: kayıttaki (veritabanındaki) durumdan yeni duruma geçiş izinli olmalı.
        string? stored = await Context.Data.Set<Product>().AsNoTracking().Where(p => p.Id == entity.Id).Select(p => p.Status).SingleOrDefaultAsync(cancellationToken);
        if (stored is not null && !CatalogRules.CanTransition(stored, entity.Status))
        {
            errors.Add(new RecordFieldError("status", CrmMessages.Pricing.StatusTransition(stored, entity.Status)));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(Product entity, CancellationToken cancellationToken)
    {
        if (entity.Status != CatalogRules.StatusDraft)
        {
            throw new RecordConflictException(CrmMessages.Pricing.ProductDeleteDraftOnly);
        }

        // Paket bileşeni ya da ilişkili ürün bağı olan ürün silinemez (yabancı anahtar hatası yerine anlaşılır 409).
        if (await Context.Data.Set<ProductComponent>().AnyAsync(c => c.PackageId == entity.Id || c.ComponentId == entity.Id, cancellationToken)
            || await Context.Data.Set<ProductRelationship>().AnyAsync(r => r.ProductId == entity.Id || r.RelatedProductId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.ProductLinked);
        }

        if (await Context.Data.Set<SalesDocumentLink>().AnyAsync(
                l => l.LinkType == SalesDocumentLinkType.Product && l.TargetId == entity.Id, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.SalesDocuments.ProductHasDocuments);
        }
    }
}
