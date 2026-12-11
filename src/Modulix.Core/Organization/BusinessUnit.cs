using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Organization;

/// <summary>
/// Departman türü (ADR-0026). Yalnızca açıklayıcı metadata'dır; kodda tür koşulu yazılmaz, davranış ağaçtaki yerden ve
/// rollerden gelir.
/// </summary>
public static class BusinessUnitKinds
{
    public const string Center = "Center";
    public const string Dealer = "Dealer";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Center, Dealer, Other];

    public static bool IsValid(string? kind) => kind is not null && All.Contains(kind);
}

/// <summary>
/// Tenant içi departman ağacının bir düğümü (ADR-0026). Kök departman merkezdir (tenant başına tek); bayiler ve diğer
/// yapılar onun altındadır. "Departman ve altı" kapsamı <see cref="Path"/> üzerinden hesaplanır. Fiziksel silinmez,
/// kapatılır. Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class BusinessUnit : ITenantEntity, ICompanyShared
{
    public const int NameMaxLength = 200;
    public const int CodeMaxLength = 50;
    public const int PathMaxLength = 400;

    public const int DivisionMaxLength = 200;
    public const int PhoneMaxLength = 50;
    public const int EmailMaxLength = 320;
    public const int WebsiteMaxLength = 500;
    public const int AddressMaxLength = 500;

    /// <summary>Kökten en derin düğüme kadar sekiz seviye (0..7). Kimlik yolu en çok 8 x 33 + 1 = 265 karakterdir (<see cref="PathMaxLength"/> içinde).</summary>
    public const int MaxDepth = 7;

    private BusinessUnit()
    {
        // EF Core için
    }

    /// <summary>Tenant'ın kök departmanı (merkez).</summary>
    public static BusinessUnit CreateRoot(string name)
    {
        var unit = new BusinessUnit
        {
            Id = Guid.CreateVersion7(),
            Kind = BusinessUnitKinds.Center,
            Depth = 0,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        unit.Rename(name);
        unit.Path = PathOf(parentPath: null, unit.Id);
        return unit;
    }

    public static BusinessUnit CreateChild(BusinessUnit parent, string name, string? code, string kind)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (!parent.IsActive)
        {
            throw new ArgumentException("Kapalı bir departmanın altına departman eklenemez.", nameof(parent));
        }

        if (parent.Depth >= MaxDepth)
        {
            throw new ArgumentException($"Departman ağacı en fazla {MaxDepth + 1} seviye olabilir.", nameof(parent));
        }

        var unit = new BusinessUnit
        {
            Id = Guid.CreateVersion7(),
            ParentId = parent.Id,
            Depth = parent.Depth + 1,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        unit.Rename(name);
        unit.SetCode(code);
        unit.SetKind(kind);
        unit.Path = PathOf(parent.Path, unit.Id);
        return unit;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>Üst departman; kökte boştur.</summary>
    public Guid? ParentId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Code { get; private set; }

    /// <summary><see cref="BusinessUnitKinds"/> anahtarı.</summary>
    public string Kind { get; private set; } = BusinessUnitKinds.Other;

    /// <summary>Kökten kendine kimlik yolu (<c>/kök/…/kendisi/</c>); "ve altı" sorguları bu önekle yapılır.</summary>
    public string Path { get; private set; } = string.Empty;

    public int Depth { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>İş bölümü / bölge adı (isteğe bağlı).</summary>
    public string? Division { get; private set; }

    public string? Phone { get; private set; }

    public string? Email { get; private set; }

    public string? Website { get; private set; }

    public string? Address { get; private set; }

    /// <summary>Departman yöneticisi (aynı tenant'ın etkin üyeliği; isteğe bağlı). Uygunluğu serviste denetlenir.</summary>
    public Guid? ManagerMembershipId { get; private set; }

    public bool IsRoot => ParentId is null;

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Departman adı zorunludur.", nameof(name));
        }

        var trimmed = name.Trim();
        if (trimmed.Length > NameMaxLength)
        {
            throw new ArgumentException($"Departman adı en fazla {NameMaxLength} karakter olabilir.", nameof(name));
        }

        Name = trimmed;
    }

    public void SetCode(string? code)
    {
        var trimmed = code?.Trim();
        if (trimmed?.Length > CodeMaxLength)
        {
            throw new ArgumentException($"Kod en fazla {CodeMaxLength} karakter olabilir.", nameof(code));
        }

        Code = string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>Kök her zaman merkezdir; kök dışındaki departman merkez olamaz.</summary>
    public void SetKind(string kind)
    {
        if (!BusinessUnitKinds.IsValid(kind))
        {
            throw new ArgumentException("Geçersiz departman türü.", nameof(kind));
        }

        if (IsRoot ? kind != BusinessUnitKinds.Center : kind == BusinessUnitKinds.Center)
        {
            throw new ArgumentException(
                IsRoot ? "Kök departmanın türü Merkez'dir." : "Merkez türü yalnızca kök departman içindir.", nameof(kind));
        }

        Kind = kind;
    }

    /// <summary>İletişim alanları; boş değer null olur. E-posta ve web adresi basitçe doğrulanır.</summary>
    public void SetContact(string? division, string? phone, string? email, string? website, string? address)
    {
        var newDivision = Normalize(division, DivisionMaxLength, "Bölüm", nameof(division));
        var newPhone = Normalize(phone, PhoneMaxLength, "Telefon", nameof(phone));
        var newEmail = Normalize(email, EmailMaxLength, "E-posta", nameof(email));
        if (newEmail is not null && !IsValidEmail(newEmail))
        {
            throw new ArgumentException("E-posta adresi geçerli değil.", nameof(email));
        }

        var newWebsite = Normalize(website, WebsiteMaxLength, "Web sitesi", nameof(website));
        if (newWebsite is not null
            && !(Uri.TryCreate(newWebsite, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host)))
        {
            throw new ArgumentException("Web sitesi http:// ya da https:// ile başlayan geçerli bir adres olmalıdır.", nameof(website));
        }

        var newAddress = Normalize(address, AddressMaxLength, "Adres", nameof(address));
        Division = newDivision;
        Phone = newPhone;
        Email = newEmail;
        Website = newWebsite;
        Address = newAddress;
    }

    /// <summary>Yönetici üyelik kimliği; boş değer yöneticiyi kaldırır.</summary>
    public void SetManager(Guid? membershipId)
    {
        if (membershipId == Guid.Empty)
        {
            throw new ArgumentException("Yönetici kimliği geçersiz.", nameof(membershipId));
        }

        ManagerMembershipId = membershipId;
    }

    /// <summary>
    /// Departmanı başka bir üst departmanın altına taşır (ADR-0026). Kök taşınamaz; kendisi ya da altındaki bir departman üst
    /// olamaz; hedef etkin olmalı; taşınan alt ağacın en derin düğümü <see cref="MaxDepth"/> sınırını aşmamalıdır
    /// (<paramref name="subtreeHeight"/>: bu departmanın altındaki en derin düğümün kendisine uzaklığı, yaprakta 0).
    /// Alt departmanların yolu ve derinliği çağıran tarafından <see cref="Rebase"/> ile güncellenir.
    /// </summary>
    public void MoveTo(BusinessUnit newParent, int subtreeHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        if (IsRoot)
        {
            throw new ArgumentException("Kök departman taşınamaz.", nameof(newParent));
        }

        if (newParent.Id == Id || newParent.Path.StartsWith(Path, StringComparison.Ordinal))
        {
            throw new ArgumentException("Departman kendisinin ya da alt departmanının altına taşınamaz.", nameof(newParent));
        }

        if (!newParent.IsActive)
        {
            throw new ArgumentException("Kapalı bir departmanın altına departman taşınamaz.", nameof(newParent));
        }

        if (newParent.Depth + 1 + subtreeHeight > MaxDepth)
        {
            throw new ArgumentException($"Departman ağacı en fazla {MaxDepth + 1} seviye olabilir.", nameof(newParent));
        }

        ParentId = newParent.Id;
        Depth = newParent.Depth + 1;
        Path = PathOf(newParent.Path, Id);
    }

    /// <summary>Taşınan departmanın torunu için yolun önekini ve derinliği günceller.</summary>
    public void Rebase(string oldPrefix, string newPrefix, int depthDelta)
    {
        if (!Path.StartsWith(oldPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException("Departman yolu eski önekle başlamıyor.", nameof(oldPrefix));
        }

        Path = newPrefix + Path[oldPrefix.Length..];
        Depth += depthDelta;
    }

    public void Close()
    {
        if (IsRoot)
        {
            throw new ArgumentException("Kök departman kapatılamaz.", nameof(IsActive));
        }

        IsActive = false;
    }

    public void Reopen() => IsActive = true;

    private static string? Normalize(string? value, int maxLength, string label, string paramName)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > maxLength
            ? throw new ArgumentException($"{label} en fazla {maxLength} karakter olabilir.", paramName)
            : trimmed;
    }

    private static bool IsValidEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0 || at != email.LastIndexOf('@') || at == email.Length - 1 || email.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var domain = email[(at + 1)..];
        return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.');
    }

    private static string PathOf(string? parentPath, Guid id) => $"{parentPath ?? "/"}{id:N}/";
}

/// <summary>
/// Kullanıcının (üyeliğin) departmanı (ADR-0026 K4): her üyelik tam bir departmana bağlıdır. Tenant verisidir;
/// Row-Level Security ile korunur.
/// </summary>
public sealed class BusinessUnitMember : ITenantEntity, ICompanyShared
{
    private BusinessUnitMember()
    {
        // EF Core için
    }

    public BusinessUnitMember(Guid businessUnitId, Guid membershipId)
    {
        if (businessUnitId == Guid.Empty)
        {
            throw new ArgumentException("BusinessUnitId boş olamaz.", nameof(businessUnitId));
        }

        if (membershipId == Guid.Empty)
        {
            throw new ArgumentException("MembershipId boş olamaz.", nameof(membershipId));
        }

        Id = Guid.CreateVersion7();
        BusinessUnitId = businessUnitId;
        MembershipId = membershipId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid BusinessUnitId { get; private set; }

    public Guid MembershipId { get; private set; }

    public void MoveTo(Guid businessUnitId)
    {
        if (businessUnitId == Guid.Empty)
        {
            throw new ArgumentException("BusinessUnitId boş olamaz.", nameof(businessUnitId));
        }

        BusinessUnitId = businessUnitId;
    }
}
