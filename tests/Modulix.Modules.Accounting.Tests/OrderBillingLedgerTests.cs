using Modulix.Modules.Accounting.Records;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>Siparişten fatura (dilim 5): faturalama defterinin saf hesapları.</summary>
public class OrderBillingLedgerTests
{
    [Theory]
    [InlineData(10, 0, 10)]
    [InlineData(10, 4, 6)]
    [InlineData(10, 10, 0)]
    [InlineData(10, 12, 0)]
    public void Remaining_never_drops_below_zero(decimal effective, decimal billed, decimal expected) =>
        Assert.Equal(expected, BillingMath.Remaining(effective, billed));

    [Theory]
    [InlineData(10, 4, 6, true)]
    [InlineData(10, 4, 6.0001, false)]
    [InlineData(10, 0, 0, false)]
    [InlineData(10, 0, -1, false)]
    public void A_reservation_must_be_positive_and_fit_the_remaining_quantity(decimal effective, decimal billed, decimal reserve, bool expected) =>
        Assert.Equal(expected, BillingMath.Fits(effective, billed, reserve));

    [Fact]
    public void Unit_price_is_the_net_over_the_effective_quantity_rounded_to_four_decimals()
    {
        Assert.Equal(33.3333m, BillingMath.UnitPrice(100m, 3m));
        Assert.Equal(1000m, BillingMath.UnitPrice(2000m, 2m));
        Assert.Equal(0m, BillingMath.UnitPrice(100m, 0m));
    }

    [Fact]
    public void Deltas_report_increases_and_decreases_and_skip_unchanged_lines()
    {
        Guid kept = Guid.NewGuid();
        Guid raised = Guid.NewGuid();
        Guid lowered = Guid.NewGuid();
        Guid removed = Guid.NewGuid();
        Dictionary<Guid, decimal> before = new() { [kept] = 2m, [raised] = 1m, [lowered] = 5m, [removed] = 3m };
        Dictionary<Guid, decimal> after = new() { [kept] = 2m, [raised] = 4m, [lowered] = 2m };

        Dictionary<Guid, decimal> deltas = BillingMath.Deltas(before, after);

        Assert.Equal(3, deltas.Count);
        Assert.Equal(3m, deltas[raised]);
        Assert.Equal(-3m, deltas[lowered]);
        Assert.Equal(-3m, deltas[removed]);
        Assert.False(deltas.ContainsKey(kept));
    }
}
