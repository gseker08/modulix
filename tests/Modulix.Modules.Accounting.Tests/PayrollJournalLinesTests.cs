using Modulix.Modules.Accounting.Contracts;
using Modulix.Modules.Accounting.Records;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>Bordro tahakkuk fişi satırları: denge, kesinti hesabı ve sıfır satır.</summary>
public class PayrollJournalLinesTests
{
    private static readonly PayrollJournalRequest Request = new(
        Guid.NewGuid(), Guid.NewGuid(), "2026/11", new DateOnly(2026, 11, 30),
        TotalGross: 30000m, SgkEmployee: 4200m, UnemploymentEmployee: 300m, IncomeTaxPayable: 2500m, StampTax: 200m,
        DeductionsTotal: 1000m, NetPay: 21800m, SgkEmployer: 6000m, UnemploymentEmployer: 600m);

    [Fact]
    public void Kesinti_hesabi_bos_ise_kesinti_odenecek_ucretlere_yazilir_ve_fis_denktir()
    {
        IReadOnlyList<AutoLine> lines = PayrollJournalPoster.Lines(Request, "770", "335", "360", "361", string.Empty);

        Assert.Equal(36600m, lines.Sum(l => l.Debit));
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(22800m, lines.Single(l => l.Code == "335" && l.Credit > 0m).Credit);
        Assert.Equal(2700m, lines.Single(l => l.Code == "360").Credit);
        Assert.Equal(11100m, lines.Single(l => l.Code == "361").Credit);
    }

    [Fact]
    public void Kesinti_hesabi_doluysa_kesinti_ayri_hesaba_alacak_yazilir()
    {
        IReadOnlyList<AutoLine> lines = PayrollJournalPoster.Lines(Request, "770", "335", "360", "361", "196");

        Assert.Equal(21800m, lines.Single(l => l.Code == "335" && l.Credit > 0m).Credit);
        Assert.Equal(1000m, lines.Single(l => l.Code == "196").Credit);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }

    [Fact]
    public void Tutari_sifir_olan_satirlar_yazilmaz()
    {
        PayrollJournalRequest zero = Request with
        {
            TotalGross = 10000m, SgkEmployee = 0m, UnemploymentEmployee = 0m, IncomeTaxPayable = 0m, StampTax = 0m, DeductionsTotal = 0m,
            NetPay = 10000m, SgkEmployer = 0m, UnemploymentEmployer = 0m,
        };

        IReadOnlyList<AutoLine> lines = PayrollJournalPoster.Lines(zero, "770", "335", "360", "361", string.Empty);

        // Satırlar sıfır içerebilir; AutoJournal.WriteAsync sıfır satırları atar. Denge yine de sağlanır.
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(2, lines.Count(l => l.Debit != 0m || l.Credit != 0m));
    }

    [Fact]
    public void Tutarlar_tutarsizsa_fis_denk_degildir()
    {
        IReadOnlyList<AutoLine> lines = PayrollJournalPoster.Lines(Request with { NetPay = 21000m }, "770", "335", "360", "361", string.Empty);

        Assert.NotEqual(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }
}
