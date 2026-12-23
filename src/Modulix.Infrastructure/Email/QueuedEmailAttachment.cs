using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Files;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// Kuyruktaki e-postanın eki (platform.EmailAttachments): kuyruğa yazıldığı andaki dosya bilgisi ve depo anahtarı. Şablon ya da eki sonradan silinse
/// de e-posta gönderilene kadar içerik korunur (yetim içerik temizliği). Platform tablosudur (RLS dışı): her sorguda <see cref="TenantId"/> açıkça süzülür.
/// </summary>
public sealed class QueuedEmailAttachment
{
    private QueuedEmailAttachment()
    {
        // EF Core için
    }

    internal QueuedEmailAttachment(Guid emailMessageId, Guid tenantId, EmailTemplateAttachment source)
    {
        Id = Guid.CreateVersion7();
        EmailMessageId = emailMessageId;
        TenantId = tenantId;
        FileName = source.FileName;
        ContentType = source.ContentType;
        SizeBytes = source.SizeBytes;
        StorageKey = source.StorageKey;
    }

    public Guid Id { get; private set; }

    public Guid EmailMessageId { get; private set; }

    public Guid TenantId { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public string StorageKey { get; private set; } = string.Empty;
}

internal sealed class QueuedEmailAttachmentConfiguration : IEntityTypeConfiguration<QueuedEmailAttachment>
{
    public void Configure(EntityTypeBuilder<QueuedEmailAttachment> builder)
    {
        builder.ToTable("EmailAttachments", DatabaseSchemas.Platform);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.TenantId).IsRequired();
        builder.Property(a => a.FileName).HasMaxLength(StoredFile.FileNameMaxLength).IsRequired();
        builder.Property(a => a.ContentType).HasMaxLength(StoredFile.ContentTypeMaxLength).IsRequired();
        builder.Property(a => a.StorageKey).HasMaxLength(StoredFile.StorageKeyLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.HasOne<QueuedEmail>().WithMany().HasForeignKey(a => a.EmailMessageId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => a.EmailMessageId);
        builder.HasIndex(a => a.TenantId);
    }
}
