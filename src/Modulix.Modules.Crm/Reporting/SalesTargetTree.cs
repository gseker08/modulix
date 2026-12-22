using System.Globalization;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Reporting;

/// <summary>Ağaç hesabının hedef girdisi (dönemle kesişen hedef kaydı; kayıt boru hattı dışında okunmaz, yalnızca hedef tablosundan gelir).</summary>
public sealed record TreeTarget(string Metric, string ScopeType, Guid? UserId, Guid? TeamId, string? Currency, DateOnly Start, DateOnly End, decimal Value);

/// <summary>Bir ölçütün kullanıcı bazında gerçekleşeni. <see cref="Total"/> sahibi olmayan kayıtları da içerir (yalnız firma düğümünde görünür).</summary>
public sealed record MetricActuals(IReadOnlyDictionary<Guid, decimal> ByUser, decimal Total);

/// <param name="UserNames">Etkin üyelerin görünen adları; sözlükte olmayan kullanıcının adı boş kalır.</param>
/// <param name="ExistingTeams">Firmanın bugünkü ekipleri (kimlik → ad); hedefi olup burada olmayan ekip "silinmiş ekip" düğümüdür.</param>
/// <param name="UserTeams">Kullanıcının birincil ekibi; ekibi olmayan kullanıcı "Ekipsiz" düğümüne düşer.</param>
/// <param name="Actuals">Ölçüt → gerçekleşen. Sözlükte olmayan ölçütün gerçekleşeni hesaplanamamıştır (izin yok, tutar izni yok ya da okuma hatası) ve boş gösterilir.</param>
public sealed record TreeInput(
    ReportPeriod Period,
    string ReportingCurrency,
    IReadOnlyList<TreeTarget> Targets,
    IReadOnlyDictionary<Guid, string> ExistingTeams,
    IReadOnlyDictionary<Guid, Guid> UserTeams,
    IReadOnlyDictionary<Guid, string> UserNames,
    IReadOnlyDictionary<string, MetricActuals> Actuals)
{
    /// <summary>Ölçüt → devam eden (açık fırsatlardan dönemde beklenen). Yalnız kazanılan tutar ve adet ölçütlerinde bulunur; sözlükte olmayan ölçütte boş gösterilir.</summary>
    public IReadOnlyDictionary<string, MetricActuals> Expected { get; init; } = new Dictionary<string, MetricActuals>();
}

public static class TreeNodeKind
{
    public const string Tenant = "Tenant";
    public const string Team = "Team";
    public const string User = "User";
    public const string Unteamed = "Unteamed";
    public const string DeletedTeam = "DeletedTeam";
}

public static class TreeWarning
{
    /// <summary>Alt hedeflerin toplamı üst hedefi aşıyor.</summary>
    public const string ChildrenExceed = "ChildrenExceed";

    /// <summary>Alt hedeflerin toplamı üst hedefin altında kalıyor.</summary>
    public const string ChildrenShort = "ChildrenShort";
}

/// <param name="Target">Düğümün kendi hedefi (dönemi tam kaplayan dilimlerin toplamı); yoksa boş.</param>
/// <param name="Problem">Hedef çözülemediyse nedeni (dönemi kaplamayan dilimler gibi).</param>
/// <param name="Actual">Gerçekleşen; hesaplanamadıysa ya da tutar ölçütünün para birimi raporlama para biriminden farklıysa boş.</param>
/// <param name="ChildTotal">Alt düğümlerin katkı toplamı (aynı para biriminde); alt hedef yoksa boş. Katkı: alt düğümün kendi hedefi, yoksa kendi alt toplamı.</param>
/// <param name="ChildrenMixedCurrency">Altta aynı tutar ölçütü için başka para biriminde hedef var; o hedefler toplanmaz.</param>
/// <param name="Difference">Uyarı varsa aşım ya da eksik tutarı (mutlak).</param>
/// <param name="ExpectedOpen">Devam eden: açık fırsatlardan dönemde beklenen (<c>SalesMetrics</c> ExpectedOpen kartı); yalnız kazanılan tutar/adet ölçütünde dolu, ekip ve firmada altındakilerin toplamı.</param>
public sealed record TreeMetric(
    string Metric, string? Currency, decimal? Target, string? Problem, decimal? Actual, decimal? ChildTotal, bool ChildrenMixedCurrency, string? Warning, decimal? Difference,
    decimal? ExpectedOpen = null);

