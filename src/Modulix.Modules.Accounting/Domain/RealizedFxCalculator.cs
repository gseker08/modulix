namespace Modulix.Modules.Accounting.Domain;

/// <summary>Eşlenen faturanın hesap girdisi: eşlenen tutar (belge para birimi) ve faturanın kesim kuru (yoksa belge kuru kullanılır).</summary>
public sealed record FxAllocationInput(decimal Amount, decimal? InvoiceRate);

/// <summary>
/// Realize kur farkı sonucu. <c>Bank</c> kasa/banka satırı, <c>Counterpart</c> cari (120/320) satırı, <c>AllocationDifferences</c> eşleme başına fark
/// (kâr +, zarar −), <c>Net</c> toplam fark (kâr +; 646 alacak / 656 borç).
/// </summary>
public sealed record RealizedFxResult(decimal Bank, decimal Counterpart, IReadOnlyList<decimal> AllocationDifferences, decimal Net);

/// <summary>
/// Dövizli tahsilat/ödemenin TRY karşılığı ve kur farkı (saf hesap). Kasa/banka belge günü kuruyla çevrilir; eşlenen kısımlar fatura kuruyla
/// kapanır; eşlenmeyen kısım (avans) belge kuruyla cariye yazılır ve fark üretmez.
/// </summary>
public static class RealizedFxCalculator
{
    public static RealizedFxResult Calculate(decimal amount, decimal paymentRate, IReadOnlyList<FxAllocationInput> allocations, bool disbursement)
    {
        decimal bank = InvoiceCalculator.ToLocal(amount, paymentRate);
        decimal allocatedAtPayment = 0m;
        decimal allocatedAtInvoice = 0m;
        List<decimal> differences = [];
        foreach (FxAllocationInput allocation in allocations)
        {
            decimal atPayment = InvoiceCalculator.ToLocal(allocation.Amount, paymentRate);
            decimal atInvoice = allocation.InvoiceRate is { } rate ? InvoiceCalculator.ToLocal(allocation.Amount, rate) : atPayment;
            allocatedAtPayment += atPayment;
            allocatedAtInvoice += atInvoice;
            differences.Add(disbursement ? atInvoice - atPayment : atPayment - atInvoice);
        }

        decimal counterpart = allocatedAtInvoice + (bank - allocatedAtPayment);
        return new RealizedFxResult(bank, counterpart, differences, differences.Sum());
    }
}
