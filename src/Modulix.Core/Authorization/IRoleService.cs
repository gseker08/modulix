using Modulix.Core.Contracts.Authorization;

namespace Modulix.Core.Authorization;

/// <summary>
/// Rol özeti. Sistem rolünde (<see cref="IsSystem"/>) <see cref="Permissions"/> boştur: rol, tenant için açık
/// tüm modüllerin tüm izinlerini verir. <see cref="MemberCount"/> yalnızca listede doldurulur.
/// </summary>
public sealed record RoleSummary(Guid Id, string Name, IReadOnlyList<string> Permissions, bool IsSystem = false, int MemberCount = 0)
{
    /// <summary>Kayıt kapsamı (Y8).</summary>
    public RecordScope Scope { get; init; } = RecordScope.All;

    /// <summary>Rolün kullanıcıya, departmana ya da ikisine atanabilmesi (ADR-0026).</summary>
    public RoleAssignLevel AssignLevel { get; init; } = RoleAssignLevel.User;

    /// <summary>Rolün atandığı departman sayısı; yalnızca listede doldurulur.</summary>
    public int UnitCount { get; init; }

    /// <summary>Rolün atandığı ekip sayısı; yalnızca listede doldurulur.</summary>
    public int TeamCount { get; init; }

    /// <summary>Kapsam dışı ortak firma/kişiler gizlenir mi (ADR-0026 K8).</summary>
    public bool HideOutOfScopeShared { get; init; }

    /// <summary>Kayıt türüne göre kapsam istisnaları (ADR-0030 K2); anahtar kayıt türüdür. Olmayan türde <see cref="Scope"/> geçerlidir.</summary>
    public IReadOnlyDictionary<string, RecordScope> ScopeOverrides { get; init; } = new Dictionary<string, RecordScope>();

    /// <summary>İşlem başına erişim düzeyi hücreleri (ADR-0030 eki); tür, işlem sırasıyla sıralıdır. Hücresi olmayan işlemde okuma düzeyi geçerlidir.</summary>
    public IReadOnlyList<RoleOperationScope> OperationScopes { get; init; } = [];
}

/// <summary>Rolün bir kayıt türünde güncelleme, silme ya da atama için erişim düzeyi hücresi; okuma düzeyi hücre olmaz.</summary>
public sealed record RoleOperationScope(string EntityKey, RecordScopeOperation Operation, RecordScope Scope);

/// <summary>
/// Rolde kapsamı ayarlanabilen kayıt türü ve platformun o tür için koyduğu tavan (ADR-0030 K9); tavan yoksa
/// <see cref="MaxScope"/> <c>null</c>'dır. Liste firmada açık modüllerin türlerinden oluşur.
/// </summary>
public sealed record RoleScopeType(string EntityKey, string ModuleKey, string Label, RecordScope? MaxScope);

/// <summary>Departmana atanmış rol (ADR-0026 K6).</summary>
public sealed record BusinessUnitRoleAssignment(Guid RoleId, string RoleName, RecordScope Scope, bool InheritToChildren);

/// <summary>Ekibe atanmış rol (ekip rolleri, ADR-0068): ekibin her üyesi rolün izinlerini ve kapsamını alır.</summary>
public sealed record TeamRoleAssignment(Guid RoleId, string RoleName, RecordScope Scope);

/// <summary>Departmana atanacak rol ve alt departmanlara inip inmeyeceği.</summary>
public sealed record BusinessUnitRoleRequest(Guid RoleId, bool InheritToChildren = false);

/// <summary>
/// İstek kurallara uygun ama tenant'ın durumuyla çelişiyor: sistem rolünü düzenlemek veya son yöneticinin
/// yönetici rolünü kaldırmak gibi. API 409 döner.
/// </summary>
public sealed class RoleConflictException(string message) : Exception(message);

