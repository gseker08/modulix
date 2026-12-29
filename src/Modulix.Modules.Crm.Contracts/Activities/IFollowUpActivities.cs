namespace Modulix.Modules.Crm.Contracts.Activities;

/// <summary>
/// Takip aktivitesi isteği: konu, açıklama, son tarih, atanan kullanıcı ve aktivitenin bağlanacağı kayıt. <paramref name="IdempotencyKey"/> verilirse
/// aynı anahtarla ikinci aktivite açılmaz (en az bir kez teslim eden çağıranlar için, ör. kural motoru); mevcut aktivitenin kimliği döner.
/// <paramref name="AssignToLinkedRecordOwner"/> verilirse aktivite bağlanan firma/kişi/müşteri adayının etkin üye olan sorumlusuna açılır; yoksa
/// <paramref name="AssigneeId"/>, o da yoksa çağıran atanır. Sorumlu yalnızca atamada kullanılır, sonuçta dönmez.
/// </summary>
public sealed record FollowUpRequest(
    string Subject, string? Description, DateOnly DueDate, Guid? AssigneeId, string LinkedEntityKey, Guid LinkedRecordId, string? IdempotencyKey = null, string? ActivityType = null,
    bool AssignToLinkedRecordOwner = false);

/// <summary>Sonuç: oluştuysa aktivite kimliği, oluşmadıysa nedeni. <see cref="Unavailable"/>: aktivite modülü bu tenant için kapalı (hata değil, yok sayılabilir durum). <see cref="AlreadyExisted"/>: aynı idempotency anahtarıyla aktivite zaten vardı, yenisi açılmadı. <see cref="LinkFailed"/>: aktivite açıldı ama istenen kayda bağlanamadı.</summary>
public sealed record FollowUpResult(Guid? ActivityId, string? Error, bool Unavailable = false, bool AlreadyExisted = false, bool LinkFailed = false)
{
    public bool IsCreated => ActivityId is not null;
}

/// <summary>
/// Başka modüllerin (ör. sözleşme taahhüt ihlali) takip aktivitesi açması için bağlantı sözleşmesi. Aktivite alanı bir modüle aittir (CRM); onu sağlayan modül
/// bunu uygular, sağlayan yoksa (modül kapalı ya da kurulu değil) çağıran servisi alamaz ve "aktivite kullanılamıyor" durumunu kaydeder. Aktivite çağıranın
/// kimliği ve yetkisiyle kayıt boru hattından açılır; yetki yetersizse hata sonuçla döner (çağıran kendi kaydını yine tamamlar).
/// </summary>
public interface IFollowUpActivities
{
    Task<FollowUpResult> CreateAsync(FollowUpRequest request, CancellationToken cancellationToken);
}
