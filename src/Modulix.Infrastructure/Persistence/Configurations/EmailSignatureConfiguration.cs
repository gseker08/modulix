using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Templates;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class EmailSignatureConfiguration : IEntityTypeConfiguration<EmailSignature>
{
    public void Configure(EntityTypeBuilder<EmailSignature> builder)
    {
        // E-posta imzası (ADR-0066 d1b): tenant verisi; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("EmailSignatures", DatabaseSchemas.Core);
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TenantId).IsRequired();
        builder.Property(s => s.Kind).HasConversion<byte>();
        builder.Property(s => s.Name).HasMaxLength(EmailSignature.NameMaxLength).IsRequired();
        builder.Property(s => s.BodyHtml).HasMaxLength(EmailSignature.BodyMaxLength).IsRequired();
        builder.Property(s => s.Version).IsConcurrencyToken();

        // Firmada tek kuruluş imzası; kullanıcı başına tek varsayılan imza.
        builder.HasIndex(s => s.TenantId).IsUnique().HasDatabaseName("IX_EmailSignatures_Organization").HasFilter("[Kind] = 1");
        builder.HasIndex(s => new { s.TenantId, s.OwnerUserId }).IsUnique().HasDatabaseName("IX_EmailSignatures_UserDefault").HasFilter("[Kind] = 2 AND [IsDefault] = 1");
        builder.HasIndex(s => new { s.TenantId, s.OwnerUserId, s.Kind }).HasDatabaseName("IX_EmailSignatures_Owner");
    }
}
