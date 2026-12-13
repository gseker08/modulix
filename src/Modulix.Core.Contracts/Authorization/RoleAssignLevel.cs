namespace Modulix.Core.Contracts.Authorization;

/// <summary>
/// Rolün hangi düzeyde atanabileceği (ADR-0026 K6). Mevcut roller <see cref="User"/> olarak başlar; departmana atama için
/// yönetici rolü açıkça <see cref="Unit"/> ya da <see cref="Both"/> yapar. Geçerli değerler 1..7 bayrak birleşimidir (4 = ekip). Sistem rolü ("Yönetici") her zaman <see cref="User"/>'dır.
/// </summary>
public enum RoleAssignLevel
{
    /// <summary>Yalnızca kullanıcıya (üyeliğe) atanır.</summary>
    User = 1,

    /// <summary>Yalnızca departmana atanır.</summary>
    Unit = 2,

    /// <summary>Hem kullanıcıya hem departmana atanır.</summary>
    Both = 3,

    /// <summary>Yalnızca ekibe atanır (bayrak mantığı: User=1, Unit=2 bit; Team=4 üçüncü bittir).</summary>
    Team = 4,

    /// <summary>Kullanıcıya ve ekibe atanır.</summary>
    UserAndTeam = 5,

    /// <summary>Departmana ve ekibe atanır.</summary>
    UnitAndTeam = 6,

    /// <summary>Kullanıcıya, departmana ve ekibe atanır.</summary>
    All = 7,
}