public sealed record TreeNode(string Kind, Guid? Id, string? Name, IReadOnlyList<TreeMetric> Metrics, IReadOnlyList<TreeNode> Children);

/// <summary>
/// Hedef hiyerarşisi (saf işlev): firma &gt; ekipler &gt; kullanıcılar. Ebeveyn ilişkisi hesaplanır (kişi → birincil ekip → firma; ekipsiz kişi "Ekipsiz" düğümü altında).
/// Üst hedef kendi değeridir, alt toplam yalnız gösterilir; aşım ve altında kalma uyarıdır, engel değildir. Farklı para birimindeki hedefler toplanmaz.
/// Gerçekleşen yalnız ölçütün <see cref="TreeInput.Actuals"/> kaydı varsa gösterilir; ekip gerçekleşeni üyelerin toplamıdır.
/// </summary>
public static class SalesTargetTree
{
    private static readonly StringComparer NameOrder = StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), ignoreCase: true);

    private sealed record Built(TreeNode Node, Dictionary<(string Metric, string? Currency), decimal> Effective);

    public static TreeNode Build(TreeInput input)
    {
        var series = input.Targets.Select(t => (t.Metric, t.Currency)).Distinct()
            .OrderBy(s => Array.IndexOf([.. TargetMetric.All], s.Metric)).ThenBy(s => s.Currency, StringComparer.Ordinal).ToList();

        // Düğümde yer alacak kullanıcılar: kullanıcı hedefi olanlar ve gerçekleşeni sıfırdan farklı olanlar.
        var users = input.Targets.Where(t => t.ScopeType == TargetScope.User && t.UserId is not null).Select(t => t.UserId!.Value)
            .Concat(input.Actuals.Values.Concat(input.Expected.Values).SelectMany(a => a.ByUser.Where(kv => kv.Value != 0m).Select(kv => kv.Key)))
            .Distinct().ToList();

        var teamIds = input.Targets.Where(t => t.ScopeType == TargetScope.Team && t.TeamId is not null).Select(t => t.TeamId!.Value)
            .Concat(users.Where(input.UserTeams.ContainsKey).Select(u => input.UserTeams[u])).Distinct().ToList();

        Built UserNode(Guid user) => Make(
            input, series, TreeNodeKind.User, user, input.UserNames.GetValueOrDefault(user), t => t.ScopeType == TargetScope.User && t.UserId == user, [],
            (src, m) => src.TryGetValue(m, out var a) ? a.ByUser.GetValueOrDefault(user) : null);

        List<Built> UsersOf(IEnumerable<Guid> ids) =>
            [.. ids.Select(UserNode).OrderBy(b => b.Node.Name ?? string.Empty, NameOrder).ThenBy(b => b.Node.Id)];

        var teams = new List<Built>();
        foreach (var team in teamIds)
        {
            var exists = input.ExistingTeams.TryGetValue(team, out var name);
            var members = UsersOf(users.Where(u => input.UserTeams.TryGetValue(u, out var t) && t == team));
            teams.Add(Make(
                input, series, exists ? TreeNodeKind.Team : TreeNodeKind.DeletedTeam, team, exists ? name : null,
                t => t.ScopeType == TargetScope.Team && t.TeamId == team, members,
                (src, m) => exists && src.TryGetValue(m, out var a) ? members.Sum(b => a.ByUser.GetValueOrDefault(b.Node.Id!.Value)) : null));
        }

        // Ekipsiz: birincil ekibi olmayan kullanıcılar (silinmiş ekibin üyeleri de buraya düşer: rapor kırılımı yalnız var olan ekipleri bilir).
        var unteamedUsers = UsersOf(users.Where(u => !input.UserTeams.ContainsKey(u)));
        var children = teams.OrderBy(b => b.Node.Kind == TreeNodeKind.DeletedTeam).ThenBy(b => b.Node.Name ?? string.Empty, NameOrder).ThenBy(b => b.Node.Id).ToList();
        if (unteamedUsers.Count > 0)
        {
            children.Add(Make(
                input, series, TreeNodeKind.Unteamed, null, null, _ => false, unteamedUsers,
                (src, m) => src.TryGetValue(m, out var a) ? unteamedUsers.Sum(b => a.ByUser.GetValueOrDefault(b.Node.Id!.Value)) : null));
        }

        return Make(
            input, series, TreeNodeKind.Tenant, null, null, t => t.ScopeType == TargetScope.Tenant, children,
            (src, m) => src.TryGetValue(m, out var a) ? a.Total : null).Node;
    }

    private static Built Make(
        TreeInput input, List<(string Metric, string? Currency)> series, string kind, Guid? id, string? name, Func<TreeTarget, bool> own, List<Built> children,
        Func<IReadOnlyDictionary<string, MetricActuals>, string, decimal?> pick)
    {
        var mine = input.Targets.Where(own).ToList();
        var metrics = new List<TreeMetric>();
        var effective = new Dictionary<(string, string?), decimal>();

        foreach (var (metric, currency) in series)
        {
            var slices = mine.Where(t => t.Metric == metric && t.Currency == currency).Select(t => new TargetSlice(t.Start, t.End.AddDays(1), t.Value));
            var resolved = TargetRules.Resolve(slices, input.Period);

            // Alt katkı: çocuğun kendi hedefi, yoksa kendi alt toplamı. Başka para birimindeki katkılar toplanmaz.
            var contributions = children.Where(c => c.Effective.ContainsKey((metric, currency))).Select(c => c.Effective[(metric, currency)]).ToList();
            decimal? childTotal = contributions.Count == 0 ? null : contributions.Sum();
            var mixed = TargetMetric.IsAmount(metric)
                && children.Any(c => c.Effective.Keys.Any(k => k.Metric == metric && k.Currency != currency));

            // Gerçekleşen yalnız raporlama para biriminde okunabilir; farklı para birimli tutar hedefinin gerçekleşeni gösterilmez (kur uydurulmaz).
            decimal? done = TargetMetric.IsAmount(metric) && !string.Equals(currency, input.ReportingCurrency, StringComparison.OrdinalIgnoreCase) ? null : pick(input.Actuals, metric);
            decimal? expected = metric is not (TargetMetric.WonAmount or TargetMetric.WonCount)
                || (TargetMetric.IsAmount(metric) && !string.Equals(currency, input.ReportingCurrency, StringComparison.OrdinalIgnoreCase))
                ? null : pick(input.Expected, metric);

            string? warning = null;
            decimal? difference = null;
            if (resolved.Value is { } target && childTotal is { } total)
            {
                if (total > target)
                {
                    (warning, difference) = (TreeWarning.ChildrenExceed, total - target);
                }
                else if (total < target)
                {
                    (warning, difference) = (TreeWarning.ChildrenShort, target - total);
                }
            }

            if (resolved.Value is not null)
            {
                effective[(metric, currency)] = resolved.Value.Value;
            }
            else if (childTotal is { } sum)
            {
                effective[(metric, currency)] = sum;
            }

            // Hedefi, sorunu, alt toplamı ya da gerçekleşeni olmayan satır gürültüdür.
            if (resolved.Value is not null || resolved.Problem is not null || childTotal is not null || done is not null and not 0m || expected is not null and not 0m)
            {
                metrics.Add(new TreeMetric(metric, currency, resolved.Value, resolved.Problem, done, childTotal, mixed, warning, difference, expected));
            }
        }

        return new Built(new TreeNode(kind, id, name, metrics, [.. children.Select(c => c.Node)]), effective);
    }
}
