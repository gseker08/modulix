using Modulix.Shared.Lookups;

namespace Modulix.Web.Services;

/// <summary>
/// Liste ekranlarının lookup kimliklerini ada çevirmesi: seçim kutusunun çözümleme ucu (en çok 50'şer kimlik) kullanılır, böylece hedef
/// kaydı okuma izni, hedef modülün açık olması ve kapsam sunucuda uygulanır. Ad dönmeyen kimlik "—" görünür; zaten bilinen kimlik tekrar sorulmaz.
/// </summary>
public static class LookupNames
{
    public static async Task ResolveAsync(ApiClient api, string lookupKey, IEnumerable<Guid> ids, IDictionary<Guid, string> names)
    {
        List<Guid> missing = ids.Distinct().Where(id => !names.ContainsKey(id)).ToList();
        foreach (Guid[] chunk in missing.Chunk(50))
        {
            var resolved = await api.PostAsync<LookupResolveDto>($"/api/lookups/{Uri.EscapeDataString(lookupKey)}/resolve", new ResolveLookupRequest(chunk));
            if (!resolved.IsSuccess)
            {
                // Hedef modül kapalı ya da izin yok: kimlikler "—" kalır, liste yine çizilir.
                foreach (Guid id in chunk)
                {
                    names[id] = "—";
                }

                continue;
            }

            foreach (LookupItemDto item in resolved.Value?.Items ?? [])
            {
                names[item.Id] = item.Label ?? "—";
            }
        }
    }

    public static string NameOf(IReadOnlyDictionary<Guid, string> names, Guid? id) =>
        id is { } key && names.TryGetValue(key, out var name) ? name : "—";
}
