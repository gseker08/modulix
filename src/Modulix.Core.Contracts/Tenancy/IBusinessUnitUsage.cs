namespace Modulix.Core.Contracts.Tenancy;

/// <summary>
/// Bir modülün departman kimliği tutan kayıtlarını bildirir (ADR-0026, departman silme kuralı): departmana başvuran en az bir kayıt varsa
/// departman silinemez. Departman ortak organizasyon verisidir ve Core'a aittir; modül kendi tablolarını Core'a açmadan "kullanımda" der.
/// Modül uygulamayı kendi <c>ConfigureServices</c>'inde kaydeder; sorgu aktif tenant içindir.
/// </summary>
public interface IBusinessUnitUsage
{
    /// <summary>Modülde bu departmana başvuran herhangi bir kayıt (silinmemiş ya da arşivlenmiş fark etmez) var mı?</summary>
    Task<bool> IsInUseAsync(Guid businessUnitId, CancellationToken cancellationToken);
}
