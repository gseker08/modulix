using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Teams;

/// <summary>
/// Firmanın ekibi, yani çalışma grubu (Y8, ör. "İstanbul Satış"). Örgüt yapısındaki departman değildir (ADR-0026). "Ekibimin kayıtları" kapsamı ekip arkadaşlarının sorumlu
/// olduğu kayıtları açar. Bir kişi birden fazla ekipte olabilir. Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class Team : ITenantEntity, ICompanyShared
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;

    private Team()
    {
        // EF Core için
    }

    public Team(string name, string? description)
    {
        Id = Guid.CreateVersion7();
        Rename(name);
        Describe(description);
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Doluysa ekip o departmanın otomatik varsayılan ekibidir (ADR-0068): ad, üyelik ve silinme departmanı izler, elle değiştirilemez.
    /// Null ise elle yönetilen ekiptir.
    /// </summary>
    public Guid? BusinessUnitId { get; private set; }

    public bool IsDepartmentDefault => BusinessUnitId is not null;

    /// <summary>Departmanın varsayılan ekibi (adı departman adından türer).</summary>
    public static Team CreateDepartmentDefault(Guid businessUnitId, string name)
    {
        var team = new Team(name, description: null)
        {
            BusinessUnitId = businessUnitId,
        };
        return team;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Ekip adı zorunludur.", nameof(name));
        }

        var trimmed = name.Trim();
        if (trimmed.Length > NameMaxLength)
        {
            throw new ArgumentException($"Ekip adı en fazla {NameMaxLength} karakter olabilir.", nameof(name));
        }

        Name = trimmed;
    }

    public void Describe(string? description)
    {
        var trimmed = description?.Trim();
        if (trimmed?.Length > DescriptionMaxLength)
        {
            throw new ArgumentException($"Açıklama en fazla {DescriptionMaxLength} karakter olabilir.", nameof(description));
        }

        Description = string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}

/// <summary>Ekip üyeliği: üyelik (firma × kişi) bir ekipte. Tenant verisidir; Row-Level Security ile korunur.</summary>
public sealed class TeamMember : ITenantEntity, ICompanyShared
{
    private TeamMember()
    {
        // EF Core için
    }

    public TeamMember(Guid teamId, Guid membershipId)
    {
        Id = Guid.CreateVersion7();
        TeamId = teamId;
        MembershipId = membershipId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid TeamId { get; private set; }

    public Guid MembershipId { get; private set; }

    /// <summary>
    /// Kişinin birincil ekibi (ADR-0054 dilim 4b): rapor kırılımında kayıt bu ekipte sayılır. Üyelik başına en fazla bir satır işaretlidir;
    /// hiçbiri işaretli değilse en önce katıldığı ekip birincil sayılır.
    /// </summary>
    public bool IsPrimary { get; private set; }

    public void SetPrimary(bool primary) => IsPrimary = primary;
}

/// <summary>
/// Ekibe atanan rol: ekibin her üyesi bu rolün izinlerini alır (ekip rolleri). Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class TeamRole : ITenantEntity, ICompanyShared
{
    private TeamRole()
    {
        // EF Core için
    }

    public TeamRole(Guid teamId, Guid roleId)
    {
        Id = Guid.CreateVersion7();
        TeamId = teamId;
        RoleId = roleId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid TeamId { get; private set; }

    public Guid RoleId { get; private set; }
}
