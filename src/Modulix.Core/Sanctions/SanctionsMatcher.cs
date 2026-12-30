using System.Security.Cryptography;
using System.Text;
using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions;

/// <summary>Dizine giren liste kaydı.</summary>
public sealed record SanctionsIndexEntry(SanctionsSource Source, ParsedSanctionsEntry Entry);

/// <summary>Olası eşleşme: kayıt, dayanak, eşleşen ad, puan ve kaydın parmak izi.</summary>
public sealed record SanctionsCandidate(
    SanctionsSource Source,
    ParsedSanctionsEntry Entry,
    SanctionsMatchKind MatchKind,
    string MatchedName,
    double Score,
    string EntryFingerprint);

/// <summary>Eşleşmeye esas alanların parmak izi; değişmedikçe verilmiş karar korunur.</summary>
public static class SanctionsFingerprints
{
    public static string ForEntry(ParsedSanctionsEntry entry)
    {
        IEnumerable<string> names = entry.Aliases.Prepend(entry.PrimaryName)
            .Select(SanctionsNameNormalizer.Fold).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        IEnumerable<string> identifiers = entry.Identifiers
            .Select(i => $"{(int)i.Type}:{SanctionsNameNormalizer.Fold(i.Value).Replace(" ", string.Empty)}")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return Hash($"{(int)entry.Kind}\n{string.Join('|', names)}\n{string.Join('|', identifiers)}");
    }

    public static string ForSubject(string name, string? taxNumber, string? imo = null) =>
        Hash($"{SanctionsNameNormalizer.Fold(name)}\n{SanctionsNameNormalizer.NormalizeIdentifier(taxNumber)}\n{SanctionsNameNormalizer.NormalizeImo(imo)}");

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

/// <summary>
/// Bellek içi eşleyici: trigram ters diziniyle aday seçer, sırasız belirteç eşleme ve belirteç başına Jaro-Winkler ile puanlar.
/// Tek ayırt edici belirteçli ad yalnız tam eşleşir. Kurulduktan sonra değişmez; iş parçacıkları arasında paylaşılabilir.
/// </summary>
public sealed class SanctionsMatcher
{
    /// <summary>Eşleme kuralı değişince artırılır: liste damgasına girer ve taraflar yeniden taranır.</summary>
    public const int AlgorithmVersion = 1;

    public const double Threshold = 0.88;

    private const double TokenFloor = 0.85;

    private const double MissingTokenFactor = 0.92;

    private const double CandidateShare = 0.25;

    private readonly List<(SanctionsIndexEntry Item, string Fingerprint)> _entries = [];

    private readonly List<(int Entry, string Text, bool IsAlias, SanctionsName Name)> _names = [];

    private readonly Dictionary<string, List<int>> _trigrams = new(StringComparer.Ordinal);

    private readonly Dictionary<string, List<int>> _taxNumbers = new(StringComparer.Ordinal);

    private readonly Dictionary<string, List<int>> _imos = new(StringComparer.Ordinal);

    public SanctionsMatcher(IEnumerable<SanctionsIndexEntry> entries)
    {
        foreach (SanctionsIndexEntry item in entries)
        {
            int entryIndex = _entries.Count;
            _entries.Add((item, SanctionsFingerprints.ForEntry(item.Entry)));
            AddName(entryIndex, item.Entry.PrimaryName, false);
            foreach (string alias in item.Entry.Aliases)
            {
                AddName(entryIndex, alias, true);
            }

            foreach (SanctionsIdentifier identifier in item.Entry.Identifiers)
            {
                if (identifier.Type == SanctionsIdentifierType.Imo)
                {
                    Add(_imos, SanctionsNameNormalizer.NormalizeImo(identifier.Value), entryIndex);
                }
                else if (identifier.Type is SanctionsIdentifierType.TaxNumber
                    or SanctionsIdentifierType.NationalId or SanctionsIdentifierType.Registration)
                {
                    Add(_taxNumbers, SanctionsNameNormalizer.NormalizeIdentifier(identifier.Value), entryIndex);
                }
            }
        }
    }

