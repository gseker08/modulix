using Modulix.Shared.Access;

namespace Modulix.Web.Services;

/// <summary>"Erişim ve yetkiler" penceresindeki bir izin satırı; <see cref="Roles"/> izni veren rollerin etiketleridir.</summary>
public sealed record AccessRow(string Key, string Name, string ModuleKey, bool Granted, IReadOnlyList<string> Roles);

/// <summary>Bir modülün izinleri ve verilen sayısı.</summary>
public sealed record AccessModule(string Key, string Name, IReadOnlyList<AccessRow> Rows)
{
    public int GrantedCount => Rows.Count(r => r.Granted);

    public int Total => Rows.Count;
}

/// <summary>
/// Kullanıcının izinlerinin modül kartları ve salt okunur pencere için gruplanması ve süzülmesi (kullanıcı detayı → Erişim).
/// Sıra rol ekranındaki izinlerle aynıdır: yönetim (core) modülü en sonda, diğerleri API sırasında.
/// </summary>
public static class AccessOverview
{
    /// <param name="grantedBy">Verilen izin anahtarı → veren rol etiketleri. Yönetici ise bütün izinler verilmiş sayılır.</param>
    /// <param name="coreName">Yönetim (core) modülünün görünen adı.</param>
    public static IReadOnlyList<AccessModule> Build(
        IReadOnlyList<PermissionDto> assignable,
        IReadOnlyDictionary<string, IReadOnlyList<string>> grantedBy,
        bool isAdministrator,
        string coreName) =>
        assignable
            .GroupBy(p => p.ModuleKey)
            .OrderBy(g => g.Key == CoreAccess.ModuleKey)
            .Select(g => new AccessModule(
                g.Key,
                g.Key == CoreAccess.ModuleKey ? coreName : g.First().ModuleName,
                g.Select(p => new AccessRow(
                    p.Key,
                    p.DisplayName,
                    p.ModuleKey,
                    isAdministrator || grantedBy.ContainsKey(p.Key),
                    grantedBy.TryGetValue(p.Key, out IReadOnlyList<string>? roles) ? roles : [])).ToList()))
            .ToList();

    /// <summary>Modül kartları (<c>ModuleCards</c>): verilen / toplam izin.</summary>
    public static IReadOnlyList<SectionSummary> Summaries(IReadOnlyList<AccessModule> modules) =>
        modules.Select(m => new SectionSummary(m.Key, m.Name, m.GrantedCount, m.Total)).ToList();

    /// <summary>Arama (izin adında; büyük/küçük harfe duyarsız), modül ve "yalnızca verilenler" süzgecinden geçen modüller; boşalan modül düşer.</summary>
    public static IReadOnlyList<AccessModule> Filter(IReadOnlyList<AccessModule> modules, string? search, string? moduleKey, bool onlyGranted)
    {
        string? term = search?.Trim();
        List<AccessModule> result = [];
        foreach (AccessModule module in modules.Where(m => string.IsNullOrEmpty(moduleKey) || m.Key == moduleKey))
        {
            List<AccessRow> rows = module.Rows
                .Where(r => !onlyGranted || r.Granted)
                .Where(r => string.IsNullOrEmpty(term) || r.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            if (rows.Count > 0)
            {
                result.Add(module with { Rows = rows });
            }
        }

        return result;
    }
}
