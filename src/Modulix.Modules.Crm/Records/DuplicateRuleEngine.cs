using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Kuralın isabet ettiği kayıt ve isabet eden kuralların adları.</summary>
internal sealed record DuplicateRuleHit(RecordData Item, IReadOnlyList<string> RuleNames);

/// <summary>Motor sonucu: isabetler ya da boru hattı hatası.</summary>
internal sealed record DuplicateRuleOutcome(IReadOnlyList<DuplicateRuleHit> Hits, RecordError? Error);

/// <summary>
/// Yayınlı kurallarla mükerrer aramasının motoru (ADR-0013 eki). Koşullar VE, kurallar VEYA ile birleşir; sonuç en çok 10 kayıttır.
/// Aday havuzu kuralın en seçici koşuluyla kayıt boru hattından çekilir (en çok 20; kapsam ve alan yetkisi korunur), diğer koşullar ve
/// ilk/son N, benzerlik karşılaştırmaları bellekte yapılır. Kural okuma iç okumadır (kural bir sunucu kararıdır); aday okuma boru hattındadır.
/// </summary>
internal sealed class DuplicateRuleEngine(IModuleData data, IRecordPipeline pipeline)
{
    public const int ResultLimit = 10;
    private const int PoolSize = 20;

    private sealed record LoadedRule(string Name, bool IgnoreEmpty, List<DuplicateRuleCondition> Conditions);

    /// <summary>Türde en az bir yayınlı (koşullu) kural var mı; yoksa çağıran eski sabit davranışı uygular.</summary>
    public async Task<bool> HasPublishedAsync(string entityType, CancellationToken cancellationToken) =>
        (await LoadAsync(entityType, cancellationToken)).Count > 0;

    /// <summary>Toplu tarama için yayınlı kurallar (kural adı, boş değer bayrağı, koşullar); aday arama kuralıyla aynı yükleme ve geçerlilik süzgecinden geçer.</summary>
    public async Task<IReadOnlyList<ScanRule>> LoadScanRulesAsync(string entityType, CancellationToken cancellationToken) =>
        [.. (await LoadAsync(entityType, cancellationToken))
            .Select(r => new ScanRule(r.Name, r.IgnoreEmpty, [.. r.Conditions.Select(c => new ScanCondition(c.Field, c.Mode, c.Length))]))];

    /// <summary>Yayınlı kuralları çalıştırır. <paramref name="input"/> alan anahtarı → girilen değerdir.</summary>
    public async Task<DuplicateRuleOutcome> FindAsync(
        string entityType, IReadOnlyDictionary<string, string?> input, Guid? excludeId, CancellationToken cancellationToken)
    {
        List<LoadedRule> rules = await LoadAsync(entityType, cancellationToken);
        Dictionary<Guid, (RecordData Item, List<string> Names)> hits = [];

        foreach (LoadedRule rule in rules)
        {
            // Boş değerli koşul: bayrak açıksa kuraldan çıkar, kapalıysa kural eşleşme üretmez.
            List<DuplicateRuleCondition> active = [];
            bool skip = false;
            foreach (DuplicateRuleCondition condition in rule.Conditions)
            {
                if (string.IsNullOrWhiteSpace(Value(input, condition.Field)))
                {
                    if (rule.IgnoreEmpty)
                    {
                        continue;
                    }

                    skip = true;
                    break;
                }

                active.Add(condition);
            }

            if (skip || active.Count == 0)
            {
                continue;
            }

            // Ana (süzgeç) koşul: firma/kişide e-posta/telefon kayıt değerinde değil iletişim noktasında aranır, bu yüzden varsa HER ZAMAN o seçilir
            // (diğer koşullar kayıt değerleriyle karşılaştırılır); yoksa vergi numarası, sonra ilk tam eşleşme koşulu.
            DuplicateRuleCondition source =
                active.FirstOrDefault(c => DuplicateFieldCatalog.IsContactField(entityType, c.Field) && c.Mode == DuplicateRuleMode.Exact)
                ?? active.FirstOrDefault(c => c.Mode == DuplicateRuleMode.Exact && c.Field is "taxNumber" or "email" or "phone")
                ?? active[0];
            (RecordQuery query, bool filtered) = PoolQuery(entityType, source, Value(input, source.Field)!);
            RecordResult<RecordPage> pool = await pipeline.QueryAsync(query, cancellationToken);
            if (!pool.IsSuccess)
            {
                return new DuplicateRuleOutcome([], pool.Error);
            }

            foreach (RecordData item in pool.Value!.Items.Where(i => i.Id != excludeId))
            {
                bool all = active.All(c => filtered && c == source
                    ? SourceMatches(entityType, c, Value(input, c.Field)!, item)
                    : Matches(entityType, c, Value(input, c.Field)!, item));
                if (!all)
                {
                    continue;
                }

                if (!hits.TryGetValue(item.Id, out (RecordData Item, List<string> Names) entry))
                {
                    entry = (item, []);
                    hits[item.Id] = entry;
                }

                if (!entry.Names.Contains(rule.Name))
                {
                    entry.Names.Add(rule.Name);
                }
            }
        }

        return new DuplicateRuleOutcome(
            [.. hits.Values.OrderByDescending(h => h.Names.Count).Take(ResultLimit).Select(h => new DuplicateRuleHit(h.Item, h.Names))], null);
    }

