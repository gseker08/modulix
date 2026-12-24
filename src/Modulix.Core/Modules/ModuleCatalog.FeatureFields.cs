namespace Modulix.Core.Modules;

/// <summary>Alan düzeyinde bölüm sorguları (ADR-0062 dilim 3): bir alanın referans verdiği kayıt türünün bölümü.</summary>
public sealed partial class ModuleCatalog
{
    private Dictionary<(string EntityKey, string FieldKey), string>? featureOfField;

    /// <summary>
    /// Alan, lookup tanımıyla başka bir kayıt türüne referans veriyorsa o türün bağlı olduğu bölümün anahtarı;
    /// referanssız alan ya da çekirdek (bölümsüz) hedef için <c>null</c>. Aynı alanın birden çok hedefi varsa (türü başka bir alan
    /// belirler) bölüm yalnızca hepsi aynı bölümdeyse döner; yoksa bir hedefin bölümü kapandığında diğer hedeflerin yazımı da düşerdi.
    /// </summary>
    public string? FeatureOfField(string entityKey, string fieldKey)
    {
        ArgumentNullException.ThrowIfNull(entityKey);
        ArgumentNullException.ThrowIfNull(fieldKey);
        return FieldFeatures().GetValueOrDefault((entityKey, fieldKey));
    }

    /// <summary>Kayıt türünde, kapalı bir bölümün türüne referans veren alanların anahtarları.</summary>
    public IReadOnlySet<string> ClosedFieldKeys(string entityKey, IReadOnlySet<string> closedFeatures)
    {
        ArgumentNullException.ThrowIfNull(entityKey);
        ArgumentNullException.ThrowIfNull(closedFeatures);
        if (closedFeatures.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        return FieldFeatures()
            .Where(f => f.Key.EntityKey == entityKey && closedFeatures.Contains(f.Value))
            .Select(f => f.Key.FieldKey)
            .ToHashSet(StringComparer.Ordinal);
    }

    private Dictionary<(string EntityKey, string FieldKey), string> FieldFeatures()
    {
        if (featureOfField is not null)
        {
            return featureOfField;
        }

        var map = new Dictionary<(string EntityKey, string FieldKey), string>(new FieldKeyComparer());
        var references = Lookups
            .Select(l => l.Lookup)
            .Where(l => l.TargetEntityKey is not null)
            .GroupBy(l => (l.SourceEntityKey, l.Field), l => FeatureOfEntity(l.TargetEntityKey!), new FieldKeyComparer());
        foreach (var field in references)
        {
            if (field.Distinct(StringComparer.Ordinal).ToList() is [{ } feature])
            {
                map.Add(field.Key, feature);
            }
        }

        featureOfField = map;
        return map;
    }

    private sealed class FieldKeyComparer : IEqualityComparer<(string EntityKey, string FieldKey)>
    {
        public bool Equals((string EntityKey, string FieldKey) x, (string EntityKey, string FieldKey) y) =>
            string.Equals(x.EntityKey, y.EntityKey, StringComparison.Ordinal)
            && string.Equals(x.FieldKey, y.FieldKey, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string EntityKey, string FieldKey) value) =>
            HashCode.Combine(value.EntityKey, StringComparer.OrdinalIgnoreCase.GetHashCode(value.FieldKey));
    }
}
