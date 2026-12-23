using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Core.Templates;

/// <summary>
/// E-posta şablonunun ek dosyası (ADR-0066). İçerik dosya deposundadır (<see cref="Files.IBlobStorage"/>) ve değişmez: kuyruktaki e-posta aynı depo
/// anahtarını paylaşır, kopya alınmaz. Anahtar dışarı verilmez. Tenant verisidir; Row-Level Security ile korunur.
/// </summary>
public sealed class EmailTemplateAttachment : ITenantEntity, ICompanyShared
{
    /// <summary>Şablon başına en çok ek sayısı.</summary>
    public const int MaxPerTemplate = 5;

    /// <summary>Bir şablonun (ve bir e-postanın) eklerinin en büyük toplam boyutu.</summary>
    public const long MaxTotalBytes = 10 * 1024 * 1024;

    private EmailTemplateAttachment()
    {
        // EF Core için
    }

    public EmailTemplateAttachment(Guid templateId, string fileName, string contentType, long sizeBytes, string sha256, string storageKey,
        Guid createdBy, DateTimeOffset createdAt)
    {
        Id = Guid.CreateVersion7();
        TemplateId = templateId;
        FileName = fileName;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        Sha256 = sha256;
        StorageKey = storageKey;
        CreatedBy = createdBy;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    /// <summary>Kaydederken aktif tenant'tan atanır; uygulama kodu yazmaz.</summary>
    public Guid TenantId { get; private set; }

    public Guid TemplateId { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    /// <summary>İçeriğin SHA-256 özeti, büyük harf onaltılık.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public string StorageKey { get; private set; } = string.Empty;

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}