    private async Task<List<LoadedRule>> LoadAsync(string entityType, CancellationToken cancellationToken)
    {
        List<DuplicateRule> rules = await data.Set<DuplicateRule>().AsNoTracking()
            .Where(r => r.EntityType == entityType && r.Status == DuplicateRuleStatus.Published)
            .OrderBy(r => r.Name).ToListAsync(cancellationToken);
        if (rules.Count == 0)
        {
            return [];
        }

        List<Guid> ids = [.. rules.Select(r => r.Id)];
        List<DuplicateRuleCondition> conditions = await data.Set<DuplicateRuleCondition>().AsNoTracking()
            .Where(c => ids.Contains(c.RuleId)).OrderBy(c => c.Position).ThenBy(c => c.CreatedAt).ToListAsync(cancellationToken);
        return [.. rules
            .Select(r => (Rule: r, Conditions: conditions.Where(c => c.RuleId == r.Id).ToList()))
            // Yayın ile koşul yazımı yarışında geçersiz kalmış kural (sınır aşımı, katalog dışı koşul) sessizce atlanır.
            .Where(x => x.Conditions.Count is > 0 and <= DuplicateRule.MaxConditions
                && x.Conditions.All(c => DuplicateFieldCatalog.Validate(x.Rule.EntityType, c.Field, c.Mode, c.Length) is null)
                && DuplicateFieldCatalog.ValidateSet(x.Rule.EntityType, x.Conditions.Select(c => c.Field)) is null)
            .Select(x => new LoadedRule(x.Rule.Name, x.Rule.IgnoreEmpty, x.Conditions))];
    }

    private static string? Value(IReadOnlyDictionary<string, string?> input, string field) => input.TryGetValue(field, out string? v) ? v?.Trim() : null;

    private static string EntityKey(string entityType) => entityType switch
    {
        DuplicateRuleTypes.Company => CrmModule.Entities.Company,
        DuplicateRuleTypes.Contact => CrmModule.Entities.Contact,
        _ => CrmModule.Entities.Lead,
    };

    // Aday havuzu sorgusu: kesin anahtarlar süzgeçle, metin alanları arama terimiyle (ilk/son N için ilgili parça) aranır.
    private static (RecordQuery Query, bool Filtered) PoolQuery(string entityType, DuplicateRuleCondition condition, string value)
    {
        string entity = EntityKey(entityType);
        if (condition.Mode == DuplicateRuleMode.Exact)
        {
            string? filter = condition.Field switch
            {
                "email" or "phone" => entityType == DuplicateRuleTypes.Lead ? condition.Field : "contactValue",
                "taxNumber" => "taxNumber",
                "city" => "city",
                _ => null,
            };
            if (filter is not null)
            {
                return (new RecordQuery(entity, 1, PoolSize, null, new Dictionary<string, string> { [filter] = value }), true);
            }
        }

        string term = condition.Mode switch
        {
            DuplicateRuleMode.FirstN => value[..Math.Min(value.Length, condition.Length ?? value.Length)],
            DuplicateRuleMode.LastN => value[Math.Max(0, value.Length - (condition.Length ?? value.Length))..],
            DuplicateRuleMode.Similar when condition.Field == "name" => value.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(t => t.Length).First(),
            DuplicateRuleMode.Similar => value[..Math.Min(value.Length, 3)],
            _ => value,
        };
        return (new RecordQuery(entity, 1, PoolSize, term.Trim()), false);
    }

    // Süzgeçle çekilen ana koşul: alan yetkisiyle görünmeyen alan üzerinden varlık çıkarımı olmasın diye alan sonuç kaydında yoksa eşleşme düşer.
    // E-posta/telefon (firma/kişi) iletişim noktasında aranır, kayıt değerinde bulunması beklenmez; şehir adreslerde de aranır, yalnızca görünürlüğü sınanır.
    private static bool SourceMatches(string entityType, DuplicateRuleCondition condition, string input, RecordData item)
    {
        if (DuplicateFieldCatalog.IsContactField(entityType, condition.Field))
        {
            return true;
        }

        return condition.Field == "city" ? item.Values.ContainsKey("city") : Matches(entityType, condition, input, item);
    }

