using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Taramada kullanılan kuralın bir koşulu: alan, eşleşme biçimi (<see cref="DuplicateRuleMode"/>) ve ilk/son N uzunluğu.</summary>
internal sealed record ScanCondition(string Field, string Mode, int? Length);

/// <summary>Taramada kullanılan yayınlı kural.</summary>
internal sealed record ScanRule(string Name, bool IgnoreEmpty, IReadOnlyList<ScanCondition> Conditions)
{
    /// <summary>Bütün koşulları tam eşleşme olan kural "Kesin" grup üretir; benzerlik, ilk/son N içeren kural "Olası" grup üretir.</summary>
    public bool IsExactOnly => Conditions.All(c => c.Mode == DuplicateRuleMode.Exact);
}

/// <summary>
/// Taranan bir kayıt: alan değerleri (çağıranın görebildiği alanlar) ve iletişim noktası değerleri (firma/kişide e-posta/telefon, normalleştirilmiş kimlik değeri).
/// </summary>
internal sealed record ScanRecord(Guid Id, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, IReadOnlyCollection<string>> Points);

/// <summary>Tarama sınırları (testlerde küçültülebilir).</summary>
internal sealed record ScanLimits(
    int MaxGroups = DuplicateScanLimits.MaxGroups,
    int MaxMembersPerGroup = DuplicateScanLimits.MaxMembersPerGroup,
    long MaxComparisons = 2_000_000,
    int MaxBlockSize = 200)
{
    public static ScanLimits Default { get; } = new();
}

/// <summary>Bulunan grup: gücü, eşleştiren kural adları ve üye kimlikleri (en çok <see cref="ScanLimits.MaxMembersPerGroup"/>).</summary>
internal sealed record ScanGroupResult(string Strength, IReadOnlyList<string> RuleNames, IReadOnlyList<Guid> MemberIds);

/// <summary>Tarama sonucu: gruplar ve kısmilik (sınır aşıldıysa nedenleri).</summary>
internal sealed record ScanOutput(IReadOnlyList<ScanGroupResult> Groups, IReadOnlyList<string> PartialReasons, long Comparisons)
{
    public bool IsPartial => PartialReasons.Count > 0;
}

/// <summary>Kısmi sonuç nedenleri (kararlı kodlar; <see cref="DuplicateScan.PartialReason"/> alanına virgülle yazılır).</summary>
internal static class ScanPartialReasons
{
    public const string BlockTooLarge = "block-too-large";
    public const string ComparisonLimit = "comparison-limit";
    public const string GroupMembersLimit = "group-members-limit";
    public const string GroupLimit = "group-limit";
    public const string TimeLimit = "time-limit";
    public const string RecordLimit = "record-limit";
    public const string ContactPointsUnavailable = "contact-points-unavailable";
    public const string FieldHidden = "field-hidden";
}

