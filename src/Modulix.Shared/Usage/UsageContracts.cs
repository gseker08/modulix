namespace Modulix.Shared.Usage;

/// <summary>Sınıra göre doluluk.</summary>
public enum UsageLevelDto
{
    Normal = 0,
    Near = 1,
    Reached = 2,
}

public enum UsageModuleStatusDto
{
    Active = 1,
    Expiring = 2,
    Grace = 3,
    ReadOnly = 4,
}

public enum UsageModuleSourceDto
{
    Plan = 1,
    Trial = 2,
    Additional = 3,
}

public sealed record UsagePlanDto(string Name, DateTimeOffset StartsAt, DateTimeOffset? ValidUntil);

/// <summary>Tek gösterge; <see cref="Limit"/> boşsa sınır yoktur.</summary>
public sealed record UsageMetricDto(string Key, long Value, long? Limit, UsageLevelDto Level);

/// <summary><c>GET /api/usage/summary</c>. <see cref="Plan"/> boşsa plan atanmamıştır.</summary>
public sealed record TenantUsageSummaryDto(UsagePlanDto? Plan, int ModuleCount, IReadOnlyList<UsageMetricDto> Metrics);

public sealed record UsageModuleDto(
    string Key,
    string Name,
    UsageModuleStatusDto Status,
    int? DaysLeft,
    DateTimeOffset? ValidUntil,
    DateTimeOffset? GraceEndsAt,
    UsageModuleSourceDto Source);

/// <summary><see cref="Count"/> boşsa kullanıcı bu kayıtları göremiyor.</summary>
public sealed record UsageRecordCountDto(string EntityKey, string Label, string ModuleName, int? Count);
