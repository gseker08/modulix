using Modulix.Shared.Access;

namespace Modulix.Shared.Users;

// Kullanıcı yönetimi (/api/users) ile davet ve şifre sıfırlama bağlantılarının (/api/auth) sözleşmeleri.

public enum UserStatus
{
    Active = 1,
    Disabled = 2,

    /// <summary>Davet gönderildi, kişi henüz şifresini belirlemedi.</summary>
    Invited = 3,
}

/// <summary>Rolün kullanıcıya nereden geldiği (ADR-0026, ADR-0068).</summary>
public enum UserRoleSourceKind
{
    Direct = 0,
    Department = 1,
    Team = 2,
    DepartmentTeam = 3,
}

/// <summary>
/// Rol ve kaynağı. <see cref="SourceName"/> kaynak departman ya da ekip adıdır; doğrudan atamada ve işlemi yapanın göremediği
/// departmanda boştur.
/// </summary>
public sealed record UserRoleDto(
    Guid Id, string Name, bool IsSystem, string? ViaBusinessUnit = null, UserRoleSourceKind Source = UserRoleSourceKind.Direct, string? SourceName = null);

/// <summary>Devralınan (doğrudan atanmamış) rol; salt okunurdur, atama isteğine girmez.</summary>
public sealed record InheritedRoleDto(Guid Id, string Name, UserRoleSourceKind Source, string? SourceName);

/// <summary>
/// Kullanıcının etkin rolü ve kaynağı (ADR-0026): kaynağı <see cref="Source"/> söyler, <see cref="ViaBusinessUnit"/> yalnızca
/// departman kaynaklarında doludur. <see cref="Scope"/> rolün kayıt kapsamıdır.
/// </summary>
public sealed record UserRoleSourceDto(
    Guid Id, string Name, bool IsSystem, RecordScope Scope, string? ViaBusinessUnit,
    UserRoleSourceKind Source = UserRoleSourceKind.Direct, string? SourceName = null);

/// <summary>Kuruluşun bir üyesi. Kimlik <see cref="MembershipId"/>'dir; işlemler bu kimlikle yapılır.</summary>
public sealed record UserDto(
    Guid MembershipId,
    Guid UserId,
    string DisplayName,
    string Email,
    UserStatus Status,
    IReadOnlyList<UserRoleDto> Roles,
    DateTimeOffset CreatedAt,
    DateTimeOffset? InvitedAt,
    DateTimeOffset? LastSignInAt,
    bool IsLockedOut,
    bool IsCurrentUser,
    bool TwoFactorEnabled = false,
    string? BusinessUnitName = null,
    Guid? ManagerMembershipId = null,
    string? ManagerName = null,
    Guid? PositionId = null,
    string? PositionName = null,
    IReadOnlyList<InheritedRoleDto>? InheritedRoles = null)
{
    public bool IsAdministrator => Roles.Any(r => r.IsSystem);
}

/// <summary>Yönetici ataması (ADR-0070); boş değer yöneticiyi kaldırır.</summary>
public sealed record SetManagerRequest(Guid? ManagerMembershipId);

/// <summary>Pozisyon ataması (ADR-0071); boş değer pozisyonu kaldırır.</summary>
public sealed record SetPositionRequest(Guid? PositionId);

/// <summary>Pozisyon ağacının bir düğümü (ADR-0071); <c>MemberCount</c> destek erişimi hariçtir.</summary>
public sealed record PositionDto(Guid Id, Guid? ParentPositionId, string Name, bool IsActive, int MemberCount, long Version);

/// <summary>Pozisyon oluşturma/güncelleme isteği; güncellemede <c>Version</c> zorunludur.</summary>
public sealed record SavePositionRequest(string Name, Guid? ParentPositionId, bool IsActive, long Version);

/// <summary>Pozisyondaki üye.</summary>
public sealed record PositionMemberDto(Guid MembershipId, string DisplayName, string Email, UserStatus Status);

/// <summary>Doğrudan ast (ADR-0070).</summary>
public sealed record ManagerReportDto(Guid MembershipId, string DisplayName, string Email, UserStatus Status);

public sealed record UserPageResponse(IReadOnlyList<UserDto> Items, int Page, int PageSize, int TotalCount);

public sealed record InviteUserRequest(string Email, string DisplayName, IReadOnlyList<Guid>? RoleIds, Guid? BusinessUnitId = null);

/// <summary><see cref="ExistingAccount"/>: kişinin hesabı vardı; üyelik hemen etkin oldu ve bilgi e-postası gitti.</summary>
public sealed record InviteUserResponse(UserDto User, bool ExistingAccount);

/// <summary>Kişinin sorumlu olduğu bir kayıt türü; <see cref="Count"/> boşsa işlemi yapan bu kayıtları göremiyor.</summary>
public sealed record OwnedRecordsDto(string EntityKey, string Label, int? Count);

/// <summary>Kişinin bir geçerli izni ve onu veren roller.</summary>
public sealed record PermissionGrantDto(string Key, IReadOnlyList<UserRoleDto> GrantedBy);

/// <summary>
/// "Bu kullanıcı neye erişebilir": <see cref="Permissions"/> kişinin geçerli izinleri, <see cref="Assignable"/> tenant için
/// açık modüllerin tüm izinleri (ekran matrisi bunlarla çizer).
/// </summary>
public sealed record UserAccessDto(
    bool IsAdministrator,
    IReadOnlyList<PermissionDto> Assignable,
    IReadOnlyList<PermissionGrantDto> Permissions,
    RecordScope Scope = RecordScope.All,
    IReadOnlyList<string>? Teams = null,
    string? BusinessUnit = null,
    IReadOnlyList<RecordScope>? Scopes = null,
    IReadOnlyList<UserRoleSourceDto>? Roles = null);

/// <summary><see cref="TransferToMembershipId"/> verilirse kişinin kayıtları önce bu üyeye devredilir.</summary>
public sealed record DisableUserRequest(Guid? TransferToMembershipId);

/// <summary>"Yönetici yap" isteği; gerekçe isteğe bağlıdır (en çok 500 karakter) ve denetim kaydına yazılır.</summary>
public sealed record MakeAdministratorRequest(string? Reason);

/// <summary><see cref="Changed"/>: yönetici rolü bu istekle eklendi (kullanıcı zaten yöneticiyse <c>false</c>).</summary>
public sealed record MakeAdministratorResponse(bool Changed);

public sealed record TransferRecordsRequest(Guid ToMembershipId);

public sealed record TransferRecordsResponse(int Transferred);

public sealed record InvitationInfoResponse(string TenantName, string Email, string DisplayName);

public sealed record AcceptInvitationRequest(Guid MembershipId, string Token, string Password);

public sealed record ResetPasswordRequest(Guid UserId, string Token, string Password);

public static class UserLabels
{
    public static string Of(UserStatus status) => status switch
    {
        UserStatus.Active => "Etkin",
        UserStatus.Disabled => "Devre dışı",
        UserStatus.Invited => "Davet bekliyor",
        _ => status.ToString(),
    };
}
