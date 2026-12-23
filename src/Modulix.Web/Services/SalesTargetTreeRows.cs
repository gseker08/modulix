using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Hedef ağacının ekran satırı: düğüm, girinti derinliği ve alt düğümü olup olmadığı.</summary>
public sealed record SalesTargetTreeRow(SalesTargetTreeNodeDto Node, int Depth, string Key, bool HasChildren, bool Expanded);

/// <summary>
/// Hedef hiyerarşisi ekranının saf kuralları (hesap sunucudadır; burada yalnızca düzleştirme, oran ve etiket vardır).
/// Bilinmeyen ölçüt, düğüm türü ya da uyarı kodu ekranı bozmaz.
/// </summary>
public static class SalesTargetTreeRows
{
    /// <summary>Düğüm kimliği: aynı türde birden çok düğüm olabileceği için üst yolla birlikte kurulur.</summary>
    public static string KeyOf(string parentKey, SalesTargetTreeNodeDto node) => $"{parentKey}/{node.Kind}:{node.Id?.ToString("N") ?? "-"}";

    // Uygulamadaki diğer para birimi girişlerinin önerdiği kodlar.
    private static readonly string[] CommonCurrencies = ["TRY", "EUR", "USD", "GBP"];

    /// <summary>Para birimi seçenekleri (ağaç süzgeci) ve önerileri (hedef formu, serbest giriş): yaygın kodlar ve verilenler (firma para birimi, kayıtlı ya da seçili değer); yinelenmez.</summary>
    public static IReadOnlyList<string> CurrencyOptions(params IEnumerable<string?> extra) =>
    [
        .. CommonCurrencies.Concat(extra.Select(c => c?.Trim().ToUpperInvariant() ?? string.Empty))
            .Where(c => c.Length > 0).Distinct(StringComparer.Ordinal),
    ];

    /// <summary>Ağacı görünür sıraya düzleştirir; daraltılmış düğümün altı gelmez. Kök varsayılan olarak açıktır.</summary>
    public static IReadOnlyList<SalesTargetTreeRow> Flatten(SalesTargetTreeNodeDto root, ISet<string> collapsed)
    {
        var rows = new List<SalesTargetTreeRow>();
        Add(rows, root, string.Empty, 0, collapsed);
        return rows;
    }

    private static void Add(List<SalesTargetTreeRow> rows, SalesTargetTreeNodeDto node, string parentKey, int depth, ISet<string> collapsed)
    {
        var key = KeyOf(parentKey, node);
        var hasChildren = node.Children.Count > 0;
        var expanded = hasChildren && !collapsed.Contains(key);
        rows.Add(new SalesTargetTreeRow(node, depth, key, hasChildren, expanded));
        if (!expanded)
        {
            return;
        }

        foreach (SalesTargetTreeNodeDto child in node.Children)
        {
            Add(rows, child, key, depth + 1, collapsed);
        }
    }

    /// <summary>Düğümün seçili ölçüt satırı; ölçüt yoksa (eski sunucu, yeni ölçüt) null.</summary>
    public static SalesTargetTreeMetricDto? MetricOf(SalesTargetTreeNodeDto node, string metric) =>
        node.Metrics.FirstOrDefault(m => m.Metric == metric);

    /// <summary>Gerçekleşenin hedefe oranı (yüzde); hedef ya da gerçekleşen yoksa ya da hedef sıfırsa null.</summary>
    public static decimal? Attainment(SalesTargetTreeMetricDto? metric) =>
        metric is { Target: { } target, Actual: { } actual } && target > 0m ? actual * 100m / target : null;

    /// <summary>Devam edenin (açık fırsatlardan beklenen) hedefe oranı (yüzde); hedef ya da değer yoksa ya da hedef sıfırsa null.</summary>
    public static decimal? ExpectedShare(SalesTargetTreeMetricDto? metric) =>
        metric is { Target: { } target, ExpectedOpen: { } expected } && target > 0m ? expected * 100m / target : null;

