namespace Modulix.Core.Organization;

/// <summary>Departmanın iletişim alanları ve yöneticisi. <see cref="ManagerName"/> yöneticinin görünen adıdır.</summary>
public sealed record BusinessUnitProfile(
    string? Division, string? Phone, string? Email, string? Website, string? Address, Guid? ManagerMembershipId, string? ManagerName);

/// <summary>Güncelleme isteğindeki iletişim alanları ve yönetici (boş değer alanı temizler).</summary>
public sealed record BusinessUnitContact(
    string? Division, string? Phone, string? Email, string? Website, string? Address, Guid? ManagerMembershipId);

/// <summary>
/// Departman listesi satırı. <see cref="PathNames"/> kökten kendine adlardır (ör. "Merkez › Marmara Bayi").
/// </summary>
public sealed record BusinessUnitSummary(
    Guid Id,
    Guid? ParentId,
    string Name,
    string? Code,
    string Kind,
    int Depth,
    bool IsActive,
    int MemberCount,
    string PathNames,
    BusinessUnitProfile? Profile = null);

/// <summary>
/// Üst departman değişikliğinin etkisi; hiçbir şeyi değiştirmeyen önizleme. <see cref="MovedUnitCount"/> taşınan departman ile
/// altındaki departmanların toplamıdır; <see cref="AffectedUserCount"/> bu departmanlardaki kullanıcılardır (devre dışılar dahil).
/// <see cref="GainedRoles"/>/<see cref="LostRoles"/> üst zincirden "alt departmanlara da uygula" ile devralınan rollerin farkıdır.
/// </summary>
public sealed record BusinessUnitParentChangePreview(
    Guid BusinessUnitId,
    string Name,
    Guid? CurrentParentId,
    string CurrentPath,
    Guid NewParentId,
    string NewPath,
    bool IsChange,
    int MovedUnitCount,
    int AffectedUserCount,
    IReadOnlyList<string> GainedRoles,
    IReadOnlyList<string> LostRoles,
    IReadOnlyList<string> Warnings);

/// <summary>Departmanın bir üyesi (üyelik kimliğiyle).</summary>
public sealed record BusinessUnitMemberSummary(Guid MembershipId, Guid UserId, string DisplayName, string Email);

/// <summary><paramref name="DefaultTeamId"/> departmanın otomatik varsayılan ekibidir (ADR-0068); henüz yoksa null.</summary>
public sealed record BusinessUnitDetail(BusinessUnitSummary Unit, IReadOnlyList<BusinessUnitMemberSummary> Members, Guid? DefaultTeamId = null);

/// <summary>Kullanıcının departmanı.</summary>
public sealed record MembershipBusinessUnit(Guid Id, string Name, string PathNames, string Kind, bool IsActive);

/// <summary>
/// İstek kurallara uygun ama ağacın durumuyla çelişiyor: aynı üst departmanda aynı ad, üyesi veya açık alt departmanı olan
/// departmanı kapatmak gibi. API 409 döner.
/// </summary>
public sealed class BusinessUnitConflictException(string message) : Exception(message);