/// <summary>
/// Toplu mükerrer taramasının saf algoritması (veritabanı ve boru hattı yok; birim testlenebilir). Kural başına en seçici koşuldan bir engelleme (blocking)
/// anahtarı çıkarılır, yalnızca aynı bloktaki kayıt çiftleri karşılaştırılır (bütün koşullar VE). Eşleşen çiftler birleşim-bulma (union-find) ile
/// bağlantılı bileşenlere (gruplara) toplanır. "Mükerrer değil" işaretli çiftler kenar olarak sayılmaz; çift sırası yalnızca
/// <see cref="DuplicateDismissal.Order"/> ile kurulur. Sınırlar aşılırsa tarama durmaz, sonuç "kısmi" işaretlenir.
/// </summary>
internal static class DuplicateBulkScanner
{
    public static ScanOutput Scan(
        string entityType,
        IReadOnlyList<ScanRule> rules,
        IReadOnlyList<ScanRecord> records,
        IReadOnlySet<(Guid Low, Guid High)> dismissed,
        ScanLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        limits ??= ScanLimits.Default;
        int count = records.Count;
        int[] parent = [.. Enumerable.Range(0, count)];
        HashSet<int>?[] ruleIndexes = new HashSet<int>?[count];
        HashSet<string> partial = [];
        long comparisons = 0;
        bool stop = false;

        for (int r = 0; r < rules.Count && !stop; r++)
        {
            ScanRule rule = rules[r];
            if (rule.Conditions.Count == 0)
            {
                continue;
            }

            ScanCondition source = SourceCondition(entityType, rule);
            Dictionary<string, List<int>> blocks = [];
            for (int i = 0; i < count; i++)
            {
                foreach (string key in BlockKeys(entityType, source, records[i]))
                {
                    if (!blocks.TryGetValue(key, out List<int>? list))
                    {
                        list = [];
                        blocks[key] = list;
                    }

                    // Aynı kaydın bir blokta iki kez yer almaması için (çok iletişim noktası aynı değere düşebilir).
                    if (list.Count == 0 || list[^1] != i)
                    {
                        list.Add(i);
                    }
                }
            }

            foreach (List<int> block in blocks.Values)
            {
                if (block.Count < 2)
                {
                    continue;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    partial.Add(ScanPartialReasons.TimeLimit);
                    stop = true;
                    break;
                }

                if (block.Count > limits.MaxBlockSize)
                {
                    partial.Add(ScanPartialReasons.BlockTooLarge);
                    continue;
                }

                for (int x = 0; x < block.Count && !stop; x++)
                {
                    for (int y = x + 1; y < block.Count; y++)
                    {
                        if (++comparisons > limits.MaxComparisons)
                        {
                            partial.Add(ScanPartialReasons.ComparisonLimit);
                            stop = true;
                            break;
                        }

                        ScanRecord a = records[block[x]];
                        ScanRecord b = records[block[y]];
                        if (!PairMatches(entityType, rule, a, b) || dismissed.Contains(DuplicateDismissal.Order(a.Id, b.Id)))
                        {
                            continue;
                        }

                        Union(parent, block[x], block[y]);
                        (ruleIndexes[block[x]] ??= []).Add(r);
                        (ruleIndexes[block[y]] ??= []).Add(r);
                    }
                }
            }
        }

        return new ScanOutput(BuildGroups(rules, records, parent, ruleIndexes, limits, partial), [.. partial], comparisons);
    }

    private static List<ScanGroupResult> BuildGroups(
        IReadOnlyList<ScanRule> rules, IReadOnlyList<ScanRecord> records, int[] parent, HashSet<int>?[] ruleIndexes, ScanLimits limits, HashSet<string> partial)
    {
        Dictionary<int, List<int>> components = [];
        for (int i = 0; i < records.Count; i++)
        {
            if (ruleIndexes[i] is null)
            {
                continue;
            }

            int root = Find(parent, i);
            if (!components.TryGetValue(root, out List<int>? members))
            {
                members = [];
                components[root] = members;
            }

            members.Add(i);
        }

        List<(ScanGroupResult Group, int FullSize)> found = [];
        foreach (List<int> members in components.Values.Where(m => m.Count >= 2))
        {
            SortedSet<int> used = [];
            foreach (int member in members)
            {
                used.UnionWith(ruleIndexes[member]!);
            }

            List<Guid> ids = [.. members.Select(m => records[m].Id).Order()];
            if (ids.Count > limits.MaxMembersPerGroup)
            {
                partial.Add(ScanPartialReasons.GroupMembersLimit);
            }

            string strength = used.All(u => rules[u].IsExactOnly) ? DuplicateGroupStrength.Exact : DuplicateGroupStrength.Possible;
            found.Add((new ScanGroupResult(strength, [.. used.Select(u => rules[u].Name)], [.. ids.Take(limits.MaxMembersPerGroup)]), ids.Count));
        }

        // Kesin gruplar önce, sonra büyük gruplar; eşitlikte ilk üye kimliği (kararlı sıra).
        List<ScanGroupResult> ordered =
        [
            .. found
                .OrderBy(g => g.Group.Strength == DuplicateGroupStrength.Exact ? 0 : 1)
                .ThenByDescending(g => g.FullSize)
                .ThenBy(g => g.Group.MemberIds[0])
                .Select(g => g.Group),
        ];
        if (ordered.Count > limits.MaxGroups)
        {
            partial.Add(ScanPartialReasons.GroupLimit);
            ordered = ordered.GetRange(0, limits.MaxGroups);
        }

        return ordered;
    }

    // Kural başına engelleme koşulu: iletişim noktası tam eşleşmesi, sonra vergi numarası, sonra ilk tam eşleşme; yoksa ilk koşul.
    private static ScanCondition SourceCondition(string entityType, ScanRule rule) =>
        rule.Conditions.FirstOrDefault(c => DuplicateFieldCatalog.IsContactField(entityType, c.Field) && c.Mode == DuplicateRuleMode.Exact)
        ?? rule.Conditions.FirstOrDefault(c => c.Mode == DuplicateRuleMode.Exact && c.Field == "taxNumber")
        ?? rule.Conditions.FirstOrDefault(c => c.Mode == DuplicateRuleMode.Exact)
        ?? rule.Conditions[0];

