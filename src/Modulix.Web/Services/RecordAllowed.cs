using Modulix.Shared.Records;

namespace Modulix.Web.Services;

/// <summary>
/// Kayıtlarda oturum sahibinin güncelleme ve silme izni (<c>GET /api/records/{entityKey}/allowed</c>). Yalnızca düğme görünürlüğü içindir; karar
/// sunucudadır. Bayraklar yüklenemezse (<c>null</c>) ekran bayraksız davranır.
/// </summary>
public static class RecordAllowed
{
    private const int BatchSize = 100;

    public static async Task<IReadOnlyDictionary<Guid, RecordAllowedDto>?> LoadAsync(ApiClient api, string entityKey, IEnumerable<Guid> ids)
    {
        var found = new Dictionary<Guid, RecordAllowedDto>();
        var asked = new HashSet<Guid>();
        foreach (Guid[] batch in ids.Distinct().Chunk(BatchSize))
        {
            var result = await api.GetAsync<List<RecordAllowedDto>>($"/api/records/{entityKey}/allowed?ids={string.Join(',', batch)}");
            if (!result.IsSuccess || result.Value is null)
            {
                return null;
            }

            asked.UnionWith(batch);
            foreach (RecordAllowedDto item in result.Value)
            {
                found[item.Id] = item;
            }
        }

        // Yanıtta olmayan kayıt okunamıyordur: yazma da yoktur.
        foreach (Guid id in asked.Where(id => !found.ContainsKey(id)))
        {
            found[id] = new RecordAllowedDto(id, false, false);
        }

        return found;
    }

    /// <summary>
    /// Sonradan sorulan bayrakları eldekilere ekler (ör. listede olmayan kayıt açılırken). Sorgu yüklenemediyse eldekiler korunur.
    /// </summary>
    public static IReadOnlyDictionary<Guid, RecordAllowedDto>? Merge(
        IReadOnlyDictionary<Guid, RecordAllowedDto>? current, IReadOnlyDictionary<Guid, RecordAllowedDto>? added)
    {
        if (added is null)
        {
            return current;
        }

        var merged = new Dictionary<Guid, RecordAllowedDto>(current ?? new Dictionary<Guid, RecordAllowedDto>());
        foreach ((Guid id, RecordAllowedDto item) in added)
        {
            merged[id] = item;
        }

        return merged;
    }

    /// <summary>Sorulmamış (ya da yüklenememiş) kayıtta bayrak kısıtlamaz.</summary>
    public static bool CanUpdate(IReadOnlyDictionary<Guid, RecordAllowedDto>? flags, Guid id) =>
        flags is null || !flags.TryGetValue(id, out RecordAllowedDto? item) || item.CanUpdate;

    public static bool CanDelete(IReadOnlyDictionary<Guid, RecordAllowedDto>? flags, Guid id) =>
        flags is null || !flags.TryGetValue(id, out RecordAllowedDto? item) || item.CanDelete;
}
