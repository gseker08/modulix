using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Contracts.Files;

/// <summary>
/// Sistemde zaten duran eski içeriğin ortak depoya taşınması (ADR-0024 §4.14). İçerik taranmaz ve <c>NotScanned</c> yazılır (geriye dönük tarama yoktur).
/// <b>Yeni yükleme için kullanılmaz</b>; yeni yükleme <see cref="IFileScanGate"/> ve <see cref="IModuleFiles"/> ile yapılır. Kullanan yerlerin listesi
/// mimari testle sabittir ve yalnızca küçülür.
/// </summary>
public interface ILegacyFileImport
{
    /// <summary>Kurallar <see cref="IModuleFiles.AddAsync"/> ile aynıdır: üst veri çağıranın işlemiyle kesinleşir.</summary>
    Task<StoredFileInfo> ImportAsync(RecordRef owner, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);
}
