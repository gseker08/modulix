using Modulix.Shared.Access;
using Modulix.Shared.Users;

namespace Modulix.Shared.Platform;

// Platform yönetimi (Y4) sözleşmeleri: /api/platform. Yalnızca platform yöneticisine açıktır.

public enum TenantState
{
    Active = 1,
    Closed = 2,

    /// <summary>Deneme: erişim açık (ADR-0028).</summary>
    Trial = 3,

    /// <summary>Askıda: erişim durur, veri silinmez (ADR-0028).</summary>
    Suspended = 4,
}

/// <summary>Modül hakkının kaynağı (ADR-0028).</summary>
public enum LicenseSource
{
    Manual = 1,
    Plan = 2,
    Trial = 3,
    Exception = 4,
}

public static class LicenseSourceText
{
    public static string Of(LicenseSource source) => source switch
    {
        LicenseSource.Manual => "Elle",
        LicenseSource.Plan => "Plan",
        LicenseSource.Trial => "Deneme",
        LicenseSource.Exception => "İstisna",
        _ => source.ToString(),
    };
}

/// <summary>
/// Firmanın bir modül hakkının koşulları (ADR-0028). <see cref="ValidUntil"/> bu dilimde yalnızca gösterilir; süre dolunca
/// hak kendiliğinden kapanmaz.
/// </summary>
public sealed record TenantEntitlementDto(string ModuleKey, bool IsEnabled, LicenseSource Source, DateTimeOffset? ValidUntil, string? Note);

/// <summary>Platform denetim kaydındaki bir satır (ADR-0028).</summary>
public sealed record PlatformAuditItemDto(
    Guid Id, DateTimeOffset OccurredAt, Guid ActorUserId, string? ActorName, string Action, Guid? TargetTenantId, string? TargetTenantName,
    string? Reason, string? Details);

