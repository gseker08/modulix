namespace Modulix.Core.Teams;

/// <summary>Ekibe atanmış rolün kimliği ve adı.</summary>
public sealed record TeamRoleRef(Guid Id, string Name);

/// <summary>Ekip listesi satırı; <paramref name="Roles"/> ekibe atanmış roller (ekip rolleri, ADR-0068).</summary>
public sealed record TeamSummary(
    Guid Id, string Name, string? Description, int MemberCount, bool IsPrimary = false, IReadOnlyList<TeamRoleRef>? Roles = null, Guid? BusinessUnitId = null)
{
    /// <summary>Departmanın otomatik varsayılan ekibi (ADR-0068): ad, üyelik ve silinme departmandan gelir.</summary>
    public bool IsDepartmentDefault => BusinessUnitId is not null;
}

/// <summary>Ekibin bir üyesi (üyelik kimliğiyle).</summary>
public sealed record TeamMemberSummary(Guid MembershipId, Guid UserId, string DisplayName, string Email);

public sealed record TeamDetail(
    Guid Id, string Name, string? Description, IReadOnlyList<TeamMemberSummary> Members, IReadOnlyList<TeamRoleRef>? Roles = null, Guid? BusinessUnitId = null)
{
    public bool IsDepartmentDefault => BusinessUnitId is not null;
}

/// <summary>
/// Aktif tenant'ın ekipleri (Y8). Çağıran <c>core.users.manage</c> iznine sahip olmalıdır (API denetler).
/// Geçersiz ad veya bu tenant'ta olmayan üyelik için <see cref="ArgumentException"/> (ParamName alan adıdır).
/// Değişiklikler <c>core.team</c> kaydı olarak denetim kaydına yazılır. Ekip silinince üyelikleri de silinir;
/// kayıtlar kişiye bağlı olduğu için onlara dokunulmaz. Departmanın varsayılan ekibi (<see cref="TeamSummary.IsDepartmentDefault"/>) elle yeniden
/// adlandırılamaz, silinemez, üyesi elle değiştirilemez (<see cref="Platform.UserAdministrationException"/> Conflict); kullanıcının ekiplerini
/// değiştiren yöntemler varsayılan ekipleri yok sayar.
/// Departmanla kısıtlı işlemi yapan (ADR-0026) için yönetilemeyen ekip (elle ekipte en az bir üyesi, departman ekibinde departmanı
/// kapsam dışında) listede yer almaz ve tek ekip işlemlerinde yokmuş gibi (null/false) döner; kullanıcıya eklenmek istenirse olmayan
/// ekiple aynı <see cref="ArgumentException"/> verilir. Kendini ekibe ekleyemez (<see cref="Platform.UserAdministrationException"/>
/// PermissionDenied). <see cref="GetMembershipTeamsAsync"/> üyenin bütün ekiplerini döndürür.
/// </summary>
public interface ITeamService
{
    /// <summary>Ada göre sıralı, üye sayılarıyla.</summary>
    Task<IReadOnlyList<TeamSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Ekip bu tenant'ta yoksa null.</summary>
    Task<TeamDetail?> GetAsync(Guid teamId, CancellationToken cancellationToken);

    Task<TeamDetail> CreateAsync(string name, string? description, CancellationToken cancellationToken);

    /// <summary>Ekip yoksa null.</summary>
    Task<TeamDetail?> UpdateAsync(Guid teamId, string? name, string? description, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid teamId, CancellationToken cancellationToken);

    /// <summary>Ekibin üyelerini verilen listeyle değiştirir. Ekip yoksa null.</summary>
    Task<TeamDetail?> SetMembersAsync(Guid teamId, IReadOnlyCollection<Guid> membershipIds, CancellationToken cancellationToken);

    /// <summary>Kişinin ekipleri (ada göre). Üyelik bu tenant'ta yoksa null.</summary>
    Task<IReadOnlyList<TeamSummary>?> GetMembershipTeamsAsync(Guid membershipId, CancellationToken cancellationToken);

    /// <summary>Kişinin ekiplerini verilen listeyle değiştirir. Üyelik bu tenant'ta yoksa false.</summary>
    Task<bool> SetMembershipTeamsAsync(Guid membershipId, IReadOnlyCollection<Guid> teamIds, CancellationToken cancellationToken);

    /// <summary>
    /// Kişinin birincil ekibini seçer (rapor kırılımında kayıt bu ekipte sayılır); <paramref name="teamId"/> null ise seçim kaldırılır ve en önce katıldığı
    /// ekip birincil sayılır. Üyelik bu tenant'ta yoksa false; kişi o ekipte değilse <see cref="ArgumentException"/>.
    /// </summary>
    Task<bool> SetPrimaryTeamAsync(Guid membershipId, Guid? teamId, CancellationToken cancellationToken);
}
