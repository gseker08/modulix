namespace Modulix.Core.Files;

/// <summary>
/// Zararlı içerik tarayıcısı adaptörü (ADR-0040 K3). Yalnızca kesin "temiz" yanıtı <see cref="FileScanVerdict.Clean"/> sayılır; ulaşılamama,
/// zaman aşımı, hata ve tanınmayan yanıt <see cref="FileScanVerdict.Unavailable"/> sonucudur. Çağıranın iptali istisna olarak yükselir.
/// </summary>
public interface IFileScanner
{
    Task<FileScanResult> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken);
}

public enum FileScanVerdict
{
    Unavailable,
    Clean,
    Infected,
}

/// <summary>
/// Tarama sonucu. <see cref="Detail"/> zararlıda imza adı, ulaşılamamada nedendir; yalnızca denetim kaydına ve günlüğe yazılır, istemciye gitmez.
/// </summary>
public sealed record FileScanResult(FileScanVerdict Verdict, string? Detail = null);

/// <summary>Kullanılacak tarayıcı.</summary>
public enum FileScanProvider
{
    /// <summary>Tarama kapalı (varsayılan); dosyalar <c>NotScanned</c> olarak saklanır.</summary>
    None,

    /// <summary>ClamAV <c>clamd</c> TCP <c>INSTREAM</c>.</summary>
    ClamAv,
}

/// <summary>Tarayıcıya ulaşılamadığında yapılacak.</summary>
public enum FileScanUnavailablePolicy
{
    /// <summary>Yükleme reddedilir (varsayılan).</summary>
    Reject,

    /// <summary>Dosya <c>NotScanned</c> olarak kabul edilir ve uyarı günlüğü yazılır.</summary>
    Allow,
}

/// <summary>Tarama ayarları (<c>Storage:Scan</c>).</summary>
public sealed class FileScanOptions
{
    public FileScanProvider Provider { get; set; } = FileScanProvider.None;

    /// <summary><c>clamd</c> sunucusu; <see cref="Provider"/> <c>ClamAv</c> iken zorunlu.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 3310;

    /// <summary>Bağlantı, gönderim ve yanıt için toplam süre (saniye, 1-300).</summary>
    public int TimeoutSeconds { get; set; } = 30;

    public FileScanUnavailablePolicy OnUnavailable { get; set; } = FileScanUnavailablePolicy.Reject;
}