    /// <summary>Kayıt başına en güçlü tek aday; kimlik eşleşmesi addan önce gelir. Sonuç puana göre azalan sıradadır.</summary>
    public IReadOnlyList<SanctionsCandidate> Match(SanctionsScreeningQuery query)
    {
        Dictionary<int, (SanctionsMatchKind Kind, string Text, double Score)> best = [];
        AddIdentifierMatches(best, _imos, SanctionsNameNormalizer.NormalizeImo(query.Imo), SanctionsMatchKind.Imo);
        AddIdentifierMatches(best, _taxNumbers, SanctionsNameNormalizer.NormalizeIdentifier(query.TaxNumber), SanctionsMatchKind.TaxNumber);

        SanctionsName name = SanctionsNameNormalizer.Normalize(query.Name);
        foreach (int nameIndex in Candidates(name))
        {
            (int entry, string text, bool isAlias, SanctionsName listed) = _names[nameIndex];
            if (!Compatible(query.Kind, _entries[entry].Item.Entry.Kind))
            {
                continue;
            }

            double score = Score(name, listed);
            if (score >= Threshold && (!best.TryGetValue(entry, out (SanctionsMatchKind Kind, string Text, double Score) current) || score > current.Score))
            {
                best[entry] = (isAlias ? SanctionsMatchKind.Alias : SanctionsMatchKind.Name, text, score);
            }
        }

        return
        [
            .. best
                .OrderByDescending(p => p.Value.Score).ThenBy(p => p.Key)
                .Select(p => new SanctionsCandidate(
                    _entries[p.Key].Item.Source, _entries[p.Key].Item.Entry, p.Value.Kind, p.Value.Text, p.Value.Score, _entries[p.Key].Fingerprint)),
        ];
    }

    /// <summary>Jaro-Winkler benzerliği (0-1).</summary>
    public static double JaroWinkler(string first, string second)
    {
        if (first == second)
        {
            return 1;
        }

        int window = Math.Max((Math.Max(first.Length, second.Length) / 2) - 1, 0);
        bool[] firstMatched = new bool[first.Length];
        bool[] secondMatched = new bool[second.Length];
        int matches = 0;
        for (int i = 0; i < first.Length; i++)
        {
            for (int j = Math.Max(0, i - window); j < Math.Min(second.Length, i + window + 1); j++)
            {
                if (!secondMatched[j] && first[i] == second[j])
                {
                    firstMatched[i] = secondMatched[j] = true;
                    matches++;
                    break;
                }
            }
        }

        if (matches == 0)
        {
            return 0;
        }

        int transpositions = 0;
        for (int i = 0, j = 0; i < first.Length; i++)
        {
            if (!firstMatched[i])
            {
                continue;
            }

            while (!secondMatched[j])
            {
                j++;
            }

            if (first[i] != second[j++])
            {
                transpositions++;
            }
        }

        double m = matches;
        double jaro = ((m / first.Length) + (m / second.Length) + ((m - (transpositions / 2.0)) / m)) / 3;
        int prefix = 0;
        while (prefix < Math.Min(4, Math.Min(first.Length, second.Length)) && first[prefix] == second[prefix])
        {
            prefix++;
        }

        return jaro + (prefix * 0.1 * (1 - jaro));
    }

