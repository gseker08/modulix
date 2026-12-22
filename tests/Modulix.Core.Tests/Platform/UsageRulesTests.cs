using Modulix.Core.Modules;
using Modulix.Core.Platform;

namespace Modulix.Core.Tests.Platform;

/// <summary>Kullanım ve plan ekranının saf kuralları: sınır eşikleri ve modül durumu.</summary>
public class UsageRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 10, UsageLevel.Normal)]
    [InlineData(7, 10, UsageLevel.Normal)]
    [InlineData(8, 10, UsageLevel.Near)]
    [InlineData(9, 10, UsageLevel.Near)]
    [InlineData(10, 10, UsageLevel.Reached)]
    [InlineData(11, 10, UsageLevel.Reached)]
    [InlineData(0, 0, UsageLevel.Reached)]
    public void LevelOf_SinirEsikleri(long value, long limit, UsageLevel expected) => Assert.Equal(expected, UsageRules.LevelOf(value, limit));

    [Fact]
    public void LevelOf_SinirsizdaHerZamanNormal() => Assert.Equal(UsageLevel.Normal, UsageRules.LevelOf(long.MaxValue, null));

    [Fact]
    public void ModuleStatusOf_EtkinVeSuresiYaklasan()
    {
        Assert.Equal((UsageModuleStatus.Active, (int?)null), UsageRules.ModuleStatusOf(EntitlementPhase.Active, null, Now, 30));
        Assert.Equal((UsageModuleStatus.Active, (int?)null), UsageRules.ModuleStatusOf(EntitlementPhase.Active, Now.AddDays(31), Now, 30));
        Assert.Equal((UsageModuleStatus.Expiring, (int?)30), UsageRules.ModuleStatusOf(EntitlementPhase.Active, Now.AddDays(30), Now, 30));
        // Kalan gün yukarı yuvarlanır.
        Assert.Equal((UsageModuleStatus.Expiring, (int?)10), UsageRules.ModuleStatusOf(EntitlementPhase.Active, Now.AddDays(9).AddHours(1), Now, 30));
        Assert.Equal((UsageModuleStatus.Expiring, (int?)1), UsageRules.ModuleStatusOf(EntitlementPhase.Active, Now, Now, 30));
    }

    [Fact]
    public void ModuleStatusOf_EkSureVeSaltOkunur()
    {
        Assert.Equal((UsageModuleStatus.Grace, (int?)null), UsageRules.ModuleStatusOf(EntitlementPhase.Grace, Now.AddDays(-1), Now, 30));
        Assert.Equal((UsageModuleStatus.ReadOnly, (int?)null), UsageRules.ModuleStatusOf(EntitlementPhase.ReadOnly, Now.AddDays(-60), Now, 30));
    }
}