    private static IEnumerable<string> BlockKeys(string entityType, ScanCondition condition, ScanRecord record)
    {
        if (DuplicateFieldCatalog.IsContactField(entityType, condition.Field))
        {
            return record.Points.TryGetValue(condition.Field, out IReadOnlyCollection<string>? points)
                ? points.Where(p => p.Length > 0).Distinct()
                : [];
        }

        string? value = Value(record, condition.Field);
        if (value is null)
        {
            return [];
        }

        int n = condition.Length ?? 0;
        switch (condition.Mode)
        {
            case DuplicateRuleMode.Exact:
                string exact = DuplicateText.Normalize(condition.Field, value);
                return exact.Length > 0 ? [exact] : [];
            case DuplicateRuleMode.FirstN:
                string head = DuplicateText.Normalize(condition.Field, value);
                return n > 0 && head.Length >= n ? [head[..n]] : [];
            case DuplicateRuleMode.LastN:
                string tail = DuplicateText.Normalize(condition.Field, value);
                return n > 0 && tail.Length >= n ? [tail[^n..]] : [];
            case DuplicateRuleMode.Similar when condition.Field == "name":
                // Benzer ünvan: aynı anahtar ya da biri ötekinin sözcük sınırında başı; ikisi de aynı ilk sözcükle başlar.
                string key = DuplicateRuleEngine.NameKey(value);
                return key.Length >= 3 ? [key.Split(' ')[0]] : [];
            case DuplicateRuleMode.Similar:
                // Kişi adı benzerliği (tek karakter farkı): ilk üç harf blok anahtarıdır; ilk üç harfi farklı çift bulunamaz (bilinen sınır).
                string folded = DuplicateText.Fold(value);
                return folded.Length >= 2 ? [folded[..Math.Min(3, folded.Length)]] : [];
            default:
                return [];
        }
    }

    // Çift eşleşmesi: bütün koşullar VE. Koşul değeri iki kayıttan birinde boşsa bayrak açıkken koşul kuraldan çıkar, kapalıyken kural eşleşmez.
    private static bool PairMatches(string entityType, ScanRule rule, ScanRecord a, ScanRecord b)
    {
        bool matchedAny = false;
        foreach (ScanCondition condition in rule.Conditions)
        {
            bool match;
            bool empty;
            if (DuplicateFieldCatalog.IsContactField(entityType, condition.Field))
            {
                IReadOnlyCollection<string>? left = a.Points.GetValueOrDefault(condition.Field);
                IReadOnlyCollection<string>? right = b.Points.GetValueOrDefault(condition.Field);
                empty = left is not { Count: > 0 } || right is not { Count: > 0 };
                match = !empty && left!.Any(right!.Contains);
            }
            else
            {
                string? left = Value(a, condition.Field);
                string? right = Value(b, condition.Field);
                empty = left is null || right is null;
                match = !empty && ValueMatches(condition, left!, right!);
            }

            if (empty)
            {
                if (rule.IgnoreEmpty)
                {
                    continue;
                }

                return false;
            }

            if (!match)
            {
                return false;
            }

            matchedAny = true;
        }

        return matchedAny;
    }

    private static bool ValueMatches(ScanCondition condition, string a, string b)
    {
        if (condition.Mode == DuplicateRuleMode.Similar)
        {
            return condition.Field == "name"
                ? DuplicateRuleEngine.SimilarNames(DuplicateRuleEngine.NameKey(a), DuplicateRuleEngine.NameKey(b))
                : DuplicateRuleEngine.Close(DuplicateText.Fold(a), DuplicateText.Fold(b));
        }

        string left = DuplicateText.Normalize(condition.Field, a);
        string right = DuplicateText.Normalize(condition.Field, b);
        int n = condition.Length ?? 0;
        return condition.Mode switch
        {
            DuplicateRuleMode.Exact => left.Length > 0 && left == right,
            DuplicateRuleMode.FirstN => n > 0 && left.Length >= n && right.Length >= n && left[..n] == right[..n],
            DuplicateRuleMode.LastN => n > 0 && left.Length >= n && right.Length >= n && left[^n..] == right[^n..],
            _ => false,
        };
    }

    private static string? Value(ScanRecord record, string field) =>
        record.Values.TryGetValue(field, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }

        return x;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int rootA = Find(parent, a);
        int rootB = Find(parent, b);
        if (rootA != rootB)
        {
            parent[rootB] = rootA;
        }
    }
}