/// <summary>
/// Aktif tenant'ın rolleri ve üyelik rol atamaları. Aktif tenant yoksa yazma işlemleri
/// <see cref="InvalidOperationException"/> fırlatır. Geçersiz ad, katalogda olmayan izin veya
/// tenant'ta bulunmayan rol için <see cref="ArgumentException"/>, sistem rolünü değiştirme veya
/// son yöneticiyi kaldırma için <see cref="RoleConflictException"/> fırlatır.
/// Rol ve atama değişiklikleri denetim kaydına yazılır.
///
/// <c>actingMembershipId</c> verilirse (kullanıcı isteği) yetki yükseltmeye karşı kural uygulanır: yönetici olmayan kişi
/// bir role yalnızca kendisinde olan izni ekleyebilir veya rolden çıkarabilir; değilse
/// <see cref="Platform.UserAdministrationException"/> (<see cref="Platform.UserAdministrationError.PermissionDenied"/>).
/// Aynı kural kapsamda da geçerlidir: yönetici olmayan kişi bir role kendi kapsamından geniş kapsam veremez.
///
/// Platform tavanı (ADR-0030): firmada bir kayıt türüne tavan konmuşsa rolün o türdeki etkin kapsamı (istisna ya da varsayılan)
/// tavanı aşamaz; aşan kayıt <see cref="RoleConflictException"/> (409) ile reddedilir. Kural yalnızca bu istekte değişen
/// etkin kapsamlar için uygulanır, böylece sonradan daralan bir tavan rolün ilgisiz düzenlemelerini kilitlemez.
/// Sistem rolünde (yönetici) istisna tutulmaz.
/// </summary>
public interface IRoleService
{
    /// <summary>Ada göre sıralı; üye sayılarıyla.</summary>
    Task<IReadOnlyList<RoleSummary>> ListAsync(CancellationToken cancellationToken);

    Task<RoleSummary> CreateAsync(
        string name,
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null,
        RecordScope scope = RecordScope.All,
        RoleAssignLevel? assignLevel = null,
        bool? hideOutOfScopeShared = null,
        IReadOnlyDictionary<string, RecordScope>? scopeOverrides = null,
        IReadOnlyList<RoleOperationScope>? operationScopes = null);

    /// <summary>
    /// Rol bu tenant'ta yoksa <c>null</c>. <paramref name="scope"/> ve <paramref name="assignLevel"/> verilmezse değişmez.
    /// Departmana atanmış bir rolün atanabilir düzeyi "yalnızca kullanıcıya" yapılamaz (önce departman atamaları kaldırılır).
    /// <paramref name="scopeOverrides"/> verilmezse (<c>null</c>) istisnalar değişmez; boş küme hepsini kaldırır.
    /// <paramref name="operationScopes"/> (işlem başına düzey hücreleri) için de aynı: <c>null</c> değiştirmez, boş liste hepsini siler.
    /// </summary>
    Task<RoleSummary?> UpdateAsync(
        Guid roleId,
        string name,
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null,
        RecordScope? scope = null,
        RoleAssignLevel? assignLevel = null,
        bool? hideOutOfScopeShared = null,
        IReadOnlyDictionary<string, RecordScope>? scopeOverrides = null,
        IReadOnlyList<RoleOperationScope>? operationScopes = null);

    /// <summary>
    /// Kapsamı ayarlanabilen kayıt türleri ve platform tavanları (ADR-0030 K9): rol ekranı tavanı aşan seçenekleri kapalı gösterir.
    /// Firmada açık modüllerin türleri; sunucu doğrulaması bundan bağımsız olarak tavanı aşan rolü reddeder.
    /// </summary>
    Task<IReadOnlyList<RoleScopeType>> GetScopeTypesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Rolü siler; rol bu tenant'ta yoksa <c>false</c>. Sistem rolü silinemez (<see cref="RoleConflictException"/>).
    /// Rolün üyesi varsa <paramref name="moveToRoleId"/> gerekir (yoksa <see cref="RoleConflictException"/>): üyeler o
    /// role taşınır, taşıma ve silme tek işlemdedir. Üye taşımak rol atamasıdır; <c>actingMembershipId</c> verilirse
    /// işlemi yapanın kullanıcı yönetme izni olmalı, hedef yönetici rolüyse kendisi yönetici olmalıdır.
    /// </summary>
    Task<bool> DeleteAsync(Guid roleId, Guid? moveToRoleId, CancellationToken cancellationToken, Guid? actingMembershipId = null);

    /// <summary>
    /// Tenant'ın sistem rolünü ("Yönetici") döner; yoksa oluşturur. Aynı adlı eski bir rol varsa sistem rolüne çevrilir.
    /// </summary>
    Task<RoleSummary> EnsureSystemRoleAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Üyeliğin rollerini verilen listeyle değiştirir. Üyelik aktif tenant'a ait değilse <c>false</c>.
    /// Değişiklik tenant'ı etkin yöneticisiz bırakacaksa <see cref="RoleConflictException"/>.
    /// <paramref name="actingMembershipId"/> verilirse (kullanıcı isteği) yönetici kuralı da uygulanır: yönetici rolünü
    /// vermek veya bir yöneticinin rollerini değiştirmek için işlemi yapan da yönetici olmalıdır; değilse
    /// <see cref="Platform.UserAdministrationException"/>. Kural yönetici kilidi altında denetlenir.
    /// </summary>
    Task<bool> SetMembershipRolesAsync(
        Guid membershipId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken, Guid? actingMembershipId = null);

