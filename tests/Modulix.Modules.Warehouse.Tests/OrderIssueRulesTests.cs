using Modulix.Modules.Warehouse.Lifecycle;

namespace Modulix.Modules.Warehouse.Tests;

/// <summary>Teslimattan depo çıkışının saf kuralları: birim eşleşmesi, net miktar, planlanan sınırı, anahtarlar.</summary>
public class OrderIssueRulesTests
{
    [Theory]
    [InlineData("adet", "Piece", "Adet", true)]
    [InlineData(" ADET ", "Piece", "Adet", true)]
    [InlineData("piece", "Piece", "Adet", true)]
    [InlineData("KİLOGRAM", "Kilogram", "Kilogram", true)]
    [InlineData("kg", "Kilogram", "Kilogram", false)]
    [InlineData(null, "Piece", "Adet", false)]
    [InlineData("  ", "Piece", null, false)]
    public void Units_match_only_by_name_or_key_without_conversion(string? orderUnit, string key, string? label, bool expected) =>
        Assert.Equal(expected, OrderIssueRules.UnitMatches(orderUnit, key, label));

    [Fact]
    public void Net_quantity_subtracts_reversals()
    {
        Assert.Equal(3m, OrderIssueRules.Net([Movement(5m, false), Movement(2m, true)]));
    }

    [Fact]
    public void Cap_counts_earlier_issues_and_rows_of_the_same_request_only_for_matching_units()
    {
        Guid line = Guid.NewGuid();
        Dictionary<Guid, decimal> planned = new() { [line] = 5m };
        Dictionary<Guid, decimal> issued = new() { [line] = 2m };
        Assert.Empty(OrderIssueRules.CheckCaps([new(0, line, true, 3m), new(1, line, false, 100m)], planned, issued));
        CapViolation violation = Assert.Single(OrderIssueRules.CheckCaps([new(0, line, true, 2m), new(1, line, true, 1.5m)], planned, issued));
        Assert.Equal((1, 5m, 2m), (violation.Index, violation.Planned, violation.Issued));
    }

    [Fact]
    public void Movement_keys_share_the_request_prefix_and_fit_the_column()
    {
        Guid key = Guid.NewGuid();
        string movementKey = OrderIssueRules.MovementKey(key, OrderIssueRules.MaxLines - 1);
        Assert.StartsWith(OrderIssueRules.KeyPrefix(key), movementKey);
        Assert.True(movementKey.Length <= Modulix.Modules.Warehouse.Domain.StockMovement.IdempotencyKeyMaxLength);
    }

    private static LinkedMovement Movement(decimal quantity, bool reversal) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "K", "Kart", "Piece", quantity, reversal, DateTimeOffset.UtcNow);
}
