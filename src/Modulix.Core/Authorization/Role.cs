using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;

namespace Modulix.Core.Authorization;

/// <summary>
/// Tenant'a özel rol: bir ad ve izin listesi (Görev E4). Kullanıcıya üyeliği üzerinden atanır
/// (<see cref="MembershipRole"/>); aynı kullanıcının farklı tenant'larda farklı rolleri olur.
/// Tenant verisidir; Row-Level Security ile korunur.
///
/// Her tenant'ta bir sistem rolü ("Yönetici", <see cref="IsSystem"/>) bulunur: izin listesi tutmaz, tenant için
/// açık tüm modüllerin tüm izinlerini verir; adı ve izinleri değiştirilemez. Son yöneticinin bu rolü kaldırılamaz.
/// </summary>
public sealed class Role : ITenantEntity, ICompanyShared
{
    public const int NameMaxLength = 100;

    public const string SystemRoleName = "Yönetici";

    private Role()
    {
        // EF Core için
    }

    public Role(string name, IEnumerable<string> permissions, RecordScope scope = RecordScope.All)
    {
        Id = Guid.CreateVersion7();
        Rename(name);
        SetPermissions(permissions);
        SetScope(scope);
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Tenant'ın yönetici rolünü oluşturur.</summary>
    public static Role CreateSystem()
    {
        var role = new Role(SystemRoleName, []);
        role.IsSystem = true;
        return role;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>İzin anahtarları; tekrarsız ve sıralı.</summary>
    public IReadOnlyList<string> Permissions { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Tenant'ın yönetici rolü: tüm izinleri verir, düzenlenemez.</summary>
    public bool IsSystem { get; private set; }

    /// <summary>Kayıt kapsamı (Y8): rolün izinleri hangi kayıtlarda geçerli. Sistem rolünde her zaman tüm kayıtlar.</summary>
    public RecordScope Scope { get; private set; } = RecordScope.All;

    /// <summary>Rolün kullanıcıya, departmana ya da ikisine atanabilmesi (ADR-0026). Varsayılan yalnızca kullanıcıdır.</summary>
    public RoleAssignLevel AssignLevel { get; private set; } = RoleAssignLevel.User;

    /// <summary>
    /// Kapsam dışı ortak firma/kişiler bu rolde gizlenir mi (ADR-0026 K8)? Kapalıyken (varsayılan) bu kayıtlar genel uçlardan
    /// yalnızca asgari kimlikle (ad, vergi no) görünür; açıkken hiç görünmez. Kişinin <b>tüm</b> rolleri gizliyorsa gizlenir:
    /// rol izinleri gibi eklenir, bir rol göstermeye izin veriyorsa gösterilir. Bayi rolleri için açık olması önerilir.
    /// </summary>
    public bool HideOutOfScopeShared { get; private set; }

    /// <summary>Sistem rolü (yönetici) tüm kayıtları gördüğü için bu ayar anlamsızdır ve değiştirilemez.</summary>
    public void SetHideOutOfScopeShared(bool hide)
    {
        EnsureEditable();
        HideOutOfScopeShared = hide;
    }

    /// <summary>Geçerli düzeyler 1..7 bayrak birleşimidir (User=1, Unit=2, Team=4); 0 ve 7'den büyük değerler geçersizdir.</summary>
    public static bool IsValidAssignLevel(RoleAssignLevel level) => (int)level is >= 1 and <= 7;

    public bool AssignableToUnit => ((int)AssignLevel & (int)RoleAssignLevel.Unit) != 0;

    public bool AssignableToUser => ((int)AssignLevel & (int)RoleAssignLevel.User) != 0;

    public bool AssignableToTeam => ((int)AssignLevel & (int)RoleAssignLevel.Team) != 0;

    /// <summary>
    /// Aynı adlı eski bir rolü sistem rolüne çevirir (sistem rolü öncesi oluşturulmuş "Yönetici" rolleri için).
    /// İzin listesi boşaltılır; sistem rolü izinlerini katalogdan alır.
    /// </summary>
    public void MarkAsSystem()
    {
        IsSystem = true;
        Permissions = [];
        Scope = RecordScope.All;
        AssignLevel = RoleAssignLevel.User;
        HideOutOfScopeShared = false;
    }

    /// <summary>Sistem rolü her zaman yalnızca kullanıcıya atanır (son yönetici koruması doğrudan atamaya bakar).</summary>
    public void SetAssignLevel(RoleAssignLevel level)
    {
        EnsureEditable();
        if (!IsValidAssignLevel(level))
        {
            throw new ArgumentException("Geçersiz atanabilir düzey.", nameof(level));
        }

        AssignLevel = level;
    }

    public void SetScope(RecordScope scope)
    {
        EnsureEditable();
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentException("Geçersiz kayıt kapsamı.", nameof(scope));
        }

        Scope = scope;
    }

    public void Rename(string name)
    {
        EnsureEditable();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Rol adı zorunludur.", nameof(name));
        }

        var trimmed = name.Trim();
        if (trimmed.Length > NameMaxLength)
        {
            throw new ArgumentException($"Rol adı en fazla {NameMaxLength} karakter olabilir.", nameof(name));
        }

        Name = trimmed;
    }

    /// <summary>
    /// Yalnızca biçimi denetler. İznin katalogda olup olmadığını <see cref="IRoleService"/> denetler;
    /// katalogdan kalkmış bir izin rolde kalsa bile geçerli sayılmaz (<see cref="ModuleCatalog.EffectivePermissions"/>).
    /// </summary>
    public void SetPermissions(IEnumerable<string> permissions)
    {
        EnsureEditable();
        ArgumentNullException.ThrowIfNull(permissions);
        var normalized = permissions
            .Select(p => p?.Trim() ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var invalid = normalized.Where(p => !AccessKeys.IsValidPermissionKey(p)).ToList();
        if (invalid.Count > 0)
        {
            throw new ArgumentException($"Geçersiz izin anahtarı: {string.Join(", ", invalid)}.", nameof(permissions));
        }

        Permissions = normalized;
    }

    private void EnsureEditable()
    {
        if (IsSystem)
        {
            throw new RoleConflictException($"'{Name}' sistem rolüdür; adı ve izinleri değiştirilemez.");
        }
    }
}
