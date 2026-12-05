using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Modules;

namespace Modulix.Core.Records;

/// <summary>
/// Kapalı bölüme referans veren alanların yazma yolundan süzülmesi (ADR-0062 dilim 3). Alan, lookup tanımıyla kapalı bir
/// bölümün kayıt türüne bağlıysa yazılan değerden çıkarılır: hata verilmez, güncellemede kaydın mevcut değeri korunur.
/// Yalnızca kullanıcı ya da içe aktarma kaynaklı komutlar süzülür; sistem kaynakları (arka plan, ardışık işlem) etkilenmez.
/// Tamamen metadata tabanlıdır: modüle özel koşul yoktur.
/// </summary>
public sealed class ClosedFeatureFields(ModuleCatalog catalog, IFeatureAccess features)
{
    /// <summary>Kaynağa göre süzme uygulanır mı?</summary>
    public static bool Applies(ExecutionSource source) => source is ExecutionSource.Api or ExecutionSource.Import;

    /// <summary>Değerlerden kapalı bölüme referans verenleri çıkarır; hiçbiri yoksa aynı nesneyi döndürür.</summary>
    public async Task<JsonObject> StripAsync(string entityKey, ExecutionSource source, JsonObject values, CancellationToken cancellationToken)
    {
        if (!Applies(source) || values.Count == 0)
        {
            return values;
        }

        IReadOnlySet<string> closedKeys = catalog.ClosedFieldKeys(entityKey, await features.ClosedFeaturesAsync(cancellationToken));
        return Strip(values, closedKeys);
    }

    /// <summary>Saf süzme: anahtarlar büyük/küçük harfe duyarsız eşleşir.</summary>
    public static JsonObject Strip(JsonObject values, IReadOnlySet<string> closedKeys)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(closedKeys);
        if (closedKeys.Count == 0)
        {
            return values;
        }

        HashSet<string> closed = new(closedKeys, StringComparer.OrdinalIgnoreCase);
        if (!values.Any(p => closed.Contains(p.Key)))
        {
            return values;
        }

        JsonObject kept = new();
        foreach (KeyValuePair<string, JsonNode?> pair in values)
        {
            if (!closed.Contains(pair.Key))
            {
                kept[pair.Key] = pair.Value?.DeepClone();
            }
        }

        return kept;
    }
}
