using System.Text.Json.Nodes;
using Modulix.Shared.Records;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Güzergâh ucu etiketi: Güzergâhlar listesi ve firma kartı aynı yardımcıyı kullanır; ülke kodu yalnız Türkiye dışında yazılır.</summary>
public class LogisticsLaneLabelTests
{
    [Theory]
    [InlineData("Bursa", "TR", "Bursa")]
    [InlineData("Bakü", "AZ", "Bakü (AZ)")]
    [InlineData("İzmir", null, "İzmir")]
    public void Lane_place_shows_the_country_code_only_outside_Turkey(string city, string? country, string expected)
    {
        var values = new JsonObject { ["originCity"] = city };
        if (country is not null) { values["originCountry"] = country; }
        var lane = new RecordResponse("logistics.lane", Guid.NewGuid(), 1, values);

        Assert.Equal(expected, LogisticsLabels.LanePlace(lane, "originCity", "originCountry"));
    }
}