    /// <summary>İlerleme çubuğu değeri 0–100 arasına sıkıştırılır (aşım çubuğu taşırmaz).</summary>
    public static decimal BarValue(decimal? attainment) => attainment is { } v ? Math.Min(100m, Math.Max(0m, v)) : 0m;

    /// <summary>Satır uyarısı rozet anahtarları (<c>crm.salesTargets.tree.badge.*</c> son bölümü); bilinmeyen uyarı kodu atlanır.</summary>
    public static IReadOnlyList<string> RowBadges(SalesTargetTreeMetricDto? metric)
    {
        var badges = new List<string>();
        if (metric is null)
        {
            return badges;
        }

        switch (metric.Warning)
        {
            case SalesTargetTreeWarnings.ChildrenExceed:
                badges.Add("exceed");
                break;
            case SalesTargetTreeWarnings.ChildrenShort:
                badges.Add("short");
                break;
        }

        if (metric.ChildrenMixedCurrency)
        {
            badges.Add("mixed");
        }

        return badges;
    }

    /// <summary>Ağaç düzeyi uyarı kodunun sözlük anahtarı; bilinmeyen kod için null.</summary>
    public static string? TreeWarningKey(string warning) => warning switch
    {
        "PartialScope" => "crm.sales-tree.warn.partial-scope",
        "Truncated" => "crm.sales-tree.warn.truncated",
        "IncompleteAmounts" => "crm.sales-tree.warn.incomplete-amounts",
        _ => null,
    };

    /// <summary>Düğüm adı: sunucudan gelen ad; yoksa türüne göre sözlük metni.</summary>
    public static string NodeName(SalesTargetTreeNodeDto node) => node.Kind switch
    {
        SalesTargetTreeNodeKinds.Tenant => string.IsNullOrWhiteSpace(node.Name) ? Texts.Get("crm.sales-scope.tenant") : node.Name,
        SalesTargetTreeNodeKinds.Unteamed => Texts.Get("crm.sales-tree.unteamed"),
        SalesTargetTreeNodeKinds.DeletedTeam => Texts.Get("crm.sales-tree.deleted-team"),
        SalesTargetTreeNodeKinds.User => string.IsNullOrWhiteSpace(node.Name) ? Texts.Get("crm.sales-tree.unknown-user") : node.Name,
        _ => string.IsNullOrWhiteSpace(node.Name) ? "—" : node.Name,
    };

    /// <summary>Kapsam sütunu metni; bilinmeyen düğüm türü ham anahtarla gösterilir.</summary>
    public static string ScopeText(string kind) => kind switch
    {
        SalesTargetTreeNodeKinds.Tenant => Texts.Get("crm.sales-scope.tenant"),
        SalesTargetTreeNodeKinds.Team or SalesTargetTreeNodeKinds.DeletedTeam or SalesTargetTreeNodeKinds.Unteamed => Texts.Get("crm.sales-scope.team"),
        SalesTargetTreeNodeKinds.User => Texts.Get("crm.sales-scope.user"),
        _ => kind,
    };

    /// <summary>Değer metni: tutar ölçütünde para birimiyle, adet ölçütünde tam sayı; değer yoksa tire.</summary>
    public static string ValueText(string metric, decimal? value, string? currency)
    {
        if (value is not { } v)
        {
            return "—";
        }

        return SalesTargetMetrics.IsAmount(metric) && currency is { Length: > 0 }
            ? CrmLabels.Amount(v, currency)
            : v.ToString("N0", Regional.Numbers);
    }

    /// <summary>Ölçüt seçicisi etiketi: tutar ölçütünde para birimi eklenir ("Kazanılan tutar (TRY)").</summary>
    public static string MetricOption(string metric, string currency) =>
        SalesTargetMetrics.IsAmount(metric) ? $"{SalesLabels.Metric(metric)} ({currency})" : SalesLabels.Metric(metric);

    /// <summary>Hedef formunda hangi kapsam alanı görünür: Team → ekip seçici, User → kullanıcı seçici, diğer → yok.</summary>
    public static bool NeedsTeam(string scope) => scope == SalesTargetScopes.Team;

    public static bool NeedsUser(string scope) => scope == SalesTargetScopes.User;
}
