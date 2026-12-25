using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Settings;

/// <summary>Logonun gösterim bilgisi: <see cref="Version"/> her değişiklikte artar (adres önbelleği bununla tazelenir).</summary>
public sealed record TenantLogoInfo(string ContentType, int Size, long Version);

/// <summary>Logo zararlı içerik taramasından geçemedi (ADR-0040 K3): zararlı ya da taranamadı. Hiçbir şey yazılmaz (422).</summary>
public sealed class TenantLogoRejectedException(ServerMessage message) : Exception(message.Text)
{
    public ServerMessage Localized { get; } = message;
}

/// <summary>
/// Aktif tenant'ın logosu (Y6b). Okuma her üyeye açıktır; yükleme ve kaldırma <c>core.settings.manage</c> ister (API
/// denetler) ve firmanın denetim kaydına "Firma bilgileri → Logo" olarak yazılır.
/// </summary>
public interface ITenantLogo
{
    Task<TenantLogoInfo?> GetInfoAsync(CancellationToken cancellationToken);

    Task<(TenantLogoInfo Info, byte[] Data)?> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Dosya PNG/JPEG değilse veya büyükse <see cref="ArgumentException"/> (ParamName "logo"); taramadan geçemezse
    /// <see cref="TenantLogoRejectedException"/>.
    /// </summary>
    Task<TenantLogoInfo> SaveAsync(byte[] data, CancellationToken cancellationToken);

    /// <summary>Logo yoksa bir şey yapmaz.</summary>
    Task DeleteAsync(CancellationToken cancellationToken);
}
