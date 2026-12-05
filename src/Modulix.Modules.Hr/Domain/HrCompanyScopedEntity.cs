using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Hr.Domain;

/// <summary>
/// Şirket kapsamlı İK tablolarının tabanı (bordro, ADR-0063). <see cref="HrEntity"/> şirketler arasında ortaktır (<see cref="ICompanyShared"/>);
/// bordro ise bir işletici şirkete aittir (<see cref="ICompanyScoped"/>, ADR-0008): yalnızca o şirkete erişimi olan kullanıcı görür ve yazar.
/// Tenant verisidir (<see cref="ITenantEntity"/>): sorgu filtresi ve Row-Level Security uygulanır.
/// </summary>
public abstract class HrCompanyScopedEntity : ITenantEntity, ICompanyScoped
{
    protected HrCompanyScopedEntity()
    {
        Id = Guid.CreateVersion7();
        CreatedAt = DateTimeOffset.UtcNow;
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>Kaydın işletici şirketi; oluştururken belirlenir, sonra değişmez (boru hattı denetler).</summary>
    public Guid CompanyId { get; internal set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid? CreatedBy { get; internal set; }

    public Guid? UpdatedBy { get; internal set; }

    /// <summary>Her değişiklikte artar; eşzamanlı güncellemeleri yakalamak için kullanılır (409).</summary>
    public long Version { get; private set; }

    /// <summary>Firmanın tanımladığı özel alanların değerleri, JSON nesnesi; boşsa null.</summary>
    public string? CustomFields { get; internal set; }

    internal void Touch()
    {
        UpdatedAt = DateTimeOffset.UtcNow;
        Version++;
    }
}
