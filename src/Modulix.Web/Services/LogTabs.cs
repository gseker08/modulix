using Modulix.Shared.Access;

namespace Modulix.Web.Services;

/// <summary>"Günlükler" sayfasının bir sekmesi: anahtar, adres parçası, ad ve açan izinler (biri yeter).</summary>
public sealed record LogTab(string Key, string Slug, string TextKey, IReadOnlyList<string> Permissions);

/// <summary>
/// "Günlükler" sayfasının sekmeleri: denetim kaydı, içe aktarmalar ve otomasyon çalışmaları tek menü girdisinde toplanır.
/// Sekmeyi gizlemek yetkilendirme değildir; her panelin kendi kapısı ve sunucu denetimi vardır.
/// </summary>
public static class LogTabs
{
    public const string Route = "yonetim/gunlukler";

    public static readonly LogTab Audit = new("audit", "denetim", "nav.app.admin.audit", [CoreAccess.ReadAudit]);

    public static readonly LogTab Imports = new("imports", "ice-aktarmalar", "nav.app.admin.import-log", [CoreAccess.ReadImports, CoreAccess.RunImports]);

    public static readonly LogTab Automation = new("automation", "otomasyon", "admin.automationRuns.title", [CoreAccess.ReadAutomationLogs]);

    public static readonly IReadOnlyList<LogTab> All = [Audit, Imports, Automation];

    /// <summary>Sayfayı açan izinler (menü girdisi, yönetim kartı ve sayfa kapısı); biri yeter.</summary>
    public static readonly IReadOnlyList<string> Permissions = [.. All.SelectMany(t => t.Permissions)];

    /// <summary>Etkin sekmenin başlık yanındaki eylemleri (panel bileşenleri buraya yazar).</summary>
    public static readonly object ActionsSection = new();

    /// <summary>Kullanıcının izinli olduğu sekmeler, ekran sırasıyla.</summary>
    public static IReadOnlyList<LogTab> Visible(SessionState session) => All.Where(t => session.CanAny(t.Permissions)).ToList();

    /// <summary>Adres parçasının sekmesi; parça yoksa, bilinmiyorsa ya da izinsizse izinli ilk sekme. Hiç izin yoksa <c>null</c>.</summary>
    public static LogTab? Resolve(string? slug, SessionState session)
    {
        IReadOnlyList<LogTab> visible = Visible(session);
        return visible.FirstOrDefault(t => string.Equals(t.Slug, slug, StringComparison.OrdinalIgnoreCase)) ?? visible.FirstOrDefault();
    }

    public static string Href(LogTab tab) => $"{Route}/{tab.Slug}";

    /// <summary>Birleştirmeden önceki ekran adresinin yeni adresi (sorgu dizesi hariç); tanınmayan adres sayfanın köküne gider.</summary>
    public static string LegacyTarget(string relativePath) => relativePath.Split('?', '#')[0].Trim('/').ToLowerInvariant() switch
    {
        "yonetim/denetim" => Href(Audit),
        "yonetim/gunluk" => Href(Imports),
        "yonetim/otomasyon/calismalar" => Href(Automation),
        _ => Route,
    };

    /// <summary>Eski adresin yönleneceği tam adres: yeni sekme ve korunan sorgu dizesi (parça işareti hariç).</summary>
    public static string LegacyHref(string relativePathWithQuery)
    {
        string withoutFragment = relativePathWithQuery.Split('#')[0];
        int queryStart = withoutFragment.IndexOf('?');
        return LegacyTarget(withoutFragment) + (queryStart < 0 ? string.Empty : withoutFragment[queryStart..]);
    }
}
