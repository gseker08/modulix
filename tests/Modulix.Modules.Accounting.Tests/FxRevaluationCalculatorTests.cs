using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>Dönem sonu kur değerlemesi hesabı: yön (alacak/borç, kâr/zarar), yuvarlama, sıfır net ve fiş bölme.</summary>
public class FxRevaluationCalculatorTests
{
    private static readonly Dictionary<string, decimal> Rates = new() { ["USD"] = 32m, ["EUR"] = 35m };

    private static FxOpenItem Item(bool payable, Guid account, decimal open, decimal rate, string currency = "USD") =>
        new(payable, account, "Cari", currency, open, rate);

    // Alacakta artış kâr (borç 120), azalış zarar; borçta artış zarar (alacak 320), azalış kâr.
    [Theory]
    [InlineData(false, 30, 2000, 0, 2000, 0)]
    [InlineData(false, 34, 0, 2000, 0, 2000)]
    [InlineData(true, 30, 0, 2000, 0, 2000)]
    [InlineData(true, 34, 2000, 0, 2000, 0)]
    public void Difference_sign_follows_the_side(bool payable, int invoiceRate, int debit, int credit, int gain, int loss)
    {
        FxRevaluationChunk chunk = Assert.Single(Run(Item(payable, Guid.NewGuid(), 1000m, invoiceRate)));
        FxCariLine line = Assert.Single(chunk.Lines);
        Assert.Equal(((decimal)debit, (decimal)credit), (line.Debit, line.Credit));
        Assert.Equal(((decimal)gain, (decimal)loss), (chunk.Gain, chunk.Loss));
        Assert.Contains("USD açık 1.000,00", line.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Line_description_uses_turkish_number_format()
    {
        Dictionary<string, decimal> rates = new() { ["USD"] = 43.128m };
        IReadOnlyList<FxRevaluationRow> rows = FxRevaluationCalculator.Rows([Item(false, Guid.NewGuid(), 30000m, 43.074m)], rates);
        FxCariLine line = Assert.Single(Assert.Single(FxRevaluationCalculator.Chunks(rows, rates)).Lines);
        Assert.Equal("USD açık 30.000,00 · defter 1.292.220,00 · kur 43,128", line.Description);
    }

    [Fact]
    public void Each_invoice_is_rounded_before_the_difference_and_a_zero_net_cari_is_dropped()
    {
        Guid account = Guid.NewGuid();
        IReadOnlyList<FxRevaluationRow> rows = FxRevaluationCalculator.Rows(
            [Item(false, account, 0.01m, 30.5m), Item(false, account, 0.01m, 30.5m)], Rates);
        FxRevaluationRow row = Assert.Single(rows);
        Assert.Equal((0.62m, 0.64m, 0.02m), (row.BookValue, row.Valued!.Value, row.Difference!.Value));

        // USD kârı EUR zararını tam karşılar: satır yazılmaz.
        Assert.Empty(Run(Item(false, account, 100m, 31m), Item(false, account, 100m, 36m, "EUR")));
    }

    [Fact]
    public void A_currency_without_a_rate_has_no_value_and_no_line()
    {
        FxOpenItem item = Item(false, Guid.NewGuid(), 10m, 30m, "GBP");
        Assert.Null(Assert.Single(FxRevaluationCalculator.Rows([item], Rates)).Difference);
        Assert.Empty(Run(item));
    }

    [Fact]
    public void More_cari_lines_than_one_entry_holds_are_split_into_balanced_chunks()
    {
        FxOpenItem[] items = [.. Enumerable.Range(0, 450).Select(i => Item(i % 3 == 0, Guid.NewGuid(), 100m, i % 2 == 0 ? 30m : 34m))];
        IReadOnlyList<FxRevaluationChunk> chunks = Run(items);

        Assert.Equal([198, 198, 54], chunks.Select(c => c.Lines.Count));
        foreach (FxRevaluationChunk chunk in chunks)
        {
            Assert.True(chunk.Lines.Count + 2 <= JournalEntry.MaxLines);
            Assert.Equal(chunk.Lines.Sum(l => l.Debit) + chunk.Loss, chunk.Lines.Sum(l => l.Credit) + chunk.Gain);
        }
    }

    private static IReadOnlyList<FxRevaluationChunk> Run(params FxOpenItem[] items) =>
        FxRevaluationCalculator.Chunks(FxRevaluationCalculator.Rows(items, Rates), Rates);
}
