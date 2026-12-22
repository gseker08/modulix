using Modulix.Core.Platform;

namespace Modulix.Core.Organization;

/// <summary>Pozisyon işleminin sonucu (ADR-0071); uç nokta bunları 403/404/409/422 yanıtlarına çevirir.</summary>
public enum PositionStatus
{
    Ok = 1,

    /// <summary>Pozisyon bu tenant'ta yok. API 404.</summary>
    NotFound = 2,

    /// <summary>Seçilen üst pozisyon bu tenant'ta yok. API 422.</summary>
    ParentNotFound = 3,

    /// <summary>Pozisyon kendi üstü seçilemez. API 422.</summary>
    SelfParent = 4,

    /// <summary>Seçim pozisyon ağacında döngü oluşturur. API 422.</summary>
    Cycle = 5,

    /// <summary>Ad boş ya da 200 karakterden uzun. API 422.</summary>
    InvalidName = 6,

    /// <summary>Firma başına en çok 2000 pozisyon sınırı aşıldı. API 422.</summary>
    Limit = 7,

    /// <summary>Aynı üst pozisyon altında aynı ad var. API 409.</summary>
    NameConflict = 8,

    /// <summary>İstemcinin gönderdiği sürüm eski. API 409.</summary>
    VersionConflict = 9,

    /// <summary>Alt pozisyonu ya da üyesi olan pozisyon silinemez. API 409.</summary>
    NonEmpty = 10,

    /// <summary>Eşzamanlı değişiklik çakıştı (kilit çakışması, yeniden denemeden sonra da). API 409.</summary>
    SerializationConflict = 11,

    /// <summary>Yönetici olmayan işlemci kendi zincirini başkasının pozisyonunun altına koyuyor (yetki yükseltme). API 403.</summary>
    ElevationDenied = 12,
}

/// <summary>Pozisyon (ağaç düğümü) özeti; <c>MemberCount</c> destek erişimi hariç üye sayısıdır.</summary>
public sealed record PositionDto(Guid Id, Guid? ParentPositionId, string Name, bool IsActive, int MemberCount, long Version);

/// <summary>Pozisyondaki üye (destek erişimi hariç).</summary>
public sealed record PositionMemberDto(Guid MembershipId, string DisplayName, string Email, MembershipStatus Status);

/// <summary>
/// Oluşturma ve güncelleme girdisi. Güncellemede <c>Version</c> zorunludur (eşzamanlılık); oluşturmada <c>IsActive</c> ve
/// <c>Version</c> yok sayılır (yeni pozisyon açık başlar).
/// </summary>
public sealed record SavePositionRequest(string Name, Guid? ParentPositionId, bool IsActive, long Version);

/// <summary>İşlem sonucu; <see cref="Position"/> yalnızca <see cref="PositionStatus.Ok"/> iken (silme hariç) doludur.</summary>
public sealed record PositionResult(PositionStatus Status, PositionDto? Position = null);

/// <summary>
/// Firma pozisyon ağacının yönetimi (ADR-0071). Yazma serileştirilebilir işlemde yapılır (iki eşzamanlı taşıma birlikte döngü
/// oluşturamaz); her değişiklik <c>core.position</c> denetim kaydına yazılır.
/// </summary>
public interface IPositionService
{
    /// <summary>Bütün pozisyonlar (ağaç istemcide kurulur); ada göre sıralı.</summary>
    Task<IReadOnlyList<PositionDto>> ListAsync(CancellationToken cancellationToken);

    Task<PositionResult> CreateAsync(SavePositionRequest request, CancellationToken cancellationToken);

    /// <summary>Ad, üst pozisyon (taşıma) ve açık/kapalı durumunu günceller.</summary>
    Task<PositionResult> UpdateAsync(Guid id, SavePositionRequest request, CancellationToken cancellationToken);

    /// <summary>Alt pozisyonu ya da üyesi yoksa siler; aksi halde <see cref="PositionStatus.NonEmpty"/>.</summary>
    Task<PositionResult> DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Pozisyondaki üyeler (destek erişimi hariç); pozisyon yoksa null.</summary>
    Task<IReadOnlyList<PositionMemberDto>?> GetMembersAsync(Guid id, CancellationToken cancellationToken);
}
