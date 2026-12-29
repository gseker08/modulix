namespace Modulix.Modules.Crm.Contracts.Activities;

/// <summary>Anahtarla açılmış bir takip aktivitesinin durumu: idempotency anahtarı, aktivite kimliği ve hâlâ açık olup olmadığı.</summary>
public sealed record FollowUpState(string Key, Guid ActivityId, bool IsOpen);

/// <summary>
/// <see cref="IFollowUpActivities"/> ile açılmış aktivitelerin anahtar önekiyle sorgusu. Yalnızca kimlik ve açık bilgisi döner; veri kapsamı
/// uygulanmaz, bu yüzden çağıran kendi kaydının yetkisini önceden denetlemelidir.
/// </summary>
public interface IFollowUpActivityLookup
{
    /// <summary>Aktivite modülü bu tenant için kapalıysa null.</summary>
    Task<IReadOnlyList<FollowUpState>?> FindByKeyPrefixAsync(string keyPrefix, CancellationToken cancellationToken);
}
