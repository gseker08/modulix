using System.Globalization;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Sanctions;

namespace Modulix.Core.Sanctions.Parsing;

/// <summary>
/// MASAK listesi ayrıştırıcısı: XLSX'in ilk sayfasının satırlarını (<see cref="ITabularFileReader"/>) alır, sütunları başlık metninden bulur.
/// Sütun adları bilinen yayın biçimine göre tahmin edildi; <b>gerçek dosyayla doğrulanmadı</b>. Kararlı kayıt numarası olmadığından
/// anahtar kimlik/pasaport numarasından, yoksa ad ve doğum tarihinden türetilir; anahtar <c>program</c> ile ayrılır (dosyalar tek kaynakta birleşir).
/// </summary>
public static class MasakListParser
{
    private const int HeaderSearchRows = 20;

    /// <param name="rows">Dosyanın satırları.</param>
    /// <param name="program">Listenin dayanağı (ör. "6415 md.6"); kayıtta program olarak saklanır.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    public static SanctionsParseResult Parse(
        IEnumerable<IReadOnlyList<object?>> rows, string program, CancellationToken cancellationToken = default)
    {
        Dictionary<string, ParsedSanctionsEntry> entries = new(StringComparer.Ordinal);
        Columns? columns = null;
        int rowNumber = 0;
        try
        {
            foreach (IReadOnlyList<object?> row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (columns is null)
                {
                    columns = Columns.Find(row);
                    if (columns is null && ++rowNumber >= HeaderSearchRows)
                    {
                        break;
                    }

                    continue;
                }

                ParsedSanctionsEntry? entry = Entry(row, columns, program);
                if (entry is not null)
                {
                    entries.TryAdd(entry.ExternalKey, entry);
                }
            }
        }
        catch (TabularFileException)
        {
            return SanctionsParseResult.Failure(SanctionsParseErrors.InvalidFormat);
        }

        if (columns is null)
        {
            return SanctionsParseResult.Failure(SanctionsParseErrors.InvalidFormat);
        }

        return entries.Count == 0
            ? SanctionsParseResult.Failure(SanctionsParseErrors.EmptyList)
            : SanctionsParseResult.Success(new ParsedSanctionsList(null, [.. entries.Values]));
    }

    private static ParsedSanctionsEntry? Entry(IReadOnlyList<object?> row, Columns columns, string program)
    {
        string? name = Cell(row, columns.Name);
        if (name is null)
        {
            return null;
        }

        string? identity = Cell(row, columns.Identity);
        string? passport = Cell(row, columns.Passport);
        string? birth = Cell(row, columns.BirthDate);
        string[] aliases = Cell(row, columns.Aliases)?.Split([';', '\n', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

        List<SanctionsIdentifier> identifiers = [];
        string? identifier = SanctionsNameNormalizer.NormalizeIdentifier(identity);
        bool nationalId = identifier is { Length: 11 } && identifier.All(char.IsAsciiDigit);
        bool taxNumber = identifier is { Length: 10 } && identifier.All(char.IsAsciiDigit);
        if (identity is not null)
        {
            identifiers.Add(new SanctionsIdentifier(taxNumber ? SanctionsIdentifierType.TaxNumber : SanctionsIdentifierType.NationalId, identity));
        }

        if (passport is not null)
        {
            identifiers.Add(new SanctionsIdentifier(SanctionsIdentifierType.Passport, passport));
        }

        SanctionsEntryKind kind = birth is not null || nationalId || passport is not null ? SanctionsEntryKind.Person
            : taxNumber ? SanctionsEntryKind.Organization
            : SanctionsEntryKind.Unknown;
        string basis = identifier is not null ? $"id:{identifier}"
            : passport is not null ? $"pp:{SanctionsNameNormalizer.Fold(passport)}"
            : $"ad:{SanctionsNameNormalizer.Fold(name)}|{SanctionsNameNormalizer.Fold(birth)}";

        return new ParsedSanctionsEntry(
            SanctionsFingerprints.Hash($"{program}\n{basis}"), kind, name, aliases, identifiers, program);
    }

    private static string? Cell(IReadOnlyList<object?> row, int? index)
    {
        if (index is null || index >= row.Count)
        {
            return null;
        }

        string? value = row[index.Value] switch
        {
            DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            double number => number.ToString("0.##########", CultureInfo.InvariantCulture),
            object other => Convert.ToString(other, CultureInfo.InvariantCulture)?.Trim(),
            null => null,
        };

        // Boş hücre yerine tire yazılabiliyor.
        return string.IsNullOrEmpty(value) || value is "-" or "–" ? null : value;
    }

    private sealed record Columns(int Name, int? Aliases, int? Identity, int? Passport, int? BirthDate)
    {
        public static Columns? Find(IReadOnlyList<object?> row)
        {
            List<string> headers = [.. row.Select(c => SanctionsNameNormalizer.Fold(c as string))];
            int? aliases = IndexOf(headers, null, "diger ad", "diger isim", "takma", "bilinen");
            int? name = IndexOf(headers, aliases, "adi soyadi", "ad soyad", "unvan", "isim");
            return name is null
                ? null
                : new Columns(
                    name.Value,
                    aliases,
                    IndexOf(headers, null, "tckn", "tc kimlik", "t c kimlik", "kimlik no", "vkn", "vergi"),
                    IndexOf(headers, null, "pasaport"),
                    IndexOf(headers, null, "dogum tarihi"));
        }

        private static int? IndexOf(List<string> headers, int? excluded, params string[] keys)
        {
            for (int i = 0; i < headers.Count; i++)
            {
                if (i != excluded && keys.Any(k => headers[i].Contains(k, StringComparison.Ordinal)))
                {
                    return i;
                }
            }

            return null;
        }
    }
}
