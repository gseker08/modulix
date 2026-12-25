namespace Modulix.Core.Authorization;

/// <summary>
/// Güncelleme/silme/atamada hangi rollerin kayıt kapsamı birleşime girer (ADR-0026 K5 eki): <c>&lt;modül&gt;.x</c> türünde bir rol
/// ancak o modülde en az bir okuma dışı izni varsa katkı verir. Böylece salt okunur bir rol yazma alanını genişletmez. Okuma
/// kapsamı bu kurala bakmaz.
/// </summary>
public static class WriteScopeRules
{
    /// <summary>Bu soneklerle biten izinler okumadır; diğer her izin okuma dışı sayılır.</summary>
    private static readonly string[] ReadSuffixes = [".read", ".view", ".export", ".view-private", ".download", ".own-payslips"];

    /// <summary>
    /// Türün yazma kapsamına katkı veren roller. Sistem rolü her izni verdiği için her zaman katkı verir. Hiçbir rol uymuyorsa
    /// bütün roller döner: böyle bir kullanıcının doğrudan yazması izin adımında zaten reddedilir, alt kayıtların üst kayıt
    /// denetimi ise değişmez.
    /// </summary>
    public static IReadOnlyList<TRole> Contributors<TRole>(
        string entityKey,
        IReadOnlyList<TRole> roles,
        Func<TRole, bool> isSystem,
        Func<TRole, IEnumerable<string>> permissions)
    {
        int dot = entityKey.IndexOf('.', StringComparison.Ordinal);
        string modulePrefix = (dot < 0 ? entityKey : entityKey[..dot]) + ".";

        List<TRole> contributors = roles
            .Where(role => isSystem(role) || permissions(role).Any(permission => IsWriteIn(permission, modulePrefix)))
            .ToList();
        return contributors.Count > 0 ? contributors : roles;
    }

    private static bool IsWriteIn(string permission, string modulePrefix) =>
        permission.StartsWith(modulePrefix, StringComparison.Ordinal)
        && !ReadSuffixes.Any(suffix => permission.EndsWith(suffix, StringComparison.Ordinal));
}
