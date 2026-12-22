namespace Modulix.Core.Organization;

/// <summary>Pozisyon atamasının sonucu (ADR-0071); uç nokta bunları 403/404/409/422 yanıtlarına çevirir.</summary>
public enum PositionAssignmentResult
{
    Ok = 1,

    /// <summary>Üyelik bu tenant'ta yok ya da kapsam dışı. API 404.</summary>
    MembershipNotFound = 2,

    /// <summary>Pozisyon bu tenant'ta yok. API 404.</summary>
    PositionNotFound = 3,

    /// <summary>Üyelik etkin (Active) değil. API 422.</summary>
    SubjectInactive = 4,

    /// <summary>Destek erişimi üyeliğine pozisyon atanamaz (ADR-0028). API 422.</summary>
    SupportMembership = 5,

    /// <summary>Kapalı pozisyona yeni atama yapılamaz (aynı pozisyonu yeniden vermek serbesttir). API 422.</summary>
    PositionInactive = 6,

    /// <summary>Yönetici olmayan işlemci kendini ya da altındaki zinciri başkasının pozisyonunun altına koyuyor (yetki yükseltme). API 403.</summary>
    ElevationDenied = 7,

    /// <summary>Eşzamanlı atama çakıştı (kilit çakışması, yeniden denemeden sonra da). API 409.</summary>
    Conflict = 8,
}

/// <summary>
/// Üyeliğin pozisyonunu atar ve kaldırır (ADR-0071); üyelik başına tek pozisyon vardır. Denetim kaydı <c>core.membership</c>
/// üzerinde <c>position</c> alanı olarak yazılır (atama = set, kaldırma = clear).
/// </summary>
public interface IPositionAssignmentService
{
    /// <summary>Pozisyonu atar (varsa değiştirir); <paramref name="positionId"/> boşsa kaldırır (kaldırma etkin olmayan üyelikte de yapılır).</summary>
    Task<PositionAssignmentResult> SetAsync(Guid membershipId, Guid? positionId, CancellationToken cancellationToken);
}
