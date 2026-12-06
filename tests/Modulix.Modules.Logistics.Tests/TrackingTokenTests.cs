using Modulix.Modules.Logistics.Lifecycle;

namespace Modulix.Modules.Logistics.Tests;

public sealed class TrackingTokenTests
{
    [Fact]
    public void Create_43KarakterVeGecerliBicimde()
    {
        string token = TrackingToken.Create();

        Assert.Equal(43, token.Length);
        Assert.True(TrackingToken.LooksValid(token));
    }

    [Fact]
    public void Create_IkiUretimFarkliDir()
    {
        Assert.NotEqual(TrackingToken.Create(), TrackingToken.Create());
    }

    [Fact]
    public void Hash_BelirleyiciVe64KucukHex()
    {
        string token = TrackingToken.Create();
        string hash = TrackingToken.Hash(token);

        Assert.Equal(hash, TrackingToken.Hash(token));
        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kisa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa+")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa=")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa ")]
    public void LooksValid_YanlisBicimleriReddeder(string? token)
    {
        Assert.False(TrackingToken.LooksValid(token));
    }

    [Fact]
    public void TrackingWindow_KapanmamisSevkiyatAcik()
    {
        Assert.True(TrackingWindow.IsOpen(null, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TrackingWindow_Tam30uncuGunAcikSonrasiKapali()
    {
        DateTimeOffset closed = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

        Assert.True(TrackingWindow.IsOpen(closed, closed.AddDays(30)));
        Assert.False(TrackingWindow.IsOpen(closed, closed.AddDays(30).AddSeconds(1)));
    }
}
