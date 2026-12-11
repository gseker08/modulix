using System.Text;

namespace Modulix.Modules.Crm.Domain;

/// <summary>
/// Birim grubu kuralları (Dynamics "Unit Group"): temel birime katsayı hesabı, üst birim zinciri (döngü, derinlik) ve grup anahtarı üretimi.
/// Saf hesaptır; veritabanına dokunmaz, birim testle denetlenir.
/// </summary>
public static class UnitGroupRules
{
    /// <summary>Zincirin en çok düzeyi (temel birim 1. düzeydir).</summary>
    public const int MaxDepth = 8;

    /// <summary>Hesaplanan temel birim katsayısının üst sınırı.</summary>
    public const decimal MaxFactor = 1_000_000_000_000m;

    /// <summary>Anahtarın en çok uzunluğu (<c>MeasureUnits.GroupKey</c> ile aynı sütun genişliği).</summary>
    public const int KeyMaxLength = 20;

    /// <summary>Eski altı sabit grup anahtarının Türkçe adı; geçiş ve eski API yolu bu adla grup açar.</summary>
    public static readonly IReadOnlyDictionary<string, string> LegacyGroupNames = new Dictionary<string, string>
    {
        ["count"] = "Adet",
        ["weight"] = "Ağırlık",
        ["length"] = "Uzunluk",
        ["time"] = "Süre",
        ["volume"] = "Hacim",
        ["area"] = "Alan",
    };

    /// <summary>Temel birime katsayı = üst birimin katsayısı × miktar. Sonuç pozitif, en çok 10 ondalıklı ve <see cref="MaxFactor"/>'ü aşmayan değer değilse null.</summary>
    public static decimal? ComputeFactor(decimal parentFactor, decimal quantity)
    {
        if (parentFactor <= 0 || quantity <= 0)
        {
            return null;
        }

        try
        {
            decimal factor = checked(parentFactor * quantity);
            return factor > 0 && factor <= MaxFactor && decimal.Round(factor, 10) == factor ? factor : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Birimin zincir düzeyi: temel birim 1, onun katı 2, ... Üst bağ döngülüyse ya da kopuksa <see cref="int.MaxValue"/>.</summary>
    public static int Depth(Guid unitId, IReadOnlyDictionary<Guid, Guid?> parents)
    {
        int depth = 1;
        Guid? current = parents.TryGetValue(unitId, out Guid? first) ? first : null;
        while (current is { } id)
        {
            depth++;
            if (depth > MaxDepth * 4 || !parents.TryGetValue(id, out Guid? next))
            {
                return depth > MaxDepth * 4 ? int.MaxValue : depth;
            }

            current = next;
        }

        return depth;
    }

    /// <summary><paramref name="unitId"/>'in üst birimi <paramref name="parentId"/> yapılırsa döngü olur mu? (Birimin kendisi ya da altı üst seçilemez.)</summary>
    public static bool WouldCycle(Guid unitId, Guid parentId, IReadOnlyDictionary<Guid, Guid?> parents)
    {
        Guid? current = parentId;
        for (int step = 0; current is { } id && step <= parents.Count + 1; step++)
        {
            if (id == unitId)
            {
                return true;
            }

            current = parents.TryGetValue(id, out Guid? next) ? next : null;
        }

        return false;
    }

    /// <summary>Birimin alt ağacındaki en derin düzey farkı (yaprak 0): birimin altına eklenen zincirin yüksekliği.</summary>
    public static int SubtreeHeight(Guid unitId, IReadOnlyDictionary<Guid, Guid?> parents)
    {
        int height = 0;
        foreach (Guid id in parents.Keys)
        {
            if (id == unitId)
            {
                continue;
            }

            int steps = 0;
            Guid? current = id;
            while (current is { } node && steps <= parents.Count)
            {
                if (node == unitId)
                {
                    height = Math.Max(height, steps);
                    break;
                }

                steps++;
                current = parents.TryGetValue(node, out Guid? next) ? next : null;
            }
        }

        return height;
    }

    /// <summary>Gruba kök ve altındakilerin tamamı: <paramref name="unitId"/>'in altındaki (kendisi dahil) birimler, üstten alta sıralı.</summary>
    public static IReadOnlyList<Guid> Descendants(Guid unitId, IReadOnlyDictionary<Guid, Guid?> parents)
    {
        var result = new List<Guid> { unitId };
        for (int index = 0; index < result.Count; index++)
        {
            Guid current = result[index];
            result.AddRange(parents.Where(p => p.Value == current && !result.Contains(p.Key)).Select(p => p.Key));
        }

        return result;
    }

    /// <summary>Addan anahtar: Türkçe harfler sadeleşir, küçük harf, harf-rakam dışı "-" olur; en çok <see cref="KeyMaxLength"/>. Boşsa "group".</summary>
    public static string Slug(string name)
    {
        var builder = new StringBuilder();
        foreach (char raw in name.Trim())
        {
            char c = raw switch
            {
                'ç' or 'Ç' => 'c',
                'ğ' or 'Ğ' => 'g',
                'ı' or 'İ' or 'I' => 'i',
                'ö' or 'Ö' => 'o',
                'ş' or 'Ş' => 's',
                'ü' or 'Ü' => 'u',
                _ => char.ToLowerInvariant(raw),
            };

            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        string slug = builder.ToString().Trim('-');
        if (slug.Length > KeyMaxLength)
        {
            slug = slug[..KeyMaxLength].Trim('-');
        }

        return slug.Length == 0 ? "group" : slug;
    }

    /// <summary>Kullanılmayan anahtar: önce <paramref name="slug"/>, doluysa "-2", "-3"... (toplam uzunluk sınırı korunur).</summary>
    public static string UniqueKey(string slug, IReadOnlySet<string> taken)
    {
        if (!taken.Contains(slug))
        {
            return slug;
        }

        for (int suffix = 2; ; suffix++)
        {
            string tail = $"-{suffix}";
            string head = slug.Length + tail.Length > KeyMaxLength ? slug[..(KeyMaxLength - tail.Length)].TrimEnd('-') : slug;
            string candidate = head + tail;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
