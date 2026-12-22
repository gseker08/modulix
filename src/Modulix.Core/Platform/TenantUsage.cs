using Modulix.Core.Modules;

namespace Modulix.Core.Platform;

/// <summary>Kullanım ekranındaki gösterge anahtarları.</summary>
public static class UsageMetricKeys
{
    public const string Seats = "seats";
    public const string Storage = "storage";
    public const string EmailsThisMonth = "emails";
    public const string Mailboxes = "mailboxes";
    public const string Webhooks = "webhooks";
    public const string CustomFields = "customFields";
    public const string AutomationRules = "automationRules";
}

/// <summary>Sınıra göre doluluk.</summary>
public enum UsageLevel
{
    Normal = 0,
    Near = 1,
    Reached = 2,
}

/// <summary>Modülün lisans durumu (kullanım ekranı).</summary>
public enum UsageModuleStatus
{
    Active = 1,
    Expiring = 2,
    Grace = 3,
    ReadOnly = 4,
}

/// <summary>Tek gösterge; <see cref="Limit"/> boşsa sınır yoktur.</summary>
public sealed record UsageMetric(string Key, long Value, long? Limit);

public sealed record UsagePlan(string Name, DateTimeOffset StartsAt, DateTimeOffset? ValidUntil);

public sealed record TenantUsageSummary(UsagePlan? Plan, int ModuleCount, IReadOnlyList<UsageMetric> Metrics);

public sealed record UsageModule(
    string ModuleKey, EntitlementPhase Phase, DateTimeOffset? ValidUntil, DateTimeOffset? GraceEndsAt, EntitlementSource Source);

/// <summary>Kayıt türü başına sayı; <see cref="Count"/> boşsa bakan kullanıcı bu kayıtları göremiyor.</summary>
public sealed record UsageRecordCount(string EntityKey, string ModuleKey, string Label, int? Count);

/// <summary>
/// Firmanın kendi kullanımını ve planını okuması (salt okunur). Tenant oturumdan gelir; platform iç notları (abonelik ve istisna
/// gerekçesi, modül hakkı notu) hiçbir sonuçta yoktur.
/// </summary>
public interface ITenantUsage
{
    Task<TenantUsageSummary> GetSummaryAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<UsageModule>> GetModulesAsync(CancellationToken cancellationToken);

    /// <summary>Açık modüllerin kayıt sayıları, bakan kullanıcının yetkisi ve kayıt kapsamıyla.</summary>
    Task<IReadOnlyList<UsageRecordCount>> GetRecordsAsync(CancellationToken cancellationToken);
}

/// <summary>Kullanım ekranının saf kuralları.</summary>
public static class UsageRules
{
    /// <summary>Sınırın bu yüzdesine ulaşınca "sınıra yakın" sayılır.</summary>
    public const int NearPercent = 80;

    public static UsageLevel LevelOf(long value, long? limit)
    {
        if (limit is not { } max)
        {
            return UsageLevel.Normal;
        }

        if (value >= max)
        {
            return UsageLevel.Reached;
        }

        return value * 100 >= max * NearPercent ? UsageLevel.Near : UsageLevel.Normal;
    }

    /// <summary>
    /// Modül durumu. Bitişe <paramref name="warningDays"/> gün ya da daha az kalan etkin hak "süresi yaklaşıyor" sayılır; kalan gün
    /// yukarı yuvarlanır ve yalnızca bu durumda döner.
    /// </summary>
    public static (UsageModuleStatus Status, int? DaysLeft) ModuleStatusOf(
        EntitlementPhase phase, DateTimeOffset? validUntil, DateTimeOffset now, int warningDays) => phase switch
        {
            EntitlementPhase.ReadOnly => (UsageModuleStatus.ReadOnly, null),
            EntitlementPhase.Grace => (UsageModuleStatus.Grace, null),
            _ when validUntil is { } until && until <= now.AddDays(warningDays) =>
                (UsageModuleStatus.Expiring, Math.Max(1, (int)Math.Ceiling((until - now).TotalDays))),
            _ => (UsageModuleStatus.Active, null),
        };
}
