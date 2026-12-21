namespace Modulix.Shared.Crm;

// Kayıt paylaşımı uçlarının (/api/crm/<tür>/{id}/shares, ADR-0069) sözleşmeleri.

/// <summary>Paylaşım hakları (bayrak, <see cref="RecordShareRightsDto"/> değerlerinin toplamı).</summary>
public static class RecordShareRightsDto
{
    public const int Read = 1;
    public const int Update = 2;
    public const int Delete = 4;
    public const int Assign = 8;
    public const int Share = 16;
}

/// <summary>Paylaşım hedef türleri.</summary>
public static class RecordShareTargetKindDto
{
    /// <summary>Tek üye; <c>TargetId</c> kullanıcı (hesap) kimliğidir.</summary>
    public const int User = 1;

    /// <summary>Elle kurulan ekip; <c>TargetId</c> ekip kimliğidir (departman ekibi hedef olamaz).</summary>
    public const int Team = 2;
}

/// <summary>Kaydın paylaşım satırı. <c>Rights</c> her zaman Okuma bayrağını taşır.</summary>
public sealed record RecordShareDto(
    Guid Id,
    int TargetKind,
    Guid TargetId,
    string TargetName,
    int Rights,
    string? GrantedByName,
    DateTimeOffset CreatedAt);

/// <summary>Paylaşım ekler ya da aynı hedefin haklarını değiştirir (PUT, upsert).</summary>
public sealed record SaveRecordShareRequest(int TargetKind, Guid TargetId, int Rights);

// Erişimi denetle ucunun (GET /api/crm/<tür>/{id}/access-check?userId=, ADR-0069 PR-4a) sözleşmeleri.

/// <summary>Bir hakkın verilme/verilmeme nedeni anahtarları (<c>RecordAccessRightDto.Reason</c>).</summary>
public static class RecordAccessReasonDto
{
    /// <summary>Sahip kapsamı (kendi kaydı ya da rol kapsamı).</summary>
    public const string OwnerScope = "owner-scope";

    /// <summary>Kullanıcıya doğrudan paylaşım.</summary>
    public const string ShareDirect = "share-direct";

    /// <summary>Elle kurulan ekip üzerinden paylaşım (<c>TeamName</c> dolu).</summary>
    public const string ShareTeam = "share-team";

    /// <summary>Tür izni yok (ya da modül/bölüm kapalı).</summary>
    public const string PermissionMissing = "permission-missing";

    /// <summary>Kayıt sahip kapsamı dışında ve hak veren paylaşım yok.</summary>
    public const string OutOfScope = "out-of-scope";

    /// <summary>Kaydın şirketi kullanıcının erişebildiği şirketler dışında.</summary>
    public const string CompanyScope = "company-scope";

    /// <summary>Lisans salt okunur; yazma kapalı.</summary>
    public const string LicenseReadOnly = "license-read-only";

    /// <summary>Kayıt sahibi kullanıcının yönetici hiyerarşisindeki astı (yalnızca okuma).</summary>
    public const string Hierarchy = "hierarchy";

    /// <summary>Kayıt sahibi kullanıcının pozisyon hiyerarşisinde alt pozisyonda olması (yalnızca okuma).</summary>
    public const string PositionHierarchy = "position-hierarchy";
}

/// <summary>Tek hakkın kararı; <c>Right</c> <see cref="RecordShareRightsDto"/> değerlerinden biridir.</summary>
public sealed record RecordAccessRightDto(int Right, bool Allowed, string Reason, string? TeamName);

/// <summary>Sorgulanan kullanıcıyla ilgili paylaşım satırı (doğrudan ya da ekip üzerinden).</summary>
public sealed record RecordAccessShareDto(
    Guid Id, int TargetKind, string? TeamName, int Rights, string? GrantedByName, DateTimeOffset CreatedAt);

/// <summary>Kullanıcının kayıttaki Okuma/Güncelleme/Silme/Atama/Paylaş hakları, nedenleri, kaydın sahibi ve ilgili paylaşımlar.</summary>
public sealed record RecordAccessCheckDto(
    Guid RecordId,
    Guid UserId,
    string UserName,
    Guid? OwnerUserId,
    string? OwnerName,
    IReadOnlyList<RecordAccessRightDto> Rights,
    IReadOnlyList<RecordAccessShareDto> Shares);
