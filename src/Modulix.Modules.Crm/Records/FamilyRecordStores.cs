using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Ürün ailesi özellik depolarının ortak yardımcıları: alan türleri, hata iletileri ve anahtar üretimi.</summary>
internal static class FamilyStoreSupport
{
    /// <summary>Boş olabilen sayı: en çok <see cref="FamilyPropertyRules.DecimalScale"/> ondalık; boş gönderilirse temizlenir.</summary>
    public static RecordField<T> NullableDecimal<T>(string name, Func<T, decimal?> get, Action<T, decimal?> set) =>
        new(name, required: false, nullable: true, node =>
            {
                if (node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<decimal>(out decimal value))
                {
                    return ParsedValue.Fail(ServerMessages.Validation.Number);
                }

                return Math.Abs(value) > 999_999_999_999m || decimal.Round(value, FamilyPropertyRules.DecimalScale) != value
                    ? ParsedValue.Fail(ServerMessages.Validation.Number)
                    : ParsedValue.Of(value);
            },
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (decimal?)v));

    /// <summary>Boş olabilen tam sayı; boş gönderilirse temizlenir (aralık tanım doğrulamasındadır).</summary>
    public static RecordField<T> NullableInt<T>(string name, Func<T, int?> get, Action<T, int?> set) =>
        new(name, required: false, nullable: true, node =>
                node.GetValueKind() == JsonValueKind.Number && node.AsValue().TryGetValue<int>(out int value)
                    ? ParsedValue.Of(value)
                    : ParsedValue.Fail(ServerMessages.Validation.Number),
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (int?)v));

    /// <summary>Evet / hayır / devral (null) alanı; boş gönderilirse devral.</summary>
    public static RecordField<T> NullableFlag<T>(string name, Func<T, bool?> get, Action<T, bool?> set) =>
        new(name, required: false, nullable: true, node =>
                node.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                    ? ParsedValue.Of(node.GetValue<bool>())
                    : ParsedValue.Fail(ServerMessages.Validation.Flag),
            e => get(e) is { } value ? JsonValue.Create(value) : null,
            (e, v) => set(e, (bool?)v));

    /// <summary>İstek gövdesinden kimlik; yoksa ya da geçersizse null.</summary>
    public static Guid? IdOf(JsonObject values, string name) =>
        values[name] is JsonValue node && node.TryGetValue<string>(out string? text) && Guid.TryParse(text, out Guid id) && id != Guid.Empty ? id : null;

    /// <summary>Addan anahtar: Türkçe harfler sadeleşir, küçük harf, harf-rakam dışı "-" olur; en çok <see cref="FamilyPropertyRules.KeyMaxLength"/>.</summary>
    public static string Slug(string name, string fallback)
    {
        StringBuilder builder = new();
        foreach (char raw in name.Trim())
        {
            char c = raw switch
            {
                'ç' or 'Ç' => 'c',
                'ğ' or 'Ğ' => 'g',
                'ı' or 'İ' or 'I' => 'i',
                'ö' or 'Ö' => 'o',
                'ş' or 'Ş' => 's',
                'ü' or 'Ü' => 'u',
                _ => char.ToLowerInvariant(raw),
            };

            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        string slug = builder.ToString().Trim('-');
        if (slug.Length > FamilyPropertyRules.KeyMaxLength)
        {
            slug = slug[..FamilyPropertyRules.KeyMaxLength].Trim('-');
        }

        return slug.Length == 0 ? fallback : slug;
    }

    /// <summary>Alınmış anahtarlara çakışmayan anahtar: önce <paramref name="slug"/>, doluysa "-2", "-3"...</summary>
    public static string UniqueKey(string slug, IReadOnlySet<string> taken)
    {
        if (!taken.Contains(slug))
        {
            return slug;
        }

        for (int suffix = 2; ; suffix++)
        {
            string tail = $"-{suffix}";
            string head = slug.Length + tail.Length > FamilyPropertyRules.KeyMaxLength ? slug[..(FamilyPropertyRules.KeyMaxLength - tail.Length)].TrimEnd('-') : slug;
            string candidate = head + tail;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    public static ServerMessage ValueMessage(FamilyValueError error) => error switch
    {
        FamilyValueError.NotInOptions => CrmMessages.Pricing.FamilyValueNotInOptions,
        FamilyValueError.TextLength => CrmMessages.Pricing.FamilyValueTextLength,
        FamilyValueError.NotInteger => CrmMessages.Pricing.FamilyValueNotInteger,
        FamilyValueError.NotDecimal => CrmMessages.Pricing.FamilyValueNotDecimal,
        FamilyValueError.TooManyDecimals => CrmMessages.Pricing.FamilyValueTooManyDecimals,
        FamilyValueError.OutOfRange => CrmMessages.Pricing.FamilyValueOutOfRange,
        FamilyValueError.NotYesNo => CrmMessages.Pricing.FamilyValueNotYesNo,
        _ => CrmMessages.Pricing.FamilyDefinitionUnknownType,
    };

    /// <summary>Tanım hatasının alanı ve iletisi.</summary>
    public static RecordFieldError DefinitionError(FamilyDefinitionError error) => error switch
    {
        FamilyDefinitionError.UnknownType => new RecordFieldError("dataType", CrmMessages.Pricing.FamilyDefinitionUnknownType),
        FamilyDefinitionError.MinGreaterThanMax => new RecordFieldError("minValue", CrmMessages.Pricing.FamilyDefinitionMinGreaterThanMax),
        FamilyDefinitionError.MaxLengthNotAllowed => new RecordFieldError("maxLength", CrmMessages.Pricing.FamilyDefinitionMaxLengthNotAllowed),
        FamilyDefinitionError.MaxLengthRange => new RecordFieldError("maxLength", CrmMessages.Pricing.FamilyDefinitionMaxLengthRange),
        FamilyDefinitionError.RangeNotAllowed => new RecordFieldError("minValue", CrmMessages.Pricing.FamilyDefinitionRangeNotAllowed),
        _ => new RecordFieldError("minValue", CrmMessages.Pricing.FamilyDefinitionIntegerBoundNotWhole),
    };

    /// <summary>Seçeneğin özelliğin ya da bir geçersiz kılmanın varsayılan değeri olup olmadığı.</summary>
    public static async Task<bool> IsDefaultAsync(CrmStoreContext context, ProductFamilyPropertyOption option, CancellationToken cancellationToken)
    {
        string? propertyDefault = await context.Data.Set<ProductFamilyProperty>().AsNoTracking()
            .Where(p => p.Id == option.PropertyId).Select(p => p.DefaultValue).SingleOrDefaultAsync(cancellationToken);
        if (propertyDefault == option.Key)
        {
            return true;
        }

        return await context.Data.Set<ProductFamilyPropertyOverride>().AsNoTracking()
            .AnyAsync(o => o.PropertyId == option.PropertyId && o.DefaultValue == option.Key, cancellationToken);
    }

    /// <summary>Özelliğin etkin seçenek anahtarları (Choice değilse boş).</summary>
    public static async Task<IReadOnlyCollection<string>> ActiveOptionKeysAsync(
        CrmStoreContext context, Guid propertyId, string dataType, CancellationToken cancellationToken)
    {
        if (dataType != FamilyPropertyRules.Choice)
        {
            return [];
        }

        return await context.Data.Set<ProductFamilyPropertyOption>().AsNoTracking()
            .Where(o => o.PropertyId == propertyId && o.IsActive).Select(o => o.Key).ToListAsync(cancellationToken);
    }
}

/// <summary>
/// Ürün ailesi özelliği: <c>familyId</c> ve <c>dataType</c> yalnız oluştururken verilir; <c>key</c> addan sunucuda üretilir ve değişmez.
/// Anahtar aile, üst aileleri ve alt aileleri arasında tektir (pasifler dahil). Silinince özelliğin seçenekleri ve geçersiz kılmaları da kalkar.
/// </summary>
internal sealed class ProductFamilyPropertyRecordStore(CrmStoreContext context) : CrmRecordStore<ProductFamilyProperty>(context)
{
    public override string EntityKey => CrmModule.Entities.ProductFamilyProperty;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<ProductFamilyProperty>> Fields { get; } =
    [
        Field.CreateOnlyId<ProductFamilyProperty>("familyId", p => p.FamilyId == Guid.Empty ? null : p.FamilyId),
        Field.ReadOnly<ProductFamilyProperty>("key", p => p.Key),
        Field.Text<ProductFamilyProperty>("name", FamilyPropertyRules.NameMaxLength, p => p.Name, (p, v) => p.Name = v!, required: true),
        Field.Choice<ProductFamilyProperty>("dataType", FamilyPropertyRules.DataTypes, p => p.DataType, (p, v) => p.DataType = v, createOnly: true),
        Field.Text<ProductFamilyProperty>("defaultValue", FamilyPropertyRules.DefaultValueMaxLength, p => p.DefaultValue, (p, v) => p.DefaultValue = v),
        Field.Flag<ProductFamilyProperty>("isRequired", p => p.IsRequired, (p, v) => p.IsRequired = v),
        Field.Flag<ProductFamilyProperty>("isHidden", p => p.IsHidden, (p, v) => p.IsHidden = v),
        FamilyStoreSupport.NullableDecimal<ProductFamilyProperty>("minValue", p => p.MinValue, (p, v) => p.MinValue = v),
        FamilyStoreSupport.NullableDecimal<ProductFamilyProperty>("maxValue", p => p.MaxValue, (p, v) => p.MaxValue = v),
        FamilyStoreSupport.NullableInt<ProductFamilyProperty>("maxLength", p => p.MaxLength, (p, v) => p.MaxLength = v),
        Field.Integer<ProductFamilyProperty>("sortOrder", -100000, 100000, p => p.SortOrder, (p, v) => p.SortOrder = v),
        Field.Flag<ProductFamilyProperty>("isActive", p => p.IsActive, (p, v) => p.IsActive = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ProductFamilyProperty>> Filters { get; } =
        new Dictionary<string, RecordFilter<ProductFamilyProperty>>
        {
            ["familyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(p => p.FamilyId == id) : null,
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(p => p.IsActive == active) : null,
        };

    protected override IOrderedQueryable<ProductFamilyProperty> Order(IQueryable<ProductFamilyProperty> source) =>
        source.OrderBy(p => p.SortOrder).ThenBy(p => p.Name);

    protected override IQueryable<ProductFamilyProperty> Search(IQueryable<ProductFamilyProperty> source, string term) =>
        source.Where(p => p.Name.Contains(term) || p.Key.Contains(term));

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        ProductFamilyProperty entity, JsonObject values, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        Guid? familyId = FamilyStoreSupport.IdOf(values, "familyId");
        if (familyId is null)
        {
            errors.Add(new RecordFieldError("familyId", ServerMessages.Validation.Required));
        }
        else if (!await Context.Data.Set<ProductCategory>().AnyAsync(c => c.Id == familyId, cancellationToken))
        {
            errors.Add(new RecordFieldError("familyId", CrmMessages.Pricing.FamilyNotFound));
        }
        else
        {
            entity.FamilyId = familyId.Value;
        }

        string? dataType = values["dataType"] is JsonValue node && node.TryGetValue<string>(out string? text) ? text.Trim() : null;
        if (string.IsNullOrEmpty(dataType))
        {
            errors.Add(new RecordFieldError("dataType", ServerMessages.Validation.Required));
        }
        else
        {
            entity.DataType = dataType;
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        return (values, false);
    }

    protected override async Task AppliedAsync(ProductFamilyProperty entity, JsonObject values, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        entity.Name = entity.Name.Trim();
        bool isNew = entity.Key.Length == 0;

        if (FamilyPropertyResolver.ValidateDefinition(entity.DataType, entity.MinValue, entity.MaxValue, entity.MaxLength) is { } definition)
        {
            errors.Add(FamilyStoreSupport.DefinitionError(definition));
        }

        if (isNew)
        {
            entity.Key = FamilyStoreSupport.Slug(entity.Name, "property");
            IReadOnlyList<string> conflicts = FamilyPropertyResolver.FindKeyConflicts(
                entity.FamilyId,
                entity.Key,
                await FamilyLoader.LoadNodesAsync(Context.Data, cancellationToken),
                await FamilyLoader.LoadPropertiesAsync(Context.Data, cancellationToken),
                entity.Id);
            if (conflicts.Count > 0)
            {
                errors.Add(new RecordFieldError("name", CrmMessages.Pricing.FamilyKeyConflict(string.Join(", ", conflicts))));
            }
        }

        if (string.IsNullOrWhiteSpace(entity.DefaultValue))
        {
            entity.DefaultValue = null;
        }
        else if (errors.All(e => e.Field != "dataType"))
        {
            if (isNew && entity.DataType == FamilyPropertyRules.Choice)
            {
                // Oluşturma anında seçenek yoktur; varsayılan değer seçenekler eklendikten sonra güncellemeyle verilir.
                errors.Add(new RecordFieldError("defaultValue", CrmMessages.Pricing.FamilyChoiceDefaultOnCreate));
            }
            else
            {
                IReadOnlyCollection<string> keys = isNew
                    ? []
                    : await FamilyStoreSupport.ActiveOptionKeysAsync(Context, entity.Id, entity.DataType, cancellationToken);
                if (FamilyPropertyResolver.ValidateValue(entity.DataType, entity.DefaultValue, entity.MinValue, entity.MaxValue, entity.MaxLength, keys) is { } valueError)
                {
                    errors.Add(new RecordFieldError("defaultValue", FamilyStoreSupport.ValueMessage(valueError)));
                }
                else
                {
                    entity.DefaultValue = FamilyPropertyResolver.Normalize(entity.DataType, entity.DefaultValue);
                }
            }
        }

        if (!isNew && errors.Count == 0)
        {
            errors.AddRange(await OverrideBoundConflictsAsync(entity, cancellationToken));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    /// <summary>
    /// Sınır değiştiyse geçersiz kılmaların varsayılanları yeni sınırla doğrulanır (kılma kendi sınırını taşımaz). Her çakışan sınır
    /// alanı için, o alanda çakışan aile adları (tekil, sıralı) hata olarak döner.
    /// </summary>
    private async Task<List<RecordFieldError>> OverrideBoundConflictsAsync(ProductFamilyProperty entity, CancellationToken cancellationToken)
    {
        var stored = await Context.Data.Set<ProductFamilyProperty>().AsNoTracking()
            .Where(p => p.Id == entity.Id).Select(p => new { p.MinValue, p.MaxValue, p.MaxLength }).SingleAsync(cancellationToken);

        // Her denetim yalnız değişen sınırı uygular; Text'te boş maxLength varsayılan sınıra düşer.
        List<(string Field, decimal? Min, decimal? Max, int? Length)> changed = [];
        if (stored.MinValue != entity.MinValue)
        {
            changed.Add(("minValue", entity.MinValue, null, null));
        }

        if (stored.MaxValue != entity.MaxValue)
        {
            changed.Add(("maxValue", null, entity.MaxValue, null));
        }

        if (stored.MaxLength != entity.MaxLength)
        {
            changed.Add(("maxLength", null, null, entity.MaxLength));
        }

        if (changed.Count == 0)
        {
            return [];
        }

        List<ProductFamilyPropertyOverride> overrides = await Context.Data.Set<ProductFamilyPropertyOverride>().AsNoTracking()
            .Where(o => o.PropertyId == entity.Id && o.DefaultValue != null).ToListAsync(cancellationToken);
        if (overrides.Count == 0)
        {
            return [];
        }

        Dictionary<Guid, string> names = (await FamilyLoader.LoadNodesAsync(Context.Data, cancellationToken)).ToDictionary(n => n.Id, n => n.Name);
        List<RecordFieldError> errors = [];
        foreach ((string field, decimal? min, decimal? max, int? length) in changed)
        {
            List<string> families = overrides
                .Where(o => FamilyPropertyResolver.ValidateValue(entity.DataType, o.DefaultValue, min, max, length, []) is not null)
                .Select(o => names.GetValueOrDefault(o.FamilyId, string.Empty))
                .Distinct()
                .OrderBy(n => n, StringComparer.CurrentCulture)
                .ToList();
            if (families.Count > 0)
            {
                errors.Add(new RecordFieldError(field, CrmMessages.Pricing.FamilyBoundConflictsWithOverrides(string.Join(", ", families))));
            }
        }

        return errors;
    }

    protected override async Task BeforeDeleteAsync(ProductFamilyProperty entity, CancellationToken cancellationToken)
    {
        // Özelliğin seçenekleri ve geçersiz kılmaları birlikte, aynı birim iş içinde kaldırılır.
        List<ProductFamilyPropertyOption> options = await Context.Data.Set<ProductFamilyPropertyOption>()
            .Where(o => o.PropertyId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<ProductFamilyPropertyOption>().RemoveRange(options);

        List<ProductFamilyPropertyOverride> overrides = await Context.Data.Set<ProductFamilyPropertyOverride>()
            .Where(o => o.PropertyId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<ProductFamilyPropertyOverride>().RemoveRange(overrides);
    }
}

/// <summary>
/// Seçim özelliğinin seçeneği: <c>propertyId</c> yalnız oluştururken verilir, yalnız Choice özelliğine eklenir; <c>key</c> etiketten üretilir.
/// Özelliğin ya da bir geçersiz kılmanın varsayılanı olan seçenek silinemez ve pasifleştirilemez.
/// </summary>
internal sealed class ProductFamilyPropertyOptionRecordStore(CrmStoreContext context) : CrmRecordStore<ProductFamilyPropertyOption>(context)
{
    public override string EntityKey => CrmModule.Entities.ProductFamilyPropertyOption;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<ProductFamilyPropertyOption>> Fields { get; } =
    [
        Field.CreateOnlyId<ProductFamilyPropertyOption>("propertyId", o => o.PropertyId == Guid.Empty ? null : o.PropertyId),
        Field.ReadOnly<ProductFamilyPropertyOption>("key", o => o.Key),
        Field.Text<ProductFamilyPropertyOption>("label", FamilyPropertyRules.OptionLabelMaxLength, o => o.Label, (o, v) => o.Label = v!, required: true),
        Field.Integer<ProductFamilyPropertyOption>("sortOrder", -100000, 100000, o => o.SortOrder, (o, v) => o.SortOrder = v),
        Field.Flag<ProductFamilyPropertyOption>("isActive", o => o.IsActive, (o, v) => o.IsActive = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ProductFamilyPropertyOption>> Filters { get; } =
        new Dictionary<string, RecordFilter<ProductFamilyPropertyOption>>
        {
            ["propertyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(o => o.PropertyId == id) : null,
            ["active"] = (q, v, _) => FilterValue.Bool(v) is { } active ? q.Where(o => o.IsActive == active) : null,
        };

    protected override IOrderedQueryable<ProductFamilyPropertyOption> Order(IQueryable<ProductFamilyPropertyOption> source) =>
        source.OrderBy(o => o.SortOrder).ThenBy(o => o.Label);

    protected override IQueryable<ProductFamilyPropertyOption> Search(IQueryable<ProductFamilyPropertyOption> source, string term) =>
        source.Where(o => o.Label.Contains(term) || o.Key.Contains(term));

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        ProductFamilyPropertyOption entity, JsonObject values, CancellationToken cancellationToken)
    {
        Guid? propertyId = FamilyStoreSupport.IdOf(values, "propertyId");
        if (propertyId is null)
        {
            throw new RecordValidationException([new RecordFieldError("propertyId", ServerMessages.Validation.Required)]);
        }

        string? dataType = await Context.Data.Set<ProductFamilyProperty>().AsNoTracking()
            .Where(p => p.Id == propertyId).Select(p => p.DataType).SingleOrDefaultAsync(cancellationToken);
        if (dataType is null)
        {
            throw new RecordValidationException([new RecordFieldError("propertyId", CrmMessages.Pricing.FamilyPropertyNotFound)]);
        }

        if (dataType != FamilyPropertyRules.Choice)
        {
            throw new RecordValidationException([new RecordFieldError("propertyId", CrmMessages.Pricing.FamilyOptionNotChoice)]);
        }

        entity.PropertyId = propertyId.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(ProductFamilyPropertyOption entity, JsonObject values, CancellationToken cancellationToken)
    {
        entity.Label = entity.Label.Trim();
        if (entity.Key.Length == 0)
        {
            HashSet<string> taken = (await Context.Data.Set<ProductFamilyPropertyOption>().AsNoTracking()
                .Where(o => o.PropertyId == entity.PropertyId).Select(o => o.Key).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
            entity.Key = FamilyStoreSupport.UniqueKey(FamilyStoreSupport.Slug(entity.Label, "option"), taken);
            return;
        }

        if (!entity.IsActive && await FamilyStoreSupport.IsDefaultAsync(Context, entity, cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("isActive", CrmMessages.Pricing.FamilyOptionInUse)]);
        }
    }

    protected override async Task BeforeDeleteAsync(ProductFamilyPropertyOption entity, CancellationToken cancellationToken)
    {
        if (await FamilyStoreSupport.IsDefaultAsync(Context, entity, cancellationToken))
        {
            throw new RecordConflictException(CrmMessages.Pricing.FamilyOptionInUse);
        }
    }
}

/// <summary>
/// Aile özelliği geçersiz kılma: <c>familyId</c> ve <c>propertyId</c> yalnız oluştururken verilir. Aile, özelliğin tanımlı olduğu ailenin
/// alt ailesi olmalıdır; (aile, özellik) çifti tektir. Boş (null) alan "devral" demektir.
/// </summary>
internal sealed class ProductFamilyPropertyOverrideRecordStore(CrmStoreContext context) : CrmRecordStore<ProductFamilyPropertyOverride>(context)
{
    public override string EntityKey => CrmModule.Entities.ProductFamilyPropertyOverride;

    protected override string ReadPermission => CrmModule.Permissions.ProductsRead;

    protected override string WritePermission => CrmModule.Permissions.ProductsWrite;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<ProductFamilyPropertyOverride>> Fields { get; } =
    [
        Field.CreateOnlyId<ProductFamilyPropertyOverride>("familyId", o => o.FamilyId == Guid.Empty ? null : o.FamilyId),
        Field.CreateOnlyId<ProductFamilyPropertyOverride>("propertyId", o => o.PropertyId == Guid.Empty ? null : o.PropertyId),
        Field.Text<ProductFamilyPropertyOverride>("defaultValue", FamilyPropertyRules.DefaultValueMaxLength, o => o.DefaultValue, (o, v) => o.DefaultValue = v),
        FamilyStoreSupport.NullableFlag<ProductFamilyPropertyOverride>("isRequired", o => o.IsRequired, (o, v) => o.IsRequired = v),
        FamilyStoreSupport.NullableFlag<ProductFamilyPropertyOverride>("isHidden", o => o.IsHidden, (o, v) => o.IsHidden = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<ProductFamilyPropertyOverride>> Filters { get; } =
        new Dictionary<string, RecordFilter<ProductFamilyPropertyOverride>>
        {
            ["familyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(o => o.FamilyId == id) : null,
            ["propertyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(o => o.PropertyId == id) : null,
        };

    protected override IOrderedQueryable<ProductFamilyPropertyOverride> Order(IQueryable<ProductFamilyPropertyOverride> source) =>
        source.OrderBy(o => o.CreatedAt);

    protected override IQueryable<ProductFamilyPropertyOverride> Search(IQueryable<ProductFamilyPropertyOverride> source, string term) =>
        source.Where(o => o.DefaultValue != null && o.DefaultValue.Contains(term));

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(
        ProductFamilyPropertyOverride entity, JsonObject values, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        Guid? familyId = FamilyStoreSupport.IdOf(values, "familyId");
        Guid? propertyId = FamilyStoreSupport.IdOf(values, "propertyId");
        if (familyId is null)
        {
            errors.Add(new RecordFieldError("familyId", ServerMessages.Validation.Required));
        }
        else if (!await Context.Data.Set<ProductCategory>().AnyAsync(c => c.Id == familyId, cancellationToken))
        {
            errors.Add(new RecordFieldError("familyId", CrmMessages.Pricing.FamilyNotFound));
        }

        if (propertyId is null)
        {
            errors.Add(new RecordFieldError("propertyId", ServerMessages.Validation.Required));
        }
        else if (!await Context.Data.Set<ProductFamilyProperty>().AnyAsync(p => p.Id == propertyId, cancellationToken))
        {
            errors.Add(new RecordFieldError("propertyId", CrmMessages.Pricing.FamilyPropertyNotFound));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        entity.FamilyId = familyId!.Value;
        entity.PropertyId = propertyId!.Value;
        return (values, false);
    }

    protected override async Task AppliedAsync(ProductFamilyPropertyOverride entity, JsonObject values, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        ProductFamilyProperty property = await Context.Data.Set<ProductFamilyProperty>().AsNoTracking()
            .SingleAsync(p => p.Id == entity.PropertyId, cancellationToken);

        List<FamilyNode> nodes = await FamilyLoader.LoadNodesAsync(Context.Data, cancellationToken);
        if (!FamilyPropertyResolver.IsDescendant(entity.FamilyId, property.FamilyId, nodes))
        {
            errors.Add(new RecordFieldError("familyId", CrmMessages.Pricing.FamilyOverrideNotDescendant));
        }

        if (await Context.Data.Set<ProductFamilyPropertyOverride>().AnyAsync(
                o => o.Id != entity.Id && o.FamilyId == entity.FamilyId && o.PropertyId == entity.PropertyId, cancellationToken))
        {
            errors.Add(new RecordFieldError("propertyId", CrmMessages.Pricing.FamilyOverrideExists));
        }

        if (string.IsNullOrWhiteSpace(entity.DefaultValue))
        {
            entity.DefaultValue = null;
        }
        else
        {
            IReadOnlyCollection<string> keys = await FamilyStoreSupport.ActiveOptionKeysAsync(Context, property.Id, property.DataType, cancellationToken);
            if (FamilyPropertyResolver.ValidateValue(property.DataType, entity.DefaultValue, property.MinValue, property.MaxValue, property.MaxLength, keys) is { } valueError)
            {
                errors.Add(new RecordFieldError("defaultValue", FamilyStoreSupport.ValueMessage(valueError)));
            }
            else
            {
                entity.DefaultValue = FamilyPropertyResolver.Normalize(property.DataType, entity.DefaultValue);
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}
