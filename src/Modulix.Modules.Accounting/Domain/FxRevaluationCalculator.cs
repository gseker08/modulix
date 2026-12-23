using System.Globalization;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>Değerlenecek açık fatura: taraf (alacak ya da borç), cari, para birimi, açık tutar (belge para birimi) ve fatura kuru.</summary>
public sealed record FxOpenItem(bool Payable, Guid AccountId, string? AccountName, string Currency, decimal Open, decimal InvoiceRate);

/// <summary>Cari, taraf ve para birimi bazında sonuç; kur yoksa değerlenmiş tutar ve fark boştur.</summary>
public sealed record FxRevaluationRow(
    bool Payable, Guid AccountId, string? AccountName, string Currency, decimal Open, decimal BookValue, decimal? Valued, decimal? Difference);

/// <summary>Cari satırı: alıcılar ya da satıcılar hesabına borç veya alacak.</summary>
public sealed record FxCariLine(bool Payable, Guid AccountId, decimal Debit, decimal Credit, string Description);

/// <summary>Kendi içinde denk bir fiş parçası: cari satırları, kambiyo kârı (alacak) ve kambiyo zararı (borç) toplamı.</summary>
public sealed record FxRevaluationChunk(IReadOnlyList<FxCariLine> Lines, decimal Gain, decimal Loss);

/// <summary>Dönem sonu kur değerlemesi hesabı (saf; birim testle denetlenir).</summary>
public static class FxRevaluationCalculator
{
    /// <summary>Fiş başına cari satırı: fiş satır sınırından kambiyo kârı ve zararı satırlarına yer ayrılır.</summary>
    public const int CariLinesPerEntry = JournalEntry.MaxLines - 2;

    // Fiş açıklaması saklanan Türkçe metindir: tutarlar binlik ayraçlı, ondalık virgüllü yazılır.
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Fark fatura bazında yuvarlanır: kurla değerlenmiş TRY eksi fatura kuruyla TRY.</summary>
    public static IReadOnlyList<FxRevaluationRow> Rows(IEnumerable<FxOpenItem> items, IReadOnlyDictionary<string, decimal> rates) =>
        [.. items
            .GroupBy(i => (i.Payable, i.AccountId, i.Currency))
            .Select(g =>
            {
                decimal book = g.Sum(i => InvoiceCalculator.ToLocal(i.Open, i.InvoiceRate));
                decimal? valued = rates.TryGetValue(g.Key.Currency, out decimal rate) ? g.Sum(i => InvoiceCalculator.ToLocal(i.Open, rate)) : null;
                return new FxRevaluationRow(
                    g.Key.Payable, g.Key.AccountId, g.First().AccountName, g.Key.Currency, g.Sum(i => i.Open), book, valued, valued - book);
            })
            .OrderBy(r => r.Payable).ThenBy(r => r.AccountName, StringComparer.Ordinal).ThenBy(r => r.AccountId).ThenBy(r => r.Currency, StringComparer.Ordinal)];

    /// <summary>
    /// Fiş parçaları: cari ve taraf başına tek satır (net farkı sıfır olan yazılmaz), kâr ve zarar ayrı toplanır. Alacakta artış kâr (borç 120),
    /// azalış zarar; borçta artış zarar (alacak 320), azalış kâr. Satır sayısı sınırı aşılırsa her biri denk birden çok parça döner.
    /// </summary>
    public static IReadOnlyList<FxRevaluationChunk> Chunks(IReadOnlyList<FxRevaluationRow> rows, IReadOnlyDictionary<string, decimal> rates)
    {
        List<(FxCariLine Line, decimal Net)> lines = [];
        foreach (IGrouping<(bool Payable, Guid AccountId), FxRevaluationRow> group in rows.Where(r => r.Difference is not null).GroupBy(r => (r.Payable, r.AccountId)))
        {
            decimal net = group.Sum(r => r.Difference ?? 0m);
            if (net == 0m)
            {
                continue;
            }

            bool debit = group.Key.Payable ? net < 0m : net > 0m;
            string description = string.Join("; ", group.Select(r => string.Create(Turkish,
                $"{r.Currency} açık {r.Open:N2} · defter {r.BookValue:N2} · kur {rates[r.Currency]:#,0.########}")));
            lines.Add((new FxCariLine(
                group.Key.Payable, group.Key.AccountId, debit ? Math.Abs(net) : 0m, debit ? 0m : Math.Abs(net),
                description[..Math.Min(description.Length, JournalLine.DescriptionMaxLength)]), group.Key.Payable ? -net : net));
        }

        // Listedeki net kâr (+) ya da zarar (−) yönündedir: borç (satıcı) tarafındaki artış zarardır.
        return [.. lines.Chunk(CariLinesPerEntry).Select(chunk => new FxRevaluationChunk(
            [.. chunk.Select(c => c.Line)],
            chunk.Where(c => c.Net > 0m).Sum(c => c.Net),
            -chunk.Where(c => c.Net < 0m).Sum(c => c.Net)))];
    }
}
