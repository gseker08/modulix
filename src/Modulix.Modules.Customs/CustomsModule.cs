using Modulix.Core.Contracts.Modules;

namespace Modulix.Modules.Customs;

/// <summary>
/// Gümrük modülü. Şimdilik boştur (izin, kayıt türü, tablo ve uç noktası yok): gümrük kodu sonraki adımlarda Depo'dan buraya taşınacak.
/// Modül anahtarı ve firma/plan hakları önceden açılır; böylece taşıma sırasında hiçbir firma erişim kaybetmez.
/// </summary>
public sealed class CustomsModule : IModule
{
    public const string ModuleKey = "customs";

    public string Key => ModuleKey;

    public string DisplayName => "Gümrük";

    public IReadOnlyList<PermissionDefinition> Permissions => [];
}
