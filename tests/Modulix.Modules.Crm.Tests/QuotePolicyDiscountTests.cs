using System.Text.Json.Nodes;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>İndirim politikalarının teklif hesabına girişi: sıra, azami yüzde, uygun satırlar ve kopya saklama (veritabanı gerektirmez).</summary>
public class QuotePolicyDiscountTests
{
    private static QuoteDiscountSnapshot Percent(decimal percent, int priority = 0, decimal? max = null) =>
        new(Guid.NewGuid(), $"Yüzde {percent}", percent, null, null, priority, true, max, null);

    private static QuoteDiscountSnapshot Amount(decimal amount, decimal? max = null) =>
        new(Guid.NewGuid(), $"Tutar {amount}", null, amount, "TRY", 0, true, max, null);

    private static QuoteLine Line(decimal price, string role = "Standard", string kind = "Product", string? period = null, decimal volume = 0m) =>
        new()
        {
            StableKey = Guid.NewGuid(), Quantity = 1m, UnitPrice = price, Role = role, Kind = kind, RecurringPeriod = period, VolumeDiscount = volume,
        };

    [Fact]
    public void Eligible_policies_drop_inactive_expired_foreign_currency_and_exclusive_ones()
    {
        var today = new DateOnly(2026, 12, 29);
        static DiscountPolicy Policy(string name, int priority, bool stackable = true, bool active = true, DateOnly? to = null, string? currency = null) =>
            new()
            {
                Name = name, Priority = priority, Stackable = stackable, IsActive = active, ValidTo = to,
                Percent = currency is null ? 5m : null, Amount = currency is null ? null : 5m, Currency = currency,
            };

        List<DiscountPolicy> result = QuotePolicyDiscount.Eligible(
            [
                Policy("Pasif", 0, active: false), Policy("Dolmuş", 0, to: today.AddDays(-1)), Policy("Avro", 0, currency: "EUR"),
                Policy("Son gün", 1, to: today), Policy("Tek başına", 2, stackable: false), Policy("Lira", 3, currency: "TRY"),
            ],
            today, "TRY");

        Assert.Equal(["Son gün", "Lira"], result.Select(p => p.Name));
        Assert.Equal("Tek başına", Assert.Single(QuotePolicyDiscount.Eligible(
            [Policy("Tek başına", 0, stackable: false), Policy("Diğer", 1)], today, "TRY")).Name);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "Bayi", true)]
    [InlineData("Bayi", "bayi", true)]
    [InlineData("Bayi", "Distributor", false)]
    [InlineData("Bayi", null, false)]
    public void A_group_policy_matches_only_its_group(string? policyGroup, string? companyGroup, bool expected) =>
        Assert.Equal(expected, QuotePolicyDiscount.MatchesGroup(policyGroup, companyGroup));

    [Fact]
    public void Copies_keep_the_group_and_older_copies_are_general()
    {
        QuoteDiscountSnapshot dealer = Percent(5m) with { CustomerGroup = "Bayi", AutoApplied = true };

        Assert.Equal(dealer, Assert.Single(QuotePolicyDiscount.Read(QuotePolicyDiscount.Write(new QuoteDiscountState([dealer]))).Items));

        const string older = "{\"items\":[{\"policyId\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"name\":\"Eski\",\"percent\":5,\"priority\":0,\"stackable\":true}]}";
        QuoteDiscountSnapshot old = Assert.Single(QuotePolicyDiscount.Read(older).Items);
        Assert.Equal((null, false), (old.CustomerGroup, old.AutoApplied));
    }

    [Fact]
    public void Approval_is_required_only_when_the_smallest_threshold_is_exceeded()
    {
        var state = new QuoteDiscountState(
        [
            Percent(5m) with { Name = "Geniş", ApprovalAbovePercent = 30m }, Percent(5m) with { Name = "Dar", ApprovalAbovePercent = 10m }, Percent(5m),
        ]);

        Assert.Null(QuotePolicyDiscount.ApprovalReason(state, 10m));
        string reason = QuotePolicyDiscount.ApprovalReason(state, 10.01m)!;
        Assert.Contains("(Dar)", reason);
        Assert.DoesNotContain("Geniş", reason);
        Assert.Null(QuotePolicyDiscount.ApprovalReason(new QuoteDiscountState([Percent(50m)]), 50m));
    }

    [Fact]
    public void Percent_policies_apply_one_after_another_on_the_amount_left_after_the_volume_discount()
    {
        QuoteLine line = Line(1000m, volume: 50m);

        QuotePolicyDiscount.Result result = QuotePolicyDiscount.Evaluate(new QuoteDiscountState([Percent(10m), Percent(5m, 1)]), [line]);

        Assert.Equal(137.75m, result.PercentShares[line.StableKey]); // 950 -> 855 -> 812,25
        Assert.False(result.CapApplied);
    }

    [Fact]
    public void The_smallest_maximum_percent_limits_the_policy_discounts()
    {
        QuoteLine line = Line(1000m);

        QuotePolicyDiscount.Result result = QuotePolicyDiscount.Evaluate(
            new QuoteDiscountState([Percent(10m, max: 30m), Percent(10m, 1, 15m)]), [line]);

        Assert.Equal(150m, result.PercentShares[line.StableKey]);
        Assert.True(result.CapApplied);
    }

    [Fact]
    public void Package_components_surcharges_and_expenses_get_no_policy_discount()
    {
        QuoteLine component = Line(100m, role: "PackageChild");
        QuoteLine expense = Line(100m, kind: "Expense");
        QuoteLine surcharge = Line(100m);
        surcharge.SourceRuleId = Guid.NewGuid();

        QuotePolicyDiscount.Result result = QuotePolicyDiscount.Evaluate(
            new QuoteDiscountState([Percent(10m), Amount(50m, 50m)]), [component, expense, surcharge]);

        Assert.Empty(result.PercentShares);
        Assert.Equal((50m, 0m), (result.RequestedAmount, result.AllowedAmount));
        Assert.False(result.CapApplied);
    }

    [Fact]
    public void The_maximum_percent_leaves_room_for_the_amount_policy_from_one_time_lines_only()
    {
        QuoteLine oneTime = Line(1000m);
        QuoteLine monthly = Line(5000m, period: "Monthly");
        QuoteLine unselected = Line(2000m, role: "Optional");

        QuotePolicyDiscount.Result result = QuotePolicyDiscount.Evaluate(
            new QuoteDiscountState([Percent(10m), Amount(200m, 15m)]), [oneTime, monthly, unselected]);

        // Tek seferlik taban 1000 x %15 = 150; yüzde indirimi 100 düşülünce tutara 50 kalır.
        Assert.Equal((200m, 50m), (result.RequestedAmount, result.AllowedAmount));
        Assert.True(result.CapApplied);
        Assert.Equal(200m, result.PercentShares[unselected.StableKey]);
    }

    [Fact]
    public void Ids_are_deduplicated_and_invalid_items_are_rejected()
    {
        var id = Guid.NewGuid();

        Assert.Equal([id], QuotePolicyDiscount.ParseIds(new JsonArray(id.ToString(), id.ToString()))!);
        Assert.Null(QuotePolicyDiscount.ParseIds(new JsonArray("yanlis")));
        Assert.Null(QuotePolicyDiscount.ParseIds(new JsonArray(5)));
    }

    [Fact]
    public void Copies_survive_storage_and_an_empty_selection_is_stored_as_null()
    {
        var state = new QuoteDiscountState([Percent(10m, max: 15m)], true, 5m);

        QuoteDiscountState read = QuotePolicyDiscount.Read(QuotePolicyDiscount.Write(state));

        Assert.Equal(state.Items, read.Items);
        Assert.Equal((true, 5m), (read.CapApplied, read.AmountShortfall));
        Assert.Null(QuotePolicyDiscount.Write(new QuoteDiscountState([])));
    }
}
