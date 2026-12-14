using System.Globalization;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Aile ağacı düğümü (hafif girdi).</summary>
public sealed record FamilyNode(Guid Id, Guid? ParentId, string Name);

/// <summary>Aile özelliği tanımı (hafif girdi).</summary>
public sealed record FamilyPropertyRow(
    Guid Id,
    Guid FamilyId,
    string Key,
    string Name,
    string DataType,
    string? DefaultValue,
    bool IsRequired,
    bool IsHidden,
    decimal? MinValue,
    decimal? MaxValue,
    int? MaxLength,
    int SortOrder,
    bool IsActive);

/// <summary>Seçim özelliğinin seçeneği (hafif girdi).</summary>
public sealed record FamilyPropertyOptionRow(Guid Id, Guid PropertyId, string Key, string Label, int SortOrder, bool IsActive);

/// <summary>Torun ailenin özellik geçersiz kılması; null alan "devral" demektir.</summary>
public sealed record FamilyPropertyOverrideRow(Guid Id, Guid FamilyId, Guid PropertyId, string? DefaultValue, bool? IsRequired, bool? IsHidden);

/// <summary>Bir ailenin etkin (kalıtım ve geçersiz kılma uygulanmış) özelliği.</summary>
public sealed record EffectiveFamilyProperty(
    Guid PropertyId,
    string Key,
    string Name,
    string DataType,
    string? DefaultValue,
    bool IsRequired,
    bool IsHidden,
    decimal? MinValue,
    decimal? MaxValue,
    int? MaxLength,
    int SortOrder,
    bool IsActive,
    Guid SourceFamilyId,
    string SourceFamilyName,
    bool IsInherited,
    bool IsOverridden,
    Guid? OverrideId,
    IReadOnlyList<FamilyPropertyOptionRow> Options);

/// <summary>Değer doğrulama hata kodu.</summary>
public enum FamilyValueError
{
    UnknownType,
    NotInOptions,
    TextLength,
    NotInteger,
    NotDecimal,
    TooManyDecimals,
    OutOfRange,
    NotYesNo,
}

/// <summary>Özellik tanımı doğrulama hata kodu.</summary>
public enum FamilyDefinitionError
{
    UnknownType,
    MinGreaterThanMax,
    MaxLengthNotAllowed,
    MaxLengthRange,
    RangeNotAllowed,
    IntegerBoundNotWhole,
}

/// <summary>Aile özelliği kalıtım, çakışma ve değer kuralları (saf; veritabanı gerektirmez).</summary>
public static class FamilyPropertyResolver
{
    /// <summary>Kökten aileye ata zinciri (aile dahil). Döngü ya da eksik ebeveynde güvenli durur; aile yoksa boş.</summary>
    public static IReadOnlyList<FamilyNode> Chain(Guid familyId, IReadOnlyList<FamilyNode> nodes)
    {
        Dictionary<Guid, FamilyNode> byId = ById(nodes);
        List<FamilyNode> chain = [];
        HashSet<Guid> seen = [];
        Guid? current = familyId;
        while (current is { } id && seen.Add(id) && byId.TryGetValue(id, out FamilyNode? node))
        {
            chain.Add(node);
            current = node.ParentId;
        }

        chain.Reverse();
        return chain;
    }

