namespace Modulix.Shared.Platform;

// Plan, abonelik ve limit sözleşmeleri (ADR-0028 Dilim 4): /api/platform/plans ve /api/platform/tenants/{id}/plan.

/// <summary>Plan. <see cref="Limits"/>'te olmayan limit sınırsızdır; <see cref="SubscriberCount"/> geçerli abone firma sayısıdır.</summary>
public sealed record PlanDto(
    Guid Id, string Key, string Name, bool IsActive, IReadOnlyList<string> Modules, IReadOnlyDictionary<string, int> Limits, int SubscriberCount,
    IReadOnlyList<string>? ExcludedFeatures = null);

/// <summary>
/// Plan oluşturma/güncelleme. Anahtar yalnızca oluştururken kullanılır, sonradan değişmez. <see cref="ExcludedFeatures"/> planın dışladığı
/// modül bölümleridir (ADR-0062 dilim 2); <c>null</c> mevcut dışlamayı değiştirmez.
/// </summary>
public sealed record SavePlanRequest(
    string Key, string Name, IReadOnlyList<string>? Modules = null, IReadOnlyDictionary<string, int>? Limits = null, bool IsActive = true,
    IReadOnlyList<string>? ExcludedFeatures = null);

/// <summary>Satışa konu limit tanımı (ekranda alan adı için).</summary>
public sealed record LimitDefinitionDto(string Key, string Name);

/// <summary>Katalogdaki bir modül bölümü (plan editöründe gruplamak için): anahtar, modül, ad ve bağlı olduğu bölümler.</summary>
public sealed record FeatureDefinitionDto(string Key, string ModuleKey, string Name, IReadOnlyList<string> DependsOn);

public sealed record PlansResponse(IReadOnlyList<PlanDto> Plans, IReadOnlyList<LimitDefinitionDto> Limits, IReadOnlyList<FeatureDefinitionDto>? Features = null);

/// <summary>Firmadaki bir bölümün lisansı: planın izni, geçerli istisna ve etkin sonuç (<see cref="Licensed"/>).</summary>
public sealed record TenantFeatureLicenseDto(
    string FeatureKey,
    string ModuleKey,
    string Name,
    bool PlanAllows,
    bool? OverrideAllow,
    string? OverrideReason,
    DateTimeOffset? OverrideCreatedAt,
    bool Licensed);

/// <summary>Firmanın bölüm lisansı. <see cref="PlanKey"/> boşsa geçerli abonelik yoktur (kısıt yok).</summary>
public sealed record TenantFeatureLicenseResponse(string? PlanKey, string? PlanName, IReadOnlyList<TenantFeatureLicenseDto> Features);

/// <summary>Firma bölüm lisansı istisnası: <see cref="Allow"/> plan dışlasa da izin verir, değilse plan izin verse de yasaklar; gerekçe zorunludur.</summary>
public sealed record SetFeatureLicenseRequest(bool Allow, string Reason);

public sealed record RevokeFeatureLicenseRequest(string Reason);

public enum LimitSourceDto
{
    None = 0,
    Plan = 1,
    Override = 2,
}

public sealed record SubscriptionDto(Guid PlanId, string PlanKey, string PlanName, DateTimeOffset StartsAt, DateTimeOffset? ValidUntil);

/// <summary>Limitin firmadaki durumu. <see cref="Limit"/> boşsa sınırsız; <see cref="Usage"/> güncel kullanımdır.</summary>
public sealed record TenantLimitDto(string Key, string Name, int? Limit, LimitSourceDto Source, DateTimeOffset? OverrideUntil, int Usage);

public sealed record TenantPlanResponse(SubscriptionDto? Subscription, IReadOnlyList<TenantLimitDto> Limits);

/// <summary>Plan atama: gerekçe zorunludur; <see cref="ValidUntil"/> boşsa süresiz.</summary>
public sealed record AssignPlanRequest(string PlanKey, string Reason, DateTimeOffset? ValidUntil = null);

/// <summary>Limit istisnası: gerekçe ve gelecekte bir bitiş zorunludur.</summary>
public sealed record SetLimitOverrideRequest(int Value, DateTimeOffset ValidUntil, string Reason);

public sealed record RevokeLimitOverrideRequest(string Reason);

// Platform ekibi (ADR-0028 Dilim 5): /api/platform/team. Roller: Support, Operations, Finance (atanabilir) ve Owner (yalnızca komut satırıyla).

public static class PlatformRoleNames
{
    public const string Support = "Support";
    public const string Operations = "Operations";
    public const string Finance = "Finance";
    public const string Owner = "Owner";

    public static string TextOf(string role) => role switch
    {
        Support => "Destek",
        Operations => "Operasyon",
        Finance => "Finans",
        Owner => "Platform sahibi",
        _ => role,
    };
}

public sealed record PlatformTeamMemberDto(Guid UserId, string DisplayName, string Email, IReadOnlyList<string> Roles, bool TwoFactorEnabled);

/// <summary>Rolleri değiştirir; boş liste üyenin platform erişimini kapatır (hesap ve verisi kalır).</summary>
public sealed record SetPlatformRolesRequest(IReadOnlyList<string>? Roles);

/// <summary>Kayıtlı bir hesabı e-postasıyla ekibe ekler (hesap burada açılmaz).</summary>
public sealed record AddPlatformMemberRequest(string Email, IReadOnlyList<string>? Roles);
