using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Accounting.Records;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>Masraf fişi satırları: denge, KDV ayrımı ve sıfır satır.</summary>
public class ExpenseJournalLinesTests
{
    private static readonly ExpenseJournalRequest Request = new(
        ExpenseJournalSources.HrExpense, Guid.NewGuid(), "MSR-1", null, new DateOnly(2026, 12, 26), "TRY", GrossAmount: 1200m, VatAmount: 200m);

    [Fact]
    public void Gider_ve_kdv_borc_brut_tutar_alacak_yazilir()
    {
        IReadOnlyList<AutoLine> lines = ExpenseJournalPoster.Lines(Request, "770", "191", "335");

        Assert.Equal([new AutoLine("770", 1000m, 0m), new AutoLine("191", 200m, 0m), new AutoLine("335", 0m, 1200m)], lines);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void Kdv_yoksa_kdv_satiri_yazilmaz(int? vat)
    {
        IReadOnlyList<AutoLine> lines = ExpenseJournalPoster.Lines(Request with { VatAmount = vat }, "770", "191", "335");

        Assert.Equal([new AutoLine("770", 1200m, 0m), new AutoLine("335", 0m, 1200m)], lines);
    }
}
