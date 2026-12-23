namespace Modulix.Shared.Files;

/// <summary>
/// Bir kayda bağlı dosyanın üst verisi (ADR-0040). İçerik <c>/api/files/{id}/content</c> ile indirilir; depolama anahtarı ve yol hiçbir yanıtta yoktur.
/// <c>ScanStatus</c>: <c>NotScanned</c> (taranmadı) ya da <c>Clean</c> (temiz); <c>Pending</c> ve <c>Infected</c> ayrılmış değerlerdir, yüklemede oluşmaz.
/// </summary>
public sealed record StoredFileDto(
    Guid Id,
    long Version,
    string EntityKey,
    Guid RecordId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    string ScanStatus,
    Guid? UploadedByUserId,
    DateTimeOffset CreatedAt);
