namespace Modulix.Shared.Users;

// Ekipler (/api/teams, Y8). Ekip, "ekibinin kayıtları" kapsamındaki kişinin hangi kayıtları göreceğini belirler.

/// <summary>Ekibe atanmış rolün kimliği ve adı.</summary>
public sealed record TeamRoleRefDto(Guid Id, string Name);

public sealed record TeamDto(
    Guid Id, string Name, string? Description, int MemberCount, bool IsPrimary = false, IReadOnlyList<TeamRoleRefDto>? Roles = null, Guid? BusinessUnitId = null, bool IsDepartmentDefault = false);

public sealed record TeamMemberDto(Guid MembershipId, Guid UserId, string DisplayName, string Email);

public sealed record TeamDetailDto(
    Guid Id, string Name, string? Description, IReadOnlyList<TeamMemberDto> Members, IReadOnlyList<TeamRoleRefDto>? Roles = null, Guid? BusinessUnitId = null, bool IsDepartmentDefault = false);

/// <summary>Ekibe atanmış rol (ayrıntı: kapsam).</summary>
public sealed record TeamRoleDto(Guid RoleId, string RoleName, Access.RecordScope Scope);

/// <summary>Ekibin rollerini verilen listeyle değiştirir (ekip rolleri, ADR-0068).</summary>
public sealed record SetTeamRolesRequest(IReadOnlyList<Guid> RoleIds);

public sealed record SaveTeamRequest(string Name, string? Description);

public sealed record SetTeamMembersRequest(IReadOnlyList<Guid> MembershipIds);

public sealed record SetMembershipTeamsRequest(IReadOnlyList<Guid> TeamIds);

/// <summary>Kişinin birincil ekibi (rapor kırılımı); <c>TeamId</c> null seçimi kaldırır (en önce katıldığı ekip geçerli olur).</summary>
public sealed record SetPrimaryTeamRequest(Guid? TeamId);