    private static double Score(SanctionsName query, SanctionsName listed)
    {
        if (query.Core.Count == 0 || listed.Core.Count == 0)
        {
            return 0;
        }

        if (query.Core.SequenceEqual(listed.Core, StringComparer.Ordinal))
        {
            return 1;
        }

        if (query.Significant.Count < 2 || listed.Significant.Count < 2)
        {
            return 0;
        }

        (IReadOnlyList<string> shorter, IReadOnlyList<string> longer) = query.Significant.Count <= listed.Significant.Count
            ? (query.Significant, listed.Significant)
            : (listed.Significant, query.Significant);

        // Bir tarafta tek fazla belirteç (ikinci ad) hoş görülür; daha fazlası eşleşme sayılmaz.
        if (longer.Count - shorter.Count > 1)
        {
            return 0;
        }

        bool[] used = new bool[longer.Count];
        double total = 0;
        foreach (string token in shorter)
        {
            int bestIndex = -1;
            double bestScore = 0;
            for (int i = 0; i < longer.Count; i++)
            {
                // Üç ve daha kısa belirteçte benzerlik yanıltır: yalnız aynısı sayılır.
                double score = used[i] ? 0
                    : token == longer[i] ? 1
                    : Math.Min(token.Length, longer[i].Length) <= 3 ? 0
                    : JaroWinkler(token, longer[i]);
                if (score > bestScore)
                {
                    (bestIndex, bestScore) = (i, score);
                }
            }

            if (bestScore < TokenFloor)
            {
                return 0;
            }

            used[bestIndex] = true;
            total += bestScore;
        }

        double average = total / shorter.Count;
        return longer.Count == shorter.Count ? average : average * MissingTokenFactor;
    }

    private static bool Compatible(SanctionsEntryKind? query, SanctionsEntryKind listed) => query switch
    {
        SanctionsEntryKind.Vessel => listed != SanctionsEntryKind.Person,
        SanctionsEntryKind.Person => listed is not (SanctionsEntryKind.Vessel or SanctionsEntryKind.Aircraft),
        _ => true,
    };

    private static IEnumerable<string> Trigrams(IReadOnlyList<string> tokens)
    {
        HashSet<string> result = new(StringComparer.Ordinal);
        foreach (string token in tokens)
        {
            string padded = $"^{token}$";
            for (int i = 0; i + 3 <= padded.Length; i++)
            {
                result.Add(padded.Substring(i, 3));
            }
        }

        return result;
    }

    private static void Add(Dictionary<string, List<int>> index, string? key, int value)
    {
        if (key is null)
        {
            return;
        }

        if (!index.TryGetValue(key, out List<int>? values))
        {
            index[key] = values = [];
        }

        values.Add(value);
    }

    private void AddName(int entry, string text, bool isAlias)
    {
        SanctionsName name = SanctionsNameNormalizer.Normalize(text);
        if (name.Core.Count == 0)
        {
            return;
        }

        int index = _names.Count;
        _names.Add((entry, text, isAlias, name));
        foreach (string trigram in Trigrams(name.Core))
        {
            Add(_trigrams, trigram, index);
        }
    }

    private IEnumerable<int> Candidates(SanctionsName query)
    {
        List<string> trigrams = [.. Trigrams(query.Significant.Count > 0 ? query.Significant : query.Core)];
        Dictionary<int, int> shared = [];
        foreach (string trigram in trigrams)
        {
            if (!_trigrams.TryGetValue(trigram, out List<int>? names))
            {
                continue;
            }

            foreach (int name in names)
            {
                shared[name] = shared.GetValueOrDefault(name) + 1;
            }
        }

        int minimum = Math.Max(1, (int)(trigrams.Count * CandidateShare));
        return shared.Where(p => p.Value >= minimum).Select(p => p.Key).Order();
    }

    private void AddIdentifierMatches(
        Dictionary<int, (SanctionsMatchKind Kind, string Text, double Score)> best,
        Dictionary<string, List<int>> index,
        string? key,
        SanctionsMatchKind kind)
    {
        if (key is null || !index.TryGetValue(key, out List<int>? entries))
        {
            return;
        }

        foreach (int entry in entries)
        {
            best.TryAdd(entry, (kind, _entries[entry].Item.Entry.PrimaryName, 1));
        }
    }
}
