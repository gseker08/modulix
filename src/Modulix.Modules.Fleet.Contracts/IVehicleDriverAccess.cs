namespace Modulix.Modules.Fleet.Contracts;

/// <summary>
/// Sürücünün sürdüğü araçlar (ADR-0080 D4). Aracı süren kullanıcıyı bilen modül (lojistik) uygular; Filo isteğe bağlı çözer ve yalnız
/// <b>okuma</b> kapsamını genişletir, yazma vermez. Uygulama yoksa ya da sağlayan modül bu tenant'ta kapalıysa sonuç boştur (ADR-0044).
/// Sonuçlar aktif tenant'la sınırlıdır.
/// </summary>
public interface IVehicleDriverAccess
{
    /// <summary>Verilen kullanıcılardan herhangi birinin sürdüğü araçların (çekici, dorse) kimlikleri.</summary>
    Task<IReadOnlyCollection<Guid>> VehicleIdsDrivenByAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
