using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Contracts.Files;

/// <summary>
/// Yüklenen içeriğin depoya yazılmadan önce zararlı içerik taraması (ADR-0040 K3). Tarama yapılandırmayla açılır (<c>Storage:Scan:Provider</c>);
/// kapalıyken içerik <c>NotScanned</c> olarak geçer. Ağ çağrısı yaptığı için <b>açık veritabanı işlemi dışında</b>, yetki ve doğrulama denetimlerinden
/// sonra çağrılır. Modül, dosyayı yalnızca buradan aldığı <see cref="ScannedContent"/> ile yazabilir (<see cref="IModuleFiles.AddAsync"/>).
/// </summary>
public interface IFileScanGate
{
    /// <summary>
    /// İçeriği tarar. Reddedilirse <see cref="FileScanOutcome.Error"/> doludur (zararlı içerik ya da tarama yapılamadı) ve hiçbir şey yazılmamalıdır;
    /// zararlı içerik reddi ayrıca denetim kaydına yazılır. <paramref name="owner"/> dosyanın bağlanacağı kayıttır.
    /// </summary>
    Task<FileScanOutcome> ScanAsync(RecordRef owner, string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);
}

/// <summary>Tarama sonucu: kabul edilen içerik ya da ret iletisi (ikisinden yalnızca biri doludur).</summary>
public sealed record FileScanOutcome(ScannedContent? Content, ServerMessage? Error);

/// <summary>
/// Tarama kapısından geçmiş içerik. Yalnızca altyapı oluşturur; içeriğin kopyasını taşır, böylece çağıran taramadan sonra baytları değiştiremez.
/// </summary>
public sealed class ScannedContent
{
    internal ScannedContent(byte[] content, string scanStatus)
    {
        Content = content;
        ScanStatus = scanStatus;
    }

    public ReadOnlyMemory<byte> Content { get; }

    /// <summary>Dosyaya yazılacak durum: <c>Clean</c> ya da <c>NotScanned</c>.</summary>
    public string ScanStatus { get; }
}