public sealed record PlatformAuditPageResponse(IReadOnlyList<PlatformAuditItemDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Askıya alma ve kapatmada gerekçe zorunludur; yeniden açma ve etkinleştirmede isteğe bağlıdır.</summary>
public sealed record TenantReasonRequest(string? Reason = null);

public sealed record PlatformTenantDto(
    Guid Id,
    string Name,
    string Slug,
    TenantState Status,
    DateTimeOffset CreatedAt,
    int ActiveMemberCount,
    int? AdministratorCount,
    IReadOnlyList<string> EnabledModules,
    string? ProfileKey = null,
    DateTimeOffset? ProfileAppliedAt = null,
    IReadOnlyList<MissingDependencyDto>? MissingDependencies = null);

public sealed record PlatformTenantPageResponse(IReadOnlyList<PlatformTenantDto> Items, int Page, int PageSize, int TotalCount);

public sealed record TenantAdministratorDto(Guid MembershipId, string DisplayName, string Email, UserStatus Status);

/// <summary>Firmanın bir kullanıcısı (salt okunur); <see cref="IsAdministrator"/> Yönetici sistem rolü atanmış demektir.</summary>
public sealed record PlatformTenantMemberDto(
    Guid MembershipId,
    string DisplayName,
    string Email,
    string? Phone,
    UserStatus Status,
    IReadOnlyList<string> Roles,
    bool IsAdministrator,
    DateTimeOffset? LastSignInAt);

/// <summary>Firma kullanıcıları; <see cref="Truncated"/> doluysa <see cref="Total"/> listelenenden fazladır (en çok 200).</summary>
public sealed record PlatformTenantMembersDto(IReadOnlyList<PlatformTenantMemberDto> Items, int Total, bool Truncated);

public sealed record PlatformTenantDetailResponse(
    PlatformTenantDto Tenant, IReadOnlyList<TenantAdministratorDto> Administrators, IReadOnlyList<TenantEntitlementDto>? Entitlements = null);

/// <summary>
/// Firma açma. <see cref="RoleTemplates"/>: oluşturulacak hazır rollerin anahtarları (seçilen modüllerden).
/// <see cref="Profile"/>: uygulanacak sektör profili (Y9c); alanları ve liste değerleri seçilen modüllerde eklenir.
/// </summary>
public sealed record CreateTenantRequest(
    string Name,
    string Slug,
    IReadOnlyList<string>? Modules,
    IReadOnlyList<string>? RoleTemplates,
    string AdministratorEmail,
    string AdministratorName,
    string? Profile = null,
    bool Trial = false);

/// <summary><see cref="ExistingAccount"/>: yöneticinin hesabı vardı; davet yerine bilgi e-postası gitti.</summary>
public sealed record CreateTenantResponse(PlatformTenantDetailResponse Tenant, bool ExistingAccount);

public sealed record RenameTenantRequest(string Name);

public sealed record InviteTenantAdministratorRequest(string Email, string DisplayName);

public sealed record InviteTenantAdministratorResponse(TenantAdministratorDto Administrator, bool ExistingAccount);

/// <summary>
/// Modülün beyan ettiği bağımlılık (ADR-0051). <see cref="Required"/>: sağlayan modül açık olmadan bu modül açılamaz; değilse
/// modül çalışır, <see cref="Reason"/>'daki özellik eksik kalır.
/// </summary>
public sealed record ModuleDependencyDto(string ModuleKey, string DisplayName, bool Required, string Reason);

/// <summary>Firmada karşılanmayan bağımlılık (ADR-0051): <see cref="ModuleKey"/> açık, <see cref="DependencyKey"/> kapalı.</summary>
public sealed record MissingDependencyDto(string ModuleKey, string DependencyKey, bool Required, string Reason);

/// <summary>Bağımlılığı eksik firma: açık bir modülünün zorunlu bağımlılığı kapalı (<c>GET /api/platform/dependency-gaps</c>).</summary>
public sealed record PlatformDependencyGapDto(
    Guid TenantId, string TenantName, string TenantSlug, TenantState TenantStatus, IReadOnlyList<MissingDependencyDto> Missing);

/// <summary>Firma açma formu ve modül hakları için modül, hazır rolleri ve bağımlılıkları.</summary>
public sealed record PlatformModuleDto(
    string Key, string DisplayName, IReadOnlyList<RoleTemplateDto> Templates, IReadOnlyList<ModuleDependencyDto>? Dependencies = null);

/// <summary>
/// <see cref="ReadOnlyTemplate"/>: her firmada seçilebilen "Salt okur" rolü; izinleri açılan modüllere göre oluşur
/// (burada boştur).
/// </summary>
public sealed record PlatformModulesResponse(IReadOnlyList<PlatformModuleDto> Modules, RoleTemplateDto ReadOnlyTemplate);

/// <summary>Firmada modül açma veya kapatma (Y4b). Veri silinmez; değişiklik firmanın bir sonraki isteğinde geçerlidir.</summary>
/// <summary>
/// <see cref="Source"/>, <see cref="ValidUntil"/> ve <see cref="Note"/> yalnızca açarken geçerlidir (ADR-0028); boşsa mevcut
/// koşullar korunur (yeni hak: elle, süresiz). İstisna için not zorunludur; bitiş gelecekte olmalıdır.
/// <see cref="Reason"/> platform denetim kaydına yazılır; kapatırken ve süre uzatırken (bitişi ileri alma ya da kaldırma) zorunludur.
/// </summary>
public sealed record SetTenantModuleRequest(
    bool Enabled, LicenseSource? Source = null, DateTimeOffset? ValidUntil = null, string? Note = null, string? Reason = null);

/// <summary>Firma sayısı: durum ve adet.</summary>
public sealed record TenantStateCountDto(TenantState State, int Count);

/// <summary>
/// Platform genel bakışı (ADR-0028 Dilim 2): durumlara göre firma sayıları ve açık modül haklarının bitişi. Yaklaşan sayıları
/// birikimlidir (30 gün içindekiler 60 ve 90'a da dahildir); <see cref="Expired"/> bitişi geçmiş tüm haklar (ek sürede olanlar dahil), <see cref="ReadOnly"/> ek süresi de bitip salt okunura geçmiş haklardır.
/// </summary>
public sealed record PlatformOverviewResponse(
    IReadOnlyList<TenantStateCountDto> TenantCounts, int Expired, int ReadOnly, int ExpiringIn30Days, int ExpiringIn60Days, int ExpiringIn90Days);

/// <summary>Süre takvimindeki bir satır: bitiş tarihi olan açık modül hakkı.</summary>
public sealed record PlatformExpirationDto(
    Guid TenantId, string TenantName, string TenantSlug, TenantState TenantStatus, string ModuleKey, LicenseSource Source,
    DateTimeOffset ValidUntil, string? Note, Modulix.Shared.Access.LicensePhase Phase, DateTimeOffset GraceEndsAt);

/// <summary>
/// Katalogdaki bir modül (salt okunur). <see cref="EnabledTenantCount"/>: modülün açık olduğu açık firma sayısı;
/// çekirdek her firmada açık olduğu için boştur.
/// </summary>
public sealed record CatalogModuleDto(
    string Key,
    string DisplayName,
    bool IsAlwaysEnabled,
    int? EnabledTenantCount,
    IReadOnlyList<PermissionDto> Permissions,
    IReadOnlyList<RoleTemplateDto> Templates,
    IReadOnlyList<ModuleDependencyDto>? Dependencies = null);

public static class TenantStateText
{
    public static string Of(TenantState state) => state switch
    {
        TenantState.Active => "Açık",
        TenantState.Closed => "Kapalı",
        TenantState.Trial => "Deneme",
        TenantState.Suspended => "Askıda",
        _ => state.ToString(),
    };
}

/// <summary>Telefonunu ve kurtarma kodlarını kaybeden kişinin iki adımlı doğrulamasını sıfırlar (Y7b).</summary>
public sealed record ResetTwoFactorRequest(string Email);

/// <summary>
/// Bir kayıt türündeki görünürlük tavanı (ADR-0030): firmanın rolleri bu türde <c>MaxScope</c>'tan geniş kapsam alamaz.
/// <c>AppliesToAdministrators</c> doluysa tavan Yönetici rolünü de bağlar; varsayılan olarak yönetici muaftır.
/// </summary>
public sealed record ScopeLimitDto(string EntityKey, RecordScope MaxScope, bool AppliesToAdministrators = false);

/// <summary>Tavan konabilecek kayıt türü (firmada açık modüllerin, kapsamı türe göre ayarlanabilen türleri).</summary>
public sealed record ScopeLimitTypeDto(string EntityKey, string ModuleKey, string Label);

public sealed record TenantScopeLimitsResponse(IReadOnlyList<ScopeLimitDto> Limits, IReadOnlyList<ScopeLimitTypeDto> Types);

/// <summary>Tavan kümesini değiştirir: listede olmayan türün tavanı kalkar. <c>Reason</c> platform denetim kaydına yazılır.</summary>
public sealed record SetScopeLimitsRequest(IReadOnlyList<ScopeLimitDto> Limits, string? Reason = null);

/// <summary><c>AffectedRoleCount</c>: yeni tavanların kapsamı aştığı, okuma tarafında kısılacak yönetici olmayan rol sayısı.</summary>
public sealed record SetScopeLimitsResponse(IReadOnlyList<ScopeLimitDto> Limits, int AffectedRoleCount);

/// <summary>
/// Bir türde önerilen tavan kümesinin etkisi (kaydetmeden önce). <c>AffectedRoles</c>: önerilen tavanı aşan yönetici olmayan roller.
/// "Yeni kısılan": bugünkü tavanlarla kısılmayıp önerilenle kısılan etkin üye/yönetici; "serbest kalan": tersi.
/// </summary>
public sealed record ScopeImpactDto(
    string EntityKey, int AffectedRoles, int NewlyRestrictedMembers, int ReleasedMembers, int NewlyRestrictedAdministrators, int ReleasedAdministrators);

/// <summary>Önizleme sonucu; toplamlar farklı kişileri sayar. Hiçbir şey yazılmaz (<c>POST .../scope-limits/preview</c>, gövde <see cref="SetScopeLimitsRequest"/>).</summary>
public sealed record ScopeLimitsPreviewResponse(
    IReadOnlyList<ScopeImpactDto> Types,
    int AffectedRoleCount,
    int NewlyRestrictedMemberCount,
    int ReleasedMemberCount,
    int NewlyRestrictedAdministratorCount,
    int ReleasedAdministratorCount);