    private static bool Matches(string entityType, DuplicateRuleCondition condition, string input, RecordData item)
    {
        string? candidateRaw = item.Values[condition.Field] is JsonValue node && node.TryGetValue(out string? text) ? text : null;
        if (string.IsNullOrWhiteSpace(candidateRaw))
        {
            return false;
        }

        if (condition.Mode == DuplicateRuleMode.Similar)
        {
            return condition.Field == "name"
                ? SimilarNames(NameKey(input), NameKey(candidateRaw))
                : Close(DuplicateText.Fold(input), DuplicateText.Fold(candidateRaw));
        }

        string a = DuplicateText.Normalize(condition.Field, input);
        string b = DuplicateText.Normalize(condition.Field, candidateRaw);
        int n = condition.Length ?? 0;
        return condition.Mode switch
        {
            DuplicateRuleMode.Exact => a.Length > 0 && a == b,
            DuplicateRuleMode.FirstN => a.Length >= n && b.Length >= n && n > 0 && a[..n] == b[..n],
            DuplicateRuleMode.LastN => a.Length >= n && b.Length >= n && n > 0 && a[^n..] == b[^n..],
            _ => false,
        };
    }

    internal static string NameKey(string name) =>
        string.Join(' ', DuplicateText.Fold(name).Split(' ').Where(t => !DuplicateText.LegalWords.Contains(t)));

    // Aynı anahtar ya da biri ötekinin başı (sözcük sınırında) ve yeterince uzun: "acme" ~ "acme lojistik".
    internal static bool SimilarNames(string a, string b) =>
        a.Length >= 3 && b.Length >= 3 && (a == b || (Math.Min(a.Length, b.Length) >= 4 && (a.StartsWith(b + " ") || b.StartsWith(a + " "))));

    // Kişi adı benzerliği: aynı ya da (yeterince uzunsa) tek karakter farkı.
    internal static bool Close(string a, string b)
    {
        if (a.Length < 2 || b.Length < 2)
        {
            return false;
        }

        if (a == b)
        {
            return true;
        }

        if (Math.Min(a.Length, b.Length) < 4 || Math.Abs(a.Length - b.Length) > 1)
        {
            return false;
        }

        int i = 0;
        while (i < Math.Min(a.Length, b.Length) && a[i] == b[i])
        {
            i++;
        }

        // Tek ekleme/silme/değiştirme: ortak ön ek sonrası kalan parçalar en çok bir karakter fark eder.
        string ra = a[(i + (a.Length >= b.Length ? 1 : 0))..];
        string rb = b[(i + (b.Length >= a.Length ? 1 : 0))..];
        return ra == rb;
    }
}

/// <summary>Mükerrer karşılaştırması için metin katlama (küçük harf, aksansız, noktalamasız) ve alan türüne göre normalleştirme.</summary>
internal static class DuplicateText
{
    // Ünvandaki bu sözcükler eşleşmeyi bozmasın ("Acme A.Ş." ile "ACME Anonim Şirketi").
    public static readonly HashSet<string> LegalWords =
    [
        "as", "a", "s", "anonim", "sirketi", "ltd", "sti", "limited", "san", "tic", "ve", "sanayi", "ticaret", "ic", "dis", "inc", "llc", "gmbh",
    ];

    public static string Normalize(string field, string value) => field switch
    {
        "email" => value.Trim().ToLowerInvariant(),
        "phone" => new string([.. value.Where(char.IsDigit)]),
        "taxNumber" => new string([.. value.Where(char.IsLetterOrDigit)]).ToUpperInvariant(),
        _ => Fold(value),
    };

    public static string Fold(string text)
    {
        Dictionary<char, char> map = new() { ['ş'] = 's', ['ı'] = 'i', ['ğ'] = 'g', ['ü'] = 'u', ['ö'] = 'o', ['ç'] = 'c', ['İ'] = 'i' };
        StringBuilder builder = new();
        foreach (char c in text.Trim())
        {
            char lower = map.TryGetValue(c, out char mapped) ? mapped : char.ToLower(c, CultureInfo.InvariantCulture);
            lower = map.TryGetValue(lower, out char folded) ? folded : lower;
            builder.Append(char.IsLetterOrDigit(lower) ? lower : ' ');
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>Mükerrer algılama ayarlarının okunması (ADR-0013 eki): ayar "false" değilse açıktır.</summary>
internal static class DuplicateDetectionSettings
{
    public static async Task<bool> EnabledAsync(ITenantSettingReader settings, string key, CancellationToken cancellationToken) =>
        !string.Equals((await settings.GetValueAsync(key, cancellationToken))?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
}
