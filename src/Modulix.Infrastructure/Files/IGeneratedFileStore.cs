using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Records;

namespace Modulix.Infrastructure.Files;

/// <summary>
/// Sistemin kendi ürettiği dosyanın (ör. belge şablonundan PDF) kayda eklenmesi. Yetki, tür ve sınır denetimleri <see cref="IFileStore.AddAsync"/> ile
/// aynıdır; içerik kullanıcıdan gelmediği için taranmaz. Modüllere açık değildir.
/// </summary>
internal interface IGeneratedFileStore
{
    Task<RecordResult<StoredFileInfo>> AddGeneratedAsync(RecordRef record, string fileName, Stream content, CancellationToken cancellationToken);
}
