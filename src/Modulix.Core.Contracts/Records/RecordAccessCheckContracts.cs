using Modulix.Core.Contracts.Authorization;

namespace Modulix.Core.Contracts.Records;

/// <summary>Bir hakkın neden verildiği ya da verilmediği ("Erişimi denetle", ADR-0069 PR-4a).</summary>
public enum RecordAccessReason
{
    /// <summary>Sahip kapsamı (kendi kaydı ya da rolünün kapsamı) hakkı veriyor.</summary>
    OwnerScope = 1,

    /// <summary>Kullanıcıya doğrudan yapılan paylaşım hakkı veriyor.</summary>
    ShareDirect = 2,

    /// <summary>Kullanıcının elle kurulan ekibine yapılan paylaşım hakkı veriyor (ekip adı bildirilir).</summary>
    ShareTeam = 3,

    /// <summary>Kayıt türü izni (ya da modül/bölüm) yok.</summary>
    PermissionMissing = 4,

    /// <summary>Kayıt kullanıcının sahip kapsamı dışında ve hak veren paylaşım yok.</summary>
    OutOfScope = 5,

    /// <summary>Kaydın işletici şirketi kullanıcının erişebildiği şirketler dışında (ADR-0008); paylaşım bunu aşmaz.</summary>
    CompanyScope = 6,

    /// <summary>Modül lisansı salt okunur; yazma hakları kapalı (ADR-0028).</summary>
    LicenseReadOnly = 7,

    /// <summary>Kayıt sahibi kullanıcının yönetici hiyerarşisindeki astı (ADR-0070); yalnızca okuma hakkı için.</summary>
    Hierarchy = 8,

    /// <summary>Kayıt sahibi kullanıcının pozisyon hiyerarşisinde alt pozisyonda olması (ADR-0071); yalnızca okuma hakkı için.</summary>
    PositionHierarchy = 9,
}

/// <summary>Tek hakkın kararı. <see cref="TeamName"/> yalnızca <see cref="RecordAccessReason.ShareTeam"/> için dolu.</summary>
public sealed record RecordRightDecision(RecordShareRights Right, bool Allowed, RecordAccessReason Reason, string? TeamName);

/// <summary>Hedef kullanıcıya hak veren (ya da vermeyen) kaydın paylaşım satırı.</summary>
public sealed record RecordAccessShareEntry(
    Guid Id,
    RecordShareTargetKind TargetKind,
    string? TeamName,
    RecordShareRights Rights,
    string? GrantedByName,
    DateTimeOffset CreatedAt);

/// <summary>"Erişimi denetle" sonucu: kullanıcının kayıttaki hakları, kaydın sahibi ve kullanıcıyla ilgili paylaşım satırları.</summary>
public sealed record RecordAccessReport(
    Guid RecordId,
    Guid UserId,
    string UserName,
    Guid? OwnerUserId,
    string? OwnerName,
    IReadOnlyList<RecordRightDecision> Rights,
    IReadOnlyList<RecordAccessShareEntry> Shares);

/// <summary>
/// Erişimi denetle (ADR-0069 PR-4a): bir kullanıcının bir kayıtta Okuma/Güncelleme/Silme/Atama/Paylaş haklarını nedenleriyle açıklar.
/// Kayıt boru hattının kapsam kuralıyla aynı kaynaklardan (sahip kümesi, paylaşım çözücüsü, şirket kapsamı, tür izni, lisans) hesaplanır;
/// yalnızca okur, hiçbir şey yazmaz. Kayıt ÇAĞIRANA okunamıyorsa "bulunamadı"; başkasını sorgulamak <c>core.access.check</c> ister
/// (yoksa izin reddi). Hedef bu tenant'ın etkin üyesi değilse doğrulama hatası (alan <c>userId</c>).
/// </summary>
public interface IRecordAccessExplainer
{
    /// <summary><paramref name="targetUserId"/> boşsa çağıranın kendisi sorgulanır.</summary>
    Task<RecordResult<RecordAccessReport>> ExplainAsync(string entityKey, Guid recordId, Guid? targetUserId, CancellationToken cancellationToken);
}
