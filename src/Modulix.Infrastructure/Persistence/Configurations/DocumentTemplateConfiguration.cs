using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Templates.Documents;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class DocumentTemplateConfiguration : IEntityTypeConfiguration<DocumentTemplate>
{
    public void Configure(EntityTypeBuilder<DocumentTemplate> builder)
    {
        // Belge şablonu (ADR-0066 d4): tenant verisi; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("DocumentTemplates", DatabaseSchemas.Core);
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.Name).HasMaxLength(DocumentTemplate.NameMaxLength).IsRequired();
        builder.Property(t => t.NameKey).HasMaxLength(DocumentTemplate.NameMaxLength * 2).IsRequired();
        builder.Property(t => t.ScopeKey).HasMaxLength(DocumentTemplate.ScopeKeyMaxLength).IsRequired();
        builder.Property(t => t.EntityKey).HasMaxLength(DocumentTemplate.EntityKeyMaxLength).IsRequired();
        builder.Property(t => t.DocumentKind).HasMaxLength(DocumentTemplate.DocumentKindMaxLength);
        builder.Property(t => t.Scope).HasConversion<byte>();
        builder.Property(t => t.Status).HasConversion<byte>();
        builder.Property(t => t.Version).IsConcurrencyToken();

        // Kapsam içinde aynı ad bir kez; liste sıralaması; "Belge oluştur" için kayıt türüne göre etkin şablonlar.
        builder.HasIndex(t => new { t.TenantId, t.ScopeKey, t.NameKey }).IsUnique();
        builder.HasIndex(t => new { t.TenantId, t.UpdatedAt });
        builder.HasIndex(t => new { t.TenantId, t.EntityKey, t.Status });
    }
}

internal sealed class DocumentTemplateTextConfiguration : IEntityTypeConfiguration<DocumentTemplateText>
{
    public void Configure(EntityTypeBuilder<DocumentTemplateText> builder)
    {
        // Belge şablonunun dil başına metinleri (ADR-0066 d4): tenant verisi; Row-Level Security ile korunur. Şablon silinince silinir.
        builder.ToTable("DocumentTemplateTexts", DatabaseSchemas.Core);
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.Language).HasMaxLength(5).IsRequired();
        builder.Property(t => t.BodyHtml).IsRequired();
        builder.Property(t => t.HeaderText).HasMaxLength(DocumentTemplateText.HeaderTextMaxLength).IsRequired();
        builder.Property(t => t.FooterText).HasMaxLength(DocumentTemplateText.FooterTextMaxLength).IsRequired();
        builder.HasOne<DocumentTemplate>().WithMany().HasForeignKey(t => t.TemplateId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => new { t.TenantId, t.TemplateId, t.Language }).IsUnique();
    }
}