/// <summary>
/// Aktif tenant'ın departman ağacı (ADR-0026). Çağıran <c>core.users.manage</c> iznine sahip olmalıdır (API denetler).
/// Geçersiz alan için <see cref="ArgumentException"/> (ParamName alan adıdır), ağaç kuralı çatışması için
/// <see cref="BusinessUnitConflictException"/>. Değişiklikler <c>core.businessunit</c> (departman) ve <c>core.membership</c>
/// (kullanıcının departmanı) kaydı olarak denetim kaydına yazılır.
///
/// Kurallar: tenant'ın tek kök departmanı vardır ve kapatılamaz; üst departman etkin olmalıdır; ağaç en fazla sekiz seviyedir (kök dahil, derinlik 0..7);
/// aynı üst departmanda aynı ad kullanılamaz; üyesi veya etkin alt departmanı olan departman kapatılamaz; kapalı departmana
/// kullanıcı atanamaz. Yalnızca boş, kapalı, kök olmayan departman silinebilir (<see cref="DeleteAsync"/>).
/// </summary>
public interface IBusinessUnitService
{
    /// <summary>Ağacın tamamı (kapalılar dahil), seviye ve ada göre sıralı.</summary>
    Task<IReadOnlyList<BusinessUnitSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Departman bu tenant'ta yoksa null.</summary>
    Task<BusinessUnitDetail?> GetAsync(Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>Üst departman bu tenant'ta yoksa null.</summary>
    Task<BusinessUnitDetail?> CreateAsync(Guid parentId, string name, string? code, string kind, CancellationToken cancellationToken);

    /// <summary>
    /// Ad, kod, tür, iletişim alanları ve yönetici değişir; ağaçtaki yeri değişmez (bkz. <see cref="ChangeParentAsync"/>).
    /// <paramref name="contact"/> null ise iletişim alanlarına ve yöneticiye dokunulmaz. Yönetici aynı tenant'ın etkin üyeliği
    /// olmalıdır (destek erişimi değil). Departman yoksa null.
    /// </summary>
    Task<BusinessUnitDetail?> UpdateAsync(
        Guid businessUnitId, string name, string? code, string kind, CancellationToken cancellationToken, BusinessUnitContact? contact = null);

    /// <summary>
    /// Üst departman değişikliğinin önizlemesi; yazmaz ve denetim kaydı bırakmaz. Aynı ağaç kurallarını uygular (ihlalde
    /// <see cref="BusinessUnitConflictException"/>). Departman ya da hedef bu tenant'ta yoksa ya da işlemcinin kapsamı dışındaysa null.
    /// </summary>
    Task<BusinessUnitParentChangePreview?> PreviewParentChangeAsync(Guid businessUnitId, Guid newParentId, CancellationToken cancellationToken);

    /// <summary>
    /// Departmanı (alt ağacıyla) başka bir üst departmanın altına taşır. Gerekçe zorunludur (<see cref="ArgumentException"/>,
    /// ParamName "reason"); kök, kendi/torun altı, kapalı hedef, derinlik sınırı ve aynı ad <see cref="BusinessUnitConflictException"/>
    /// verir. Hedef mevcut üst departmansa hiçbir şey yazılmaz. Taşıma ayrı bir denetim kaydı (gerekçe, önceki/sonraki üst, yol,
    /// taşınan sayısı) bırakır. Departman ya da hedef yoksa ya da kapsam dışıysa null.
    /// </summary>
    Task<BusinessUnitDetail?> ChangeParentAsync(Guid businessUnitId, Guid newParentId, string? reason, CancellationToken cancellationToken);

    /// <summary>Departmanı kapatır ya da yeniden açar. Departman yoksa null.</summary>
    Task<BusinessUnitDetail?> SetActiveAsync(Guid businessUnitId, bool isActive, CancellationToken cancellationToken);

    /// <summary>
    /// Boş departmanı siler (ADR-0026). Departman yoksa ya da işlemcinin kapsamı dışındaysa <c>false</c>. Kök, açık, alt departmanı (kapalı dahil),
    /// üyesi (devre dışı dahil) ya da rol ataması olan departman ve bir modülün "kullanımda" dediği departman
    /// (<see cref="Contracts.Tenancy.IBusinessUnitUsage"/>) <see cref="BusinessUnitConflictException"/> verir. Silme, önceki durumla denetim kaydına yazılır.
    /// </summary>
    Task<bool> DeleteAsync(Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>Kullanıcının departmanı. Üyelik bu tenant'ta yoksa null.</summary>
    Task<MembershipBusinessUnit?> GetMembershipBusinessUnitAsync(Guid membershipId, CancellationToken cancellationToken);

    /// <summary>
    /// Kullanıcıyı departmana taşır. Bu, kullanıcının sahip olduğu kayıtların görünürlüğünü değiştirir (ADR-0026 K7); bu dilimde
    /// kapsam henüz departmana bağlı değildir. Üyelik bu tenant'ta yoksa false.
    /// </summary>
    /// <remarks>
    /// <paramref name="reason"/> ve <paramref name="recordsNote"/> (kayıtların ne olduğu: kullanıcıyla taşındı / kime devredildi)
    /// denetim kaydına yazılır. Kayıt kararı, gerekçe ve yetki kuralları <c>IUserAdministration.ChangeBusinessUnitAsync</c>'tedir;
    /// bu metot yalnızca ağaç kurallarını (var olma, etkin departman) uygular.
    /// </remarks>
    Task<bool> SetMembershipBusinessUnitAsync(
        Guid membershipId, Guid businessUnitId, CancellationToken cancellationToken, string? reason = null, string? recordsNote = null);

    /// <summary>Departman kimliğinin bu tenant'ta olup olmadığı ve etkin olup olmadığı (taşıma öncesi doğrulama için).</summary>
    Task<BusinessUnitSummary?> FindAsync(Guid businessUnitId, CancellationToken cancellationToken);
}