    /// <summary>Adayın, verilen atanın (kendisi hariç) torunu olup olmadığı.</summary>
    public static bool IsDescendant(Guid candidateId, Guid ancestorId, IReadOnlyList<FamilyNode> nodes)
    {
        if (candidateId == ancestorId)
        {
            return false;
        }

        foreach (FamilyNode node in Chain(candidateId, nodes))
        {
            if (node.Id == ancestorId && node.Id != candidateId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Ailenin etkin özellikleri: kökten başlayarak, sonra SortOrder ve Name; pasifler de döner.</summary>
    public static IReadOnlyList<EffectiveFamilyProperty> Effective(
        Guid familyId,
        IReadOnlyList<FamilyNode> nodes,
        IReadOnlyList<FamilyPropertyRow> properties,
        IReadOnlyList<FamilyPropertyOverrideRow> overrides,
        IReadOnlyList<FamilyPropertyOptionRow> options)
    {
        IReadOnlyList<FamilyNode> chain = Chain(familyId, nodes);
        List<EffectiveFamilyProperty> result = [];

        for (int i = 0; i < chain.Count; i++)
        {
            FamilyNode owner = chain[i];
            IEnumerable<FamilyPropertyRow> owned = properties
                .Where(p => p.FamilyId == owner.Id)
                .OrderBy(p => p.SortOrder)
                .ThenBy(p => p.Name, StringComparer.CurrentCulture);

            foreach (FamilyPropertyRow property in owned)
            {
                string? defaultValue = property.DefaultValue;
                bool isRequired = property.IsRequired;
                bool isHidden = property.IsHidden;
                bool overridden = false;
                Guid? ownOverrideId = null;

                // Sahibinden sonraki aileler kökten aileye doğru; en yakın (son) kazanır.
                for (int j = i + 1; j < chain.Count; j++)
                {
                    FamilyPropertyOverrideRow? row = overrides.FirstOrDefault(o => o.FamilyId == chain[j].Id && o.PropertyId == property.Id);
                    if (row is null)
                    {
                        continue;
                    }

                    overridden = true;
                    defaultValue = row.DefaultValue ?? defaultValue;
                    isRequired = row.IsRequired ?? isRequired;
                    isHidden = row.IsHidden ?? isHidden;
                    if (chain[j].Id == familyId)
                    {
                        ownOverrideId = row.Id;
                    }
                }

                List<FamilyPropertyOptionRow> propertyOptions = options
                    .Where(o => o.PropertyId == property.Id)
                    .OrderBy(o => o.SortOrder)
                    .ThenBy(o => o.Label, StringComparer.CurrentCulture)
                    .ToList();

                result.Add(new EffectiveFamilyProperty(
                    property.Id,
                    property.Key,
                    property.Name,
                    property.DataType,
                    defaultValue,
                    isRequired,
                    isHidden,
                    property.MinValue,
                    property.MaxValue,
                    property.MaxLength,
                    property.SortOrder,
                    property.IsActive,
                    owner.Id,
                    owner.Name,
                    owner.Id != familyId,
                    overridden,
                    ownOverrideId,
                    propertyOptions));
            }
        }

        return result;
    }

    /// <summary>Aynı anahtarı ailede, atalarında ya da torunlarında taşıyan özelliklerin aile adları (pasifler dahil); kardeş dallar çakışmaz.</summary>
    public static IReadOnlyList<string> FindKeyConflicts(
        Guid familyId,
        string key,
        IReadOnlyList<FamilyNode> nodes,
        IReadOnlyList<FamilyPropertyRow> properties,
        Guid? excludePropertyId)
    {
        HashSet<Guid> related = Chain(familyId, nodes).Select(n => n.Id).ToHashSet();
        related.UnionWith(Subtree(familyId, nodes));

        Dictionary<Guid, FamilyNode> byId = ById(nodes);
        return properties
            .Where(p => related.Contains(p.FamilyId)
                && p.Id != excludePropertyId
                && string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
            .Select(p => byId.TryGetValue(p.FamilyId, out FamilyNode? n) ? n.Name : string.Empty)
            .Distinct()
            .OrderBy(n => n, StringComparer.CurrentCulture)
            .ToList();
    }

    /// <summary>Aile (alt ağacıyla) yeni üste taşınırsa, alt ağaç anahtarlarıyla yeni ata zinciri anahtarlarının çakışanları.</summary>
    public static IReadOnlyList<string> FindMoveConflicts(
        Guid familyId,
        Guid? newParentId,
        IReadOnlyList<FamilyNode> nodes,
        IReadOnlyList<FamilyPropertyRow> properties)
    {
        if (newParentId is not { } parentId)
        {
            return [];
        }

        HashSet<Guid> subtree = Subtree(familyId, nodes);
        subtree.Add(familyId);
        HashSet<Guid> newChain = Chain(parentId, nodes).Select(n => n.Id).ToHashSet();

        HashSet<string> chainKeys = properties
            .Where(p => newChain.Contains(p.FamilyId))
            .Select(p => p.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return properties
            .Where(p => subtree.Contains(p.FamilyId) && chainKeys.Contains(p.Key))
            .Select(p => p.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Aile (alt ağacıyla) yeni üste taşınırsa sahipsiz kalacak geçersiz kılmaların özellik adları: geçersiz kılınan özelliğin sahibi
    /// taşınan alt ağacın dışında ve yeni üst zincirde değilse kılma artık bir atanın özelliğine bağlı olmaz. Köke taşımada da denetlenir.
    /// </summary>
    public static IReadOnlyList<string> FindOrphanedOverrides(
        Guid familyId,
        Guid? newParentId,
        IReadOnlyList<FamilyNode> nodes,
        IReadOnlyList<FamilyPropertyRow> properties,
        IReadOnlyList<FamilyPropertyOverrideRow> overrides)
    {
        HashSet<Guid> subtree = Subtree(familyId, nodes);
        subtree.Add(familyId);
        HashSet<Guid> newChain = newParentId is { } parentId ? Chain(parentId, nodes).Select(n => n.Id).ToHashSet() : [];
        Dictionary<Guid, FamilyPropertyRow> byId = properties.ToDictionary(p => p.Id);

        return overrides
            .Where(o => subtree.Contains(o.FamilyId) && byId.ContainsKey(o.PropertyId))
            .Select(o => byId[o.PropertyId])
            .Where(p => !subtree.Contains(p.FamilyId) && !newChain.Contains(p.FamilyId))
            .Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Değeri türüne göre doğrular; boş değer "değer yok" sayılır (geçerli). Hata yoksa null.</summary>
    public static FamilyValueError? ValidateValue(
        string dataType,
        string? value,
        decimal? minValue,
        decimal? maxValue,
        int? maxLength,
        IReadOnlyCollection<string> activeOptionKeys)
    {
        string? text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        switch (dataType)
        {
            case FamilyPropertyRules.Choice:
                return activeOptionKeys.Contains(text) ? null : FamilyValueError.NotInOptions;

            case FamilyPropertyRules.Text:
                return text.Length <= (maxLength ?? FamilyPropertyRules.DefaultMaxLength) ? null : FamilyValueError.TextLength;

            case FamilyPropertyRules.Integer:
                if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
                {
                    return FamilyValueError.NotInteger;
                }

                return InRange(whole, minValue, maxValue) ? null : FamilyValueError.OutOfRange;

            case FamilyPropertyRules.Decimal:
                if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number))
                {
                    return FamilyValueError.NotDecimal;
                }

                if (Math.Round(number, FamilyPropertyRules.DecimalScale) != number)
                {
                    return FamilyValueError.TooManyDecimals;
                }

                return InRange(number, minValue, maxValue) ? null : FamilyValueError.OutOfRange;

            case FamilyPropertyRules.YesNo:
                return text is "true" or "false" ? null : FamilyValueError.NotYesNo;

            default:
                return FamilyValueError.UnknownType;
        }
    }

    /// <summary>Özellik tanımının tür/sınır tutarlılığını doğrular. Hata yoksa null.</summary>
    public static FamilyDefinitionError? ValidateDefinition(string dataType, decimal? minValue, decimal? maxValue, int? maxLength)
    {
        if (!FamilyPropertyRules.DataTypes.Contains(dataType))
        {
            return FamilyDefinitionError.UnknownType;
        }

        if (maxLength is { } length)
        {
            if (dataType != FamilyPropertyRules.Text)
            {
                return FamilyDefinitionError.MaxLengthNotAllowed;
            }

            if (length < 1 || length > FamilyPropertyRules.MaxLengthLimit)
            {
                return FamilyDefinitionError.MaxLengthRange;
            }
        }

        bool numeric = dataType is FamilyPropertyRules.Integer or FamilyPropertyRules.Decimal;
        if (!numeric && (minValue is not null || maxValue is not null))
        {
            return FamilyDefinitionError.RangeNotAllowed;
        }

        if (dataType == FamilyPropertyRules.Integer
            && ((minValue is { } lo && lo != decimal.Truncate(lo)) || (maxValue is { } hi && hi != decimal.Truncate(hi))))
        {
            return FamilyDefinitionError.IntegerBoundNotWhole;
        }

        if (minValue is { } min && maxValue is { } max && min > max)
        {
            return FamilyDefinitionError.MinGreaterThanMax;
        }

        return null;
    }

    /// <summary>Saklama biçimi: kırpılır; YesNo küçük harf; sayılar invariant (gereksiz sondaki sıfırlar atılır).</summary>
    public static string Normalize(string dataType, string? value)
    {
        string text = value?.Trim() ?? string.Empty;
        switch (dataType)
        {
            case FamilyPropertyRules.YesNo:
                return text.ToLowerInvariant();

            case FamilyPropertyRules.Integer:
                return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole)
                    ? whole.ToString(CultureInfo.InvariantCulture)
                    : text;

            case FamilyPropertyRules.Decimal:
                return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number)
                    ? (number / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture)
                    : text;

            default:
                return text;
        }
    }

    private static bool InRange(decimal number, decimal? min, decimal? max)
    {
        return (min is not { } lo || number >= lo) && (max is not { } hi || number <= hi);
    }

    private static Dictionary<Guid, FamilyNode> ById(IReadOnlyList<FamilyNode> nodes)
    {
        Dictionary<Guid, FamilyNode> byId = [];
        foreach (FamilyNode node in nodes)
        {
            byId[node.Id] = node;
        }

        return byId;
    }

    /// <summary>Ailenin torunları (kendisi hariç).</summary>
    private static HashSet<Guid> Subtree(Guid familyId, IReadOnlyList<FamilyNode> nodes)
    {
        HashSet<Guid> result = [];
        foreach (FamilyNode node in nodes)
        {
            if (IsDescendant(node.Id, familyId, nodes))
            {
                result.Add(node.Id);
            }
        }

        return result;
    }
}
