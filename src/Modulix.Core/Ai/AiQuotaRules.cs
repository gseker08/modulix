using Modulix.Core.Contracts.Ai;

namespace Modulix.Core.Ai;

/// <summary>Tenant başına yapay zekâ kotası (ADR-0047 Kural 8); platform yapılandırmasıdır (<c>Ai:Quota</c>). Sıfır hiç çağrıya izin vermez.</summary>
public sealed record AiQuotaLimits(long DailyCalls = 100, long MonthlyCalls = 2000, long DailyTokens = 200_000, long MonthlyTokens = 3_000_000);

/// <summary>Bugünün ve bu ayın (UTC) tüketimi; aylık toplam bugünü içerir.</summary>
public sealed record AiUsageTotals(long DayCalls, long DayTokens, long MonthCalls, long MonthTokens);

public static class AiQuotaRules
{
    /// <summary>Sağlayıcının bildirdiği token sayısı bu sınıra çekilir (toplamlar taşmasın).</summary>
    public const int MaxTokensPerCall = 10_000_000;

    /// <summary>
    /// Kotada ayrılan token'ı sayılan durumlar: sonuç henüz yok ya da sağlayıcı isteği almış olabilir ama kullanım bildirmedi.
    /// Diğerlerinde bildirilen giriş ve çıkış token toplamı sayılır.
    /// </summary>
    public static IReadOnlyList<AiCallStatus> ReservedStatuses { get; } = [AiCallStatus.Pending, AiCallStatus.Timeout, AiCallStatus.Cancelled];

    public static DateTimeOffset DayStart(DateTimeOffset now)
    {
        DateTime utc = now.UtcDateTime;
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
    }

    public static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        DateTime utc = now.UtcDateTime;
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Bir çağrı ve <paramref name="reservedTokens"/> token daha kotaya sığıyor mu? Sınırın kendisi serbesttir.</summary>
    public static bool Allows(AiQuotaLimits limits, AiUsageTotals used, int reservedTokens) =>
        used.DayCalls + 1 <= limits.DailyCalls
        && used.MonthCalls + 1 <= limits.MonthlyCalls
        && used.DayTokens + reservedTokens <= limits.DailyTokens
        && used.MonthTokens + reservedTokens <= limits.MonthlyTokens;
}
