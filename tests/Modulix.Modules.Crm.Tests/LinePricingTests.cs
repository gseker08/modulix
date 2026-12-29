using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Satır fiyatı ve hacim indirimi kararı: elle fiyat, fiyatla ilgisiz güncelleme ve eski satırlar (veritabanı gerektirmez).</summary>
public class LinePricingTests
{
    // Saklı satır: 10 TRY sistem fiyatı, güncel katalog da 10 TRY.
    private static LinePriceInput Stored(bool? overridden = false, decimal? supplied = 10m, decimal stored = 10m, decimal? catalog = 10m,
        bool quantityChanged = false, bool canManual = false, decimal? previous = null) =>
        new(false, false, false, quantityChanged, false, supplied, stored, overridden, catalog, previous, canManual);

    private static LinePriceInput New(decimal? supplied, bool canManual = false) =>
        new(true, false, false, false, false, supplied, null, null, 10m, null, canManual);

    [Fact]
    public void A_new_line_without_a_price_gets_the_catalog_price_and_the_volume_discount()
    {
        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(New(null)));
        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(New(10m)));
    }

    [Fact]
    public void A_typed_price_is_manual_gets_no_volume_discount_and_needs_the_permission()
    {
        Assert.Equal(new LinePriceDecision(8m, true, LineVolumeAction.Clear), LinePricing.Decide(New(8m, canManual: true)));
        Assert.True(LinePricing.Decide(New(8m)).Denied);
    }

    [Fact]
    public void A_manual_line_keeps_its_price_and_no_discount_when_the_quantity_changes()
    {
        LinePriceInput input = Stored(overridden: true, supplied: 8m, stored: 8m, quantityChanged: true, canManual: true);

        Assert.Equal(new LinePriceDecision(8m, true, LineVolumeAction.Clear), LinePricing.Decide(input));
        Assert.True(LinePricing.Decide(input with { CanManual = false }).Denied);
        Assert.False(LinePricing.Decide(input with { CanManual = false, QuantityChanged = false }).Denied);
    }

    [Fact]
    public void An_empty_price_returns_a_manual_line_to_the_catalog_only_for_an_authorized_user()
    {
        LinePriceInput input = Stored(overridden: true, supplied: null, stored: 8m, canManual: true);

        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(input));
        Assert.Equal(new LinePriceDecision(8m, true, LineVolumeAction.Clear), LinePricing.Decide(input with { CanManual = false }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void An_unauthorized_quote_user_cannot_carry_a_manual_price_over_without_sending_it(bool? overridden)
    {
        LinePriceInput input = Stored(overridden, supplied: null, stored: 8m, previous: 10m);

        Assert.True(LinePricing.Decide(input with { QuantityChanged = true }).Denied);
        Assert.True(LinePricing.Decide(input with { UnitChanged = true }).Denied);
        Assert.True(LinePricing.Decide(input with { PackageRoleChanged = true }).Denied);
        Assert.False(LinePricing.Decide(input).Denied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void An_unauthorized_user_sending_the_new_catalog_price_gets_a_system_priced_line(bool? overridden)
    {
        LinePriceInput input = Stored(overridden, supplied: 10m, stored: 10m, quantityChanged: true, previous: 12m);

        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(input));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void An_opportunity_line_without_the_amount_permission_is_repriced_on_a_unit_change_only(bool? overridden)
    {
        LinePriceInput input = Stored(overridden, supplied: null, stored: 8m, previous: 10m) with { RepricesInsteadOfDenying = true };

        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(input with { UnitChanged = true }));
        Assert.Equal(new LinePriceDecision(8m, true, LineVolumeAction.Clear), LinePricing.Decide(input with { QuantityChanged = true }));
        Assert.Equal(
            new LinePriceDecision(8m, true, LineVolumeAction.Clear),
            LinePricing.Decide(input with { UnitChanged = true, CatalogPrice = null }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void An_unrelated_update_keeps_the_price_and_the_snapshot(bool? overridden)
    {
        LinePriceInput input = Stored(overridden, supplied: null, stored: 9m);

        Assert.Equal(new LinePriceDecision(9m, overridden, LineVolumeAction.Keep), LinePricing.Decide(input));
    }

    [Fact]
    public void A_system_priced_line_is_repriced_when_the_quantity_changes_even_if_the_old_price_is_sent_back()
    {
        LinePriceInput input = Stored(stored: 10m, supplied: 10m, catalog: 9m, quantityChanged: true);

        Assert.Equal(new LinePriceDecision(9m, false, LineVolumeAction.Apply), LinePricing.Decide(input));
    }

    [Fact]
    public void A_legacy_line_whose_price_differs_from_the_catalog_is_treated_as_manual()
    {
        LinePriceInput input = Stored(overridden: null, supplied: null, stored: 8m, quantityChanged: true, canManual: true, previous: 10m);

        Assert.True(LinePricing.NeedsPreviousCatalogPrice(input));
        Assert.Equal(new LinePriceDecision(8m, true, LineVolumeAction.Clear), LinePricing.Decide(input));
        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(input with { StoredPrice = 10m }));
    }

    [Fact]
    public void A_product_change_without_a_typed_price_starts_over_from_the_catalog()
    {
        LinePriceInput input = Stored(overridden: true, supplied: 8m, stored: 8m) with { ProductChanged = true };

        Assert.Equal(new LinePriceDecision(10m, false, LineVolumeAction.Apply), LinePricing.Decide(input));
    }
}
