using Modulix.Core.Platform;

namespace Modulix.Core.Organization;

/// <summary>Yönetici atamasının sonucu (ADR-0070); uç nokta bunları 404/422 yanıtlarına çevirir.</summary>
public enum ManagerAssignmentResult
{
    Ok = 1,

    /// <summary>Atanan üyelik bu tenant'ta yok ya da kapsam dışı.</summary>
    MembershipNotFound = 2,

    /// <summary>Seçilen yönetici bu tenant'ta yok, kapsam dışı ya da destek erişimi.</summary>
    ManagerNotFound = 3,

    /// <summary>Üyelik kendi yöneticisi seçilemez.</summary>
    Self = 4,

    /// <summary>Seçim yönetici zincirinde döngü oluşturur.</summary>
    Cycle = 5,

    /// <summary>Yönetici etkin (Active) bir üyelik değil.</summary>
    ManagerInactive = 6,

    /// <summary>Yönetici atanan üyelik etkin (Active) değil.</summary>
    SubjectInactive = 7,

    /// <summary>Yönetici olmayan işlemci kendini ya da altındaki zinciri yönetici zincirine koyuyor (yetki yükseltme). API 403.</summary>
    ElevationDenied = 8,

    /// <summary>Eşzamanlı atama çakıştı (kilit çakışması, yeniden denemeden sonra da). API 409.</summary>
    Conflict = 9,
}

/// <summary>Doğrudan astın özeti (GET /api/users/{id}/reports).</summary>
public sealed record ManagerReport(Guid MembershipId, string DisplayName, string Email, MembershipStatus Status);

/// <summary>
/// Üyeliğin doğrudan yöneticisini atar ve kaldırır (ADR-0070). Doğrulama: aynı tenant, ikisi de etkin, destek erişimi
/// reddedilir, kendisi ve döngü reddedilir (zincir baştan sona yürünür). Her değişiklik denetim kaydına yazılır.
/// </summary>
public interface IManagerAssignmentService
{
    /// <summary>Yöneticiyi atar; <paramref name="managerMembershipId"/> boşsa kaldırır (kaldırma etkin olmayan üyelikte de yapılır).</summary>
    Task<ManagerAssignmentResult> SetAsync(Guid membershipId, Guid? managerMembershipId, CancellationToken cancellationToken);

    /// <summary>Doğrudan astlar; üyelik yok ya da kapsam dışıysa null.</summary>
    Task<IReadOnlyList<ManagerReport>?> GetReportsAsync(Guid membershipId, CancellationToken cancellationToken);
}