    /// <summary>
    /// "Yönetici yap": sistem Yönetici rolünü üyeliğin mevcut rollerine ekler (diğer roller korunur). İşlemi yapan yönetici
    /// olmalıdır (<see cref="Platform.UserAdministrationException"/>, AdministratorRequired); üyelik bu tenant'ta yoksa NotFound,
    /// etkin değilse Conflict. Üyelik zaten yöneticiyse hiçbir şey yazılmaz ve <c>false</c> döner; aksi halde <c>true</c>.
    /// <paramref name="reason"/> (en çok 500 karakter, aşarsa <see cref="ArgumentException"/>) denetim kaydına yazılır.
    /// </summary>
    Task<bool> GrantAdministratorAsync(Guid membershipId, Guid actingMembershipId, string? reason, CancellationToken cancellationToken);

    /// <summary>
    /// Yetki yükseltmeye karşı: yönetici olmayan kişi, izinleri, kapsamı ve kayıt türü istisnaları kendisinde olmayan bir
    /// rolü kimseye veremez ve kimseden alamaz (davet dahil); değilse <see cref="Platform.UserAdministrationException"/>.
    /// </summary>
    Task EnsureActorMayAssignRolesAsync(Guid actingMembershipId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken);

    /// <summary>
    /// Üyeliğin etkin rol kimlikleri: doğrudan, departman ve ekip üzerinden gelenler (menü düzeni, ADR-0068; rol onaycısı, ADR-0027). Atama ve yönetici
    /// kararı için kullanılmaz; onlar doğrudan atamaya bakar (<see cref="GetMembershipRolesAsync"/>).
    /// </summary>
    Task<IReadOnlyList<Guid>> GetEffectiveRoleIdsAsync(Guid membershipId, CancellationToken cancellationToken);

    /// <summary>Üyeliğin <b>doğrudan</b> rolleri; üyelik aktif tenant'a ait değilse <c>null</c>. Departmandan gelenler dahil değildir.</summary>
    Task<IReadOnlyList<RoleSummary>?> GetMembershipRolesAsync(Guid membershipId, CancellationToken cancellationToken);

    /// <summary>Departmana atanmış roller (role göre sıralı); departman bu tenant'ta yoksa <c>null</c>.</summary>
    Task<IReadOnlyList<BusinessUnitRoleAssignment>?> GetBusinessUnitRolesAsync(Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>
    /// Departmanın rollerini verilen listeyle değiştirir (ADR-0026 K6); departman yoksa <c>null</c>. Kurallar: sistem rolü
    /// ("Yönetici") departmana atanamaz; rolün atanabilir düzeyi departmanı içermelidir; departman etkin olmalıdır (rol
    /// eklenirken); <paramref name="actingMembershipId"/> verilirse işlemi yapan, rolün izinlerini ve kapsamını kendisi de
    /// taşımalıdır (yönetici hariç). Aksi halde <see cref="RoleConflictException"/>, <see cref="ArgumentException"/> ya da
    /// <see cref="Platform.UserAdministrationException"/>. Değişiklik, etkilenen kullanıcı sayısıyla denetim kaydına yazılır.
    /// </summary>
    Task<IReadOnlyList<BusinessUnitRoleAssignment>?> SetBusinessUnitRolesAsync(
        Guid businessUnitId,
        IReadOnlyCollection<BusinessUnitRoleRequest> roles,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null);

    /// <summary>Ekibe atanmış roller (role göre sıralı); ekip bu tenant'ta yoksa <c>null</c>.</summary>
    Task<IReadOnlyList<TeamRoleAssignment>?> GetTeamRolesAsync(Guid teamId, CancellationToken cancellationToken);

    /// <summary>
    /// Ekibin rollerini verilen listeyle değiştirir (ADR-0068); ekip yoksa <c>null</c>. Kurallar: sistem rolü ekibe atanamaz;
    /// rolün atanabilir düzeyi ekibi içermelidir (aksi halde <see cref="RoleConflictException"/>); bu tenant'ta olmayan rol
    /// <see cref="ArgumentException"/>; <paramref name="actingMembershipId"/> verilirse eklenen ve çıkarılan her rolün izin,
    /// kapsam ve istisnalarını işlemi yapan da taşımalıdır (yönetici hariç; aksi halde <see cref="Platform.UserAdministrationException"/>).
    /// Değişiklik ekibin kaydına (önce/sonra rol adları) yazılır.
    /// </summary>
    Task<IReadOnlyList<TeamRoleAssignment>?> SetTeamRolesAsync(
        Guid teamId,
        IReadOnlyCollection<Guid> roleIds,
        CancellationToken cancellationToken,
        Guid? actingMembershipId = null);
}
