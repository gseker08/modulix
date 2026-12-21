using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class EmailBccAddressConfiguration : IEntityTypeConfiguration<EmailBccAddress>
{
    public void Configure(EntityTypeBuilder<EmailBccAddress> builder)
    {
        CrmTables.ConfigureCommon(builder, "EmailBccAddresses");
        builder.Property(a => a.UserId).IsRequired();
        builder.Property(a => a.MembershipId).IsRequired();
        builder.Property(a => a.TokenHash).HasMaxLength(EmailBccAddress.TokenHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(a => a.TokenHint).HasMaxLength(EmailBccAddress.TokenHintLength).IsUnicode(false).IsRequired();
        builder.HasIndex(a => new { a.TenantId, a.TokenHash }).IsUnique().HasDatabaseName("UX_EmailBccAddresses_Token");
        // Kullanıcı başına aynı anda tek etkin (iptal edilmemiş) adres olur.
        builder.HasIndex(a => new { a.TenantId, a.UserId }).IsUnique().HasFilter("[RevokedAt] IS NULL").HasDatabaseName("UX_EmailBccAddresses_ActiveUser");
    }
}

internal sealed class EmailBccMessageConfiguration : IEntityTypeConfiguration<EmailBccMessage>
{
    public void Configure(EntityTypeBuilder<EmailBccMessage> builder)
    {
        CrmTables.ConfigureCommon(builder, "EmailBccMessages");
        builder.Property(m => m.UserId).IsRequired();
        builder.Property(m => m.MessageId).HasMaxLength(EmailBccMessage.MessageIdMaxLength).IsRequired();
        builder.Property(m => m.Subject).HasMaxLength(EmailBccMessage.SubjectMaxLength).IsRequired();
        builder.Property(m => m.FromAddress).HasMaxLength(EmailBccMessage.FromMaxLength).IsRequired();
        builder.Property(m => m.BodyText).HasMaxLength(EmailBccMessage.BodyMaxLength).IsRequired();
        builder.Property(m => m.RecipientsJson).HasMaxLength(EmailBccMessage.RecipientsMaxLength).IsRequired();
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(EmailBccMessage.StatusMaxLength).IsRequired();
        builder.Property(m => m.AuthState).HasConversion<string>().HasMaxLength(EmailBccMessage.StatusMaxLength).IsRequired();
        // Aynı ileti (kullanıcı, Message-ID) bir kez saklanır; eşzamanlı ikinci teslim benzersiz indekse takılır.
        builder.HasIndex(m => new { m.TenantId, m.UserId, m.MessageId }).IsUnique().HasDatabaseName("UX_EmailBccMessages_UserMessage");
        // Kullanıcının eşleşmeyenler kutusu ve süresi dolanların temizliği.
        builder.HasIndex(m => new { m.TenantId, m.UserId, m.Status, m.ExpiresAt }).HasDatabaseName("IX_EmailBccMessages_UserStatus");
    }
}

internal sealed class EmailBccLinkConfiguration : IEntityTypeConfiguration<EmailBccLink>
{
    public void Configure(EntityTypeBuilder<EmailBccLink> builder)
    {
        CrmTables.ConfigureCommon(builder, "EmailBccLinks");
        builder.Property(l => l.MessageId).IsRequired();
        builder.HasOne<EmailBccMessage>()
            .WithMany()
            .HasForeignKey(l => new { l.TenantId, l.MessageId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Cascade);
        // Boş değerler de eşit sayılır: ileti başına aynı firma/kişi bağı bir kez yazılır (filtre kaldırıldı).
        builder.HasIndex(l => new { l.TenantId, l.MessageId, l.CompanyId, l.ContactId }).IsUnique().HasFilter(null).HasDatabaseName("UX_EmailBccLinks_Target");
        builder.HasIndex(l => new { l.TenantId, l.CompanyId, l.MessageId }).HasDatabaseName("IX_EmailBccLinks_Company");
        builder.HasIndex(l => new { l.TenantId, l.ContactId, l.MessageId }).HasDatabaseName("IX_EmailBccLinks_Contact");
    }
}
