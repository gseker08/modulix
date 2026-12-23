using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Files;
using Modulix.Core.Templates;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class EmailTemplateConfiguration : IEntityTypeConfiguration<EmailTemplate>
{
    public void Configure(EntityTypeBuilder<EmailTemplate> builder)
    {
        // E-posta şablonu (ADR-0066): tenant verisi; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("EmailTemplates", DatabaseSchemas.Core);
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.Name).HasMaxLength(EmailTemplate.NameMaxLength).IsRequired();
        builder.Property(t => t.NameKey).HasMaxLength(EmailTemplate.NameMaxLength * 2).IsRequired();
        builder.Property(t => t.ScopeKey).HasMaxLength(EmailTemplate.ScopeKeyMaxLength).IsRequired();
        builder.Property(t => t.EntityKey).HasMaxLength(EmailTemplate.EntityKeyMaxLength);
        builder.Property(t => t.UsageLabel).HasMaxLength(EmailTemplate.UsageLabelMaxLength);
        builder.Property(t => t.Scope).HasConversion<byte>();
        builder.Property(t => t.Status).HasConversion<byte>();
        builder.Property(t => t.Version).IsConcurrencyToken();

        // Kapsam içinde aynı ad bir kez; liste sıralaması.
        builder.HasIndex(t => new { t.TenantId, t.ScopeKey, t.NameKey }).IsUnique();
        builder.HasIndex(t => new { t.TenantId, t.UpdatedAt });
    }
}

internal sealed class EmailTemplateTextConfiguration : IEntityTypeConfiguration<EmailTemplateText>
{
    public void Configure(EntityTypeBuilder<EmailTemplateText> builder)
    {
        // Şablonun dil başına konu ve gövdesi (ADR-0066): tenant verisi; Row-Level Security ile korunur. Şablon silinince silinir.
        builder.ToTable("EmailTemplateTexts", DatabaseSchemas.Core);
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.Language).HasMaxLength(5).IsRequired();
        builder.Property(t => t.Subject).HasMaxLength(EmailTemplateText.SubjectMaxLength).IsRequired();
        builder.Property(t => t.BodyHtml).IsRequired();
        builder.HasOne<EmailTemplate>().WithMany().HasForeignKey(t => t.TemplateId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => new { t.TenantId, t.TemplateId, t.Language }).IsUnique();
    }
}

internal sealed class EmailTemplateAttachmentConfiguration : IEntityTypeConfiguration<EmailTemplateAttachment>
{
    public void Configure(EntityTypeBuilder<EmailTemplateAttachment> builder)
    {
        // Şablonun ek dosyaları (ADR-0066): tenant verisi; Row-Level Security ile korunur. İçerik dosya deposundadır; şablon silinince satır silinir.
        builder.ToTable("EmailTemplateAttachments", DatabaseSchemas.Core);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.TenantId).IsRequired();
        builder.Property(a => a.FileName).HasMaxLength(StoredFile.FileNameMaxLength).IsRequired();
        builder.Property(a => a.ContentType).HasMaxLength(StoredFile.ContentTypeMaxLength).IsRequired();
        builder.Property(a => a.Sha256).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(a => a.StorageKey).HasMaxLength(StoredFile.StorageKeyLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.HasOne<EmailTemplate>().WithMany().HasForeignKey(a => a.TemplateId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => new { a.TenantId, a.TemplateId });
    }
}
