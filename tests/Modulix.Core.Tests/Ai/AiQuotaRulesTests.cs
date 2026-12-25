using Modulix.Core.Ai;
using Modulix.Core.Contracts.Ai;

namespace Modulix.Core.Tests.Ai;

public class AiQuotaRulesTests
{
    private static readonly AiQuotaLimits Limits = new(DailyCalls: 3, MonthlyCalls: 10, DailyTokens: 1000, MonthlyTokens: 5000);

    [Theory]
    [InlineData(2, 0, 2, 0, 100, true)] // günlük çağrıda son hak
    [InlineData(3, 0, 3, 0, 100, false)] // günlük çağrı doldu
    [InlineData(0, 0, 9, 0, 100, true)] // aylık çağrıda son hak
    [InlineData(0, 0, 10, 0, 100, false)] // aylık çağrı doldu
    [InlineData(0, 900, 0, 900, 100, true)] // günlük token tam sınır
    [InlineData(0, 901, 0, 901, 100, false)]
    [InlineData(0, 0, 0, 4900, 100, true)] // aylık token tam sınır
    [InlineData(0, 0, 0, 4901, 100, false)]
    public void Limits_are_inclusive_for_calls_and_tokens(long dayCalls, long dayTokens, long monthCalls, long monthTokens, int reserved, bool allowed) =>
        Assert.Equal(allowed, AiQuotaRules.Allows(Limits, new AiUsageTotals(dayCalls, dayTokens, monthCalls, monthTokens), reserved));

    [Fact]
    public void A_zero_limit_allows_nothing() =>
        Assert.False(AiQuotaRules.Allows(Limits with { DailyCalls = 0 }, new AiUsageTotals(0, 0, 0, 0), 1));

    [Theory]
    [InlineData(AiCallStatus.Pending, true)]
    [InlineData(AiCallStatus.Ok, false)]
    [InlineData(AiCallStatus.Timeout, true)]
    [InlineData(AiCallStatus.ProviderError, false)]
    [InlineData(AiCallStatus.Cancelled, true)]
    public void Unreported_calls_that_may_have_reached_the_provider_keep_the_reservation(AiCallStatus status, bool reserved) =>
        Assert.Equal(reserved, AiQuotaRules.ReservedStatuses.Contains(status));

    [Fact]
    public void Day_and_month_start_at_utc_midnight()
    {
        // Yerel saatte 1 Ocak, UTC'de hâlâ 31 Aralık.
        var now = new DateTimeOffset(2027, 1, 1, 2, 30, 0, TimeSpan.FromHours(3));

        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), AiQuotaRules.DayStart(now));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), AiQuotaRules.MonthStart(now));
    }
}
