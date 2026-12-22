using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>Realize kur farkı hesabı (saf; veritabanı gerektirmez).</summary>
public class RealizedFxCalculatorTests
{
    private static RealizedFxResult Receipt(decimal amount, decimal paymentRate, params FxAllocationInput[] allocations) =>
        RealizedFxCalculator.Calculate(amount, paymentRate, allocations, disbursement: false);

    [Fact]
    public void Receipt_with_higher_rate_is_a_gain()
    {
        RealizedFxResult result = Receipt(100m, 32m, new FxAllocationInput(100m, 30m));

        Assert.Equal((3200m, 3000m, 200m), (result.Bank, result.Counterpart, result.Net));
        Assert.Equal([200m], result.AllocationDifferences);
    }

    [Fact]
    public void Receipt_with_lower_rate_is_a_loss()
    {
        RealizedFxResult result = Receipt(100m, 28m, new FxAllocationInput(100m, 30m));

        Assert.Equal((2800m, 3000m, -200m), (result.Bank, result.Counterpart, result.Net));
    }

    [Fact]
    public void Disbursement_is_the_mirror_of_receipt()
    {
        RealizedFxResult gain = RealizedFxCalculator.Calculate(100m, 28m, [new FxAllocationInput(100m, 30m)], disbursement: true);
        RealizedFxResult loss = RealizedFxCalculator.Calculate(100m, 32m, [new FxAllocationInput(100m, 30m)], disbursement: true);

        Assert.Equal((2800m, 3000m, 200m), (gain.Bank, gain.Counterpart, gain.Net));
        Assert.Equal((3200m, 3000m, -200m), (loss.Bank, loss.Counterpart, loss.Net));
    }

    [Fact]
    public void Partial_allocation_only_differences_the_allocated_part_and_advance_uses_payment_rate()
    {
        RealizedFxResult result = Receipt(100m, 32m, new FxAllocationInput(60m, 30m));

        Assert.Equal(3200m, result.Bank);
        Assert.Equal(120m, result.Net);
        Assert.Equal(3080m, result.Counterpart);
        Assert.Equal(result.Bank - result.Counterpart, result.Net);
    }

    [Fact]
    public void Several_invoices_at_different_rates_net_to_one_difference()
    {
        RealizedFxResult result = Receipt(200m, 30m, new FxAllocationInput(100m, 28m), new FxAllocationInput(100m, 32m));

        Assert.Equal([200m, -200m], result.AllocationDifferences);
        Assert.Equal(0m, result.Net);
    }

    [Fact]
    public void Missing_invoice_rate_and_no_allocation_produce_no_difference()
    {
        Assert.Equal(0m, Receipt(100m, 30m, new FxAllocationInput(100m, null)).Net);
        RealizedFxResult advance = Receipt(100m, 30m);
        Assert.Equal((3000m, 3000m, 0m), (advance.Bank, advance.Counterpart, advance.Net));
    }

    [Fact]
    public void Differences_are_rounded_per_allocation_and_sum_to_the_net()
    {
        RealizedFxResult result = Receipt(10.05m, 30.123m, new FxAllocationInput(5.03m, 29.987m), new FxAllocationInput(5.02m, 30.001m));

        Assert.Equal(result.AllocationDifferences.Sum(), result.Net);
        Assert.Equal(result.Bank - result.Counterpart, result.Net);
    }

    [Fact]
    public void A_refund_uses_the_formula_of_its_money_direction_so_customer_and_supplier_refunds_mirror_each_other()
    {
        // Müşteriye para iadesi para çıkışıdır (ödeme formülü), tedarikçiden para iadesi para girişidir (tahsilat formülü).
        RealizedFxResult toCustomer = RealizedFxCalculator.Calculate(100m, 32m, [new FxAllocationInput(100m, 30m)], Payment.Kinds.IsMoneyOut(Payment.Kinds.SalesRefund));
        RealizedFxResult fromSupplier = RealizedFxCalculator.Calculate(100m, 32m, [new FxAllocationInput(100m, 30m)], Payment.Kinds.IsMoneyOut(Payment.Kinds.PurchaseRefund));

        Assert.Equal((3200m, 3000m, -200m), (toCustomer.Bank, toCustomer.Counterpart, toCustomer.Net));
        Assert.Equal((3200m, 3000m, 200m), (fromSupplier.Bank, fromSupplier.Counterpart, fromSupplier.Net));
    }
}
