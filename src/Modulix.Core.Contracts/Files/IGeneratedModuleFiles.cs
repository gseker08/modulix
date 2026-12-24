using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Contracts.Files;

/// <summary>
/// <b>Sistemin ürettiği</b> modül dosyasının (ör. teklif PDF'i) ortak depoya yazılması (ADR-0040 K9). İçerik taranmaz ve <c>NotScanned</c> yazılır.
/// <b>Kullanıcının yüklediği ya da etkileyebildiği ham baytlar için kullanılmaz</b>; yükleme <see cref="IFileScanGate"/> ve <see cref="IModuleFiles"/> ile
/// yapılır. Kullanan yerlerin listesi mimari testle sabittir.
/// </summary>
public interface IGeneratedModuleFiles
{
    /// <summary>
    /// Kurallar <see cref="IModuleFiles.AddAsync"/> ile aynıdır (modüle ait dosya; üst veri çağıranın işlemiyle kesinleşir). Tek fark sınırdır:
    /// yükleme sınırı (<see cref="IFileLimits.MaxFileBytes"/>) üretilen içeriğe uygulanmaz, altyapıdaki sabit tavan (32 MB) geçerlidir.
    /// </summary>
    Task<StoredFileInfo> AddGeneratedAsync(RecordRef owner, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);
}
