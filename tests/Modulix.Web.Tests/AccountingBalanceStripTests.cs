using System.Text.Json.Nodes;
using Modulix.Shared.Records;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Firma kartındaki bakiye şeridi (ADR-0053): yalnız bakiyesi dolu gelen cariler gösterilir.</summary>
public class AccountingBalanceStripTests
{
    [Fact]
    public void An_account_with_a_null_balance_is_left_out()
    {
        var hidden = Account(new JsonObject { ["balance"] = null });
        var missing = Account([]);

        Assert.Empty(AccountingLabels.WithBalance([hidden, missing]));
    }

    [Fact]
    public void A_zero_balance_is_shown()
    {
        var zero = Account(new JsonObject { ["balance"] = 0m });

        Assert.Equal([zero], AccountingLabels.WithBalance([zero, Account([])]));
    }

    [Fact]
    public void An_empty_list_stays_empty() => Assert.Empty(AccountingLabels.WithBalance([]));

    private static RecordResponse Account(JsonObject values) => new("accounting.account", Guid.NewGuid(), 1, values);
}
