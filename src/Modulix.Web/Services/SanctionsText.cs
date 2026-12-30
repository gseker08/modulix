using System.Globalization;
using Modulix.Shared.Sanctions;

namespace Modulix.Web.Services;

/// <summary>
/// Yaptırım taraması ekranlarının (Yönetim > Yaptırım taraması, inceleme ve ad tarama pencereleri, firma kartı) etiketleri, rozetleri ve
/// sorgu adresleri (ADR-0085). Sonuç her zaman "olası eşleşme"dir; hüküm kullanıcınındır. Yetkiyi sunucu denetler.
/// </summary>
public static class SanctionsText
{
    public const string PageRoute = "yonetim/yaptirim-taramasi";

    public const string TabPending = "bekleyen";
    public const string TabDecided = "karar";
    public const string TabLists = "listeler";

    public static IReadOnlyList<string> Sources { get; } = ["masak", "ofac", "eu", "un"];

    public static IReadOnlyList<string> ScreenKinds { get; } = ["person", "organization", "vessel"];

    public static string MatchesUrl(string status, string search, string source, Guid? partyId, int page, int pageSize)
    {
        string url = $"/api/sanctions/matches?status={status}&page={page.ToString(CultureInfo.InvariantCulture)}&pageSize={pageSize.ToString(CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            url += $"&search={Uri.EscapeDataString(search.Trim())}";
        }

        if (source.Length > 0)
        {
            url += $"&source={source}";
        }

        if (partyId is { } party)
        {
            url += $"&partyId={party}";
        }

        return url;
    }

    public static string SourceName(string source) => source switch
    {
        "masak" => Texts.Get("sanctions.ui.source.masak"),
        "ofac" => Texts.Get("sanctions.ui.source.ofac"),
        "eu" => Texts.Get("sanctions.ui.source.eu"),
        "un" => Texts.Get("sanctions.ui.source.un"),
        _ => source,
    };

    public static string SourceScope(string source) => source switch
    {
        "masak" => Texts.Get("sanctions.ui.scope.masak"),
        "ofac" => Texts.Get("sanctions.ui.scope.ofac"),
        "eu" => Texts.Get("sanctions.ui.scope.eu"),
        "un" => Texts.Get("sanctions.ui.scope.un"),
        _ => "—",
    };

    public static string PartyKindName(string? kind) => kind switch
    {
        "organization" => Texts.Get("sanctions.ui.party.organization"),
        "individual" => Texts.Get("sanctions.ui.party.individual"),
        _ => "—",
    };

    public static string ScreenKindName(string kind) => kind switch
    {
        "person" => Texts.Get("sanctions.ui.kind.person"),
        "organization" => Texts.Get("sanctions.ui.kind.organization"),
        "vessel" => Texts.Get("sanctions.ui.kind.vessel"),
        _ => Texts.Get("sanctions.ui.kind.all"),
    };

    public static string StatusName(string status) => status switch
    {
        SanctionsMatchStatuses.Pending => Texts.Get("sanctions.ui.status.pending"),
        SanctionsMatchStatuses.Confirmed => Texts.Get("sanctions.ui.status.confirmed"),
        SanctionsMatchStatuses.FalsePositive => Texts.Get("sanctions.ui.status.falsePositive"),
        SanctionsMatchStatuses.Delisted => Texts.Get("sanctions.ui.status.delisted"),
        SanctionsMatchStatuses.Obsolete => Texts.Get("sanctions.ui.status.obsolete"),
        _ => status,
    };

    public static string StatusBadge(string status) => status switch
    {
        SanctionsMatchStatuses.Pending => "stage-onhold",
        SanctionsMatchStatuses.Confirmed => "stage-lost",
        SanctionsMatchStatuses.FalsePositive => "stage-won",
        _ => "stage-lead",
    };

    /// <summary>"Ad benzerliği %96" / "Diğer ad üzerinden (%96)" / "Vergi no aynı" / "IMO no aynı".</summary>
    public static string MatchText(string matchKind, double score)
    {
        // Yuvarlama yukarı çekmez: %99,6 benzerlik "aynı" gibi görünmesin.
        int percent = (int)Math.Floor((score * 100) + 0.0001);
        return matchKind switch
        {
            "taxNumber" => Texts.Get("sanctions.ui.match.taxNumber"),
            "imo" => Texts.Get("sanctions.ui.match.imo"),
            "alias" => Texts.Get("sanctions.ui.match.alias", percent),
            _ => Texts.Get("sanctions.ui.match.name", percent),
        };
    }

    public static string Date(DateTimeOffset? value) =>
        value is { } moment ? Regional.ToTenant(moment).ToString(Regional.DatePattern, CultureInfo.InvariantCulture) : "—";

    /// <summary>Listeler sekmesindeki durum rozeti. Yüklenmiş liste, son başarılı alım eskise de taramada kullanılmaya devam eder.</summary>
    public static (string Text, string Badge) ListState(SanctionsListStatusDto list, DateTimeOffset now)
    {
        if (list.VersionId is null)
        {
            return list.LastErrorCode is null
                ? (Texts.Get("sanctions.ui.list.notLoaded"), "stage-lead")
                : (Texts.Get("sanctions.ui.list.failed"), "stage-lost");
        }

        int days = (list.LastSuccessAt ?? list.FetchedAt) is { } last
            ? (Regional.ToTenant(now).Date - Regional.ToTenant(last).Date).Days
            : 0;

        // Alım günlüktür: hata yoksa bir günlük gecikme olağandır.
        if (days >= 2 || (days >= 1 && list.LastErrorCode is not null))
        {
            return (Texts.Get("sanctions.ui.list.stale", days), "stage-lost");
        }

        return list.LastErrorCode is null
            ? (Texts.Get("sanctions.ui.list.current"), "stage-won")
            : (Texts.Get("sanctions.ui.list.lastFailed"), "stage-lost");
    }
}
