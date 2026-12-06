using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>Müşteri güzergâhı - taşıyıcı güzergâhı eşleşme kuralı (bellekte; veritabanı gerektirmez).</summary>
public class LaneMatchTests
{
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid CarrierA = Guid.NewGuid();
    private static readonly Guid CarrierB = Guid.NewGuid();

    private static Lane Make(Guid party, string role, string from, string to, string? mode = null, bool active = true, string fromCountry = "TR", string toCountry = "TR")
    {
        Lane lane = new()
        {
            PartyId = party,
            Role = role,
            OriginCity = from,
            OriginCountry = fromCountry,
            OriginKey = LaneNormalizer.Key(from),
            DestinationCity = to,
            DestinationCountry = toCountry,
            DestinationKey = LaneNormalizer.Key(to),
            TransportModeKey = mode,
            IsActive = active,
        };
        return lane;
    }

    private static List<Guid> Match(Lane source, params Lane[] others) =>
        [.. LaneMatch.Candidates(new[] { source }.Concat(others).AsQueryable(), source.Id).Select(l => l.Id)];

    [Fact]
    public void Matching_carrier_lane_is_returned()
    {
        Lane source = Make(Customer, Lane.CustomerRole, "İstanbul", "Ankara");
        Lane hit = Make(CarrierA, Lane.CarrierRole, "ISTANBUL".Replace("I", "İ"), "ankara");

        Assert.Equal([hit.Id], Match(source, hit));
    }

    [Fact]
    public void Reverse_direction_inactive_customer_and_other_routes_are_excluded()
    {
        Lane source = Make(Customer, Lane.CustomerRole, "İstanbul", "Ankara");
        Lane reverse = Make(CarrierA, Lane.CarrierRole, "Ankara", "İstanbul");
        Lane inactive = Make(CarrierA, Lane.CarrierRole, "İstanbul", "Ankara", active: false);
        Lane otherCustomer = Make(CarrierB, Lane.CustomerRole, "İstanbul", "Ankara");
        Lane otherCountry = Make(CarrierB, Lane.CarrierRole, "İstanbul", "Ankara", toCountry: "DE");

        Assert.Empty(Match(source, reverse, inactive, otherCustomer, otherCountry));
    }

    [Fact]
    public void Same_party_is_excluded()
    {
        Lane source = Make(Customer, Lane.CustomerRole, "İstanbul", "Ankara");
        Lane same = Make(Customer, Lane.CarrierRole, "İstanbul", "Ankara");

        Assert.Empty(Match(source, same));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "Ftl", true)]
    [InlineData("Ftl", null, true)]
    [InlineData("Ftl", "Ftl", true)]
    [InlineData("Ftl", "Ltl", false)]
    public void Transport_mode_is_a_wildcard_when_either_side_is_empty(string? customerMode, string? carrierMode, bool expected)
    {
        Lane source = Make(Customer, Lane.CustomerRole, "İstanbul", "Ankara", customerMode);
        Lane carrier = Make(CarrierA, Lane.CarrierRole, "İstanbul", "Ankara", carrierMode);

        Assert.Equal(expected, Match(source, carrier).Count == 1);
    }

    [Fact]
    public void Source_that_is_not_a_customer_lane_matches_nothing()
    {
        Lane source = Make(CarrierA, Lane.CarrierRole, "İstanbul", "Ankara");
        Lane other = Make(CarrierB, Lane.CarrierRole, "İstanbul", "Ankara");

        Assert.Empty(Match(source, other));
    }
}
