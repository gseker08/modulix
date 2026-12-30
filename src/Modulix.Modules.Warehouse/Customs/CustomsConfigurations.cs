using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Warehouse.Contracts.Customs;
using Modulix.Modules.Warehouse.Domain;
using Modulix.Modules.Warehouse.Persistence;

namespace Modulix.Modules.Warehouse.Customs;

internal sealed class GtipCatalogVersionConfiguration : IEntityTypeConfiguration<GtipCatalogVersion>
{
    public void Configure(EntityTypeBuilder<GtipCatalogVersion> builder)
    {
        // Platform kataloğu (ADR-0032 K9): TenantId taşımaz, RLS dışıdır.
        builder.ToTable("GtipCatalogVersions", IPlatformReferenceEntity.Schema);
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.Name).HasMaxLength(GtipCatalogRules.NameMaxLength).IsRequired();
        builder.Property(v => v.EffectiveFrom).HasColumnType("date");
        builder.Property(v => v.SourceFileName).HasMaxLength(GtipCatalogRules.FileNameMaxLength);

        // Bir tarihte tek sürüm yürürlüktedir; aynı tarihli ikinci sürüm hangisinin geçerli olduğunu belirsiz bırakırdı.
        builder.HasIndex(v => v.EffectiveFrom).IsUnique();
    }
}

internal sealed class GtipCatalogEntryConfiguration : IEntityTypeConfiguration<GtipCatalogEntry>
{
    public void Configure(EntityTypeBuilder<GtipCatalogEntry> builder)
    {
        builder.ToTable("GtipCatalogEntries", IPlatformReferenceEntity.Schema);

        // (Sürüm, kod) anahtarı hem tekilliği hem de kod ve kod ön eki aramasını (LIKE 'xxxx%') karşılar.
        builder.HasKey(e => new { e.VersionId, e.Code });
        builder.Property(e => e.Code).HasMaxLength(GtipRules.MaxLength).IsUnicode(false);
        builder.Property(e => e.Description).HasMaxLength(GtipCatalogRules.DescriptionMaxLength).IsRequired();
        builder.Property(e => e.Unit).HasMaxLength(GtipCatalogRules.UnitMaxLength);
        builder.HasOne<GtipCatalogVersion>().WithMany().HasForeignKey(e => e.VersionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RegimeProfileConfiguration : IEntityTypeConfiguration<RegimeProfile>
{
    public void Configure(EntityTypeBuilder<RegimeProfile> builder)
    {
        // Platform kataloğu (ADR-0032 K16): TenantId taşımaz, RLS dışıdır.
        builder.ToTable("RegimeProfiles", IPlatformReferenceEntity.Schema);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Code).HasMaxLength(RegimeProfile.CodeMaxLength).IsRequired();
        builder.Property(p => p.Name).HasMaxLength(RegimeProfile.NameMaxLength).IsRequired();
        builder.HasIndex(p => p.Code).IsUnique();
    }
}

internal sealed class RegimeProfileVersionConfiguration : IEntityTypeConfiguration<RegimeProfileVersion>
{
    public void Configure(EntityTypeBuilder<RegimeProfileVersion> builder)
    {
        builder.ToTable("RegimeProfileVersions", IPlatformReferenceEntity.Schema);
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.ContentJson).IsRequired();
        builder.Property(v => v.VerificationNote).HasMaxLength(RegimeProfileVersion.NoteMaxLength);
        builder.HasOne<RegimeProfile>().WithMany().HasForeignKey(v => v.ProfileId).OnDelete(DeleteBehavior.Restrict);

        // Profil başına sürüm numarası benzersizdir; en çok bir taslak ve bir yayın olabilir (filtreli benzersiz dizin).
        builder.HasIndex(v => new { v.ProfileId, v.Number }).IsUnique();
        // Aynı sütunda iki dizin olduğundan adlandırılmış dizin kullanılır (EF aksi halde ikisini birleştirir).
        builder.HasIndex(v => v.ProfileId, "UX_RegimeProfileVersions_Draft").IsUnique()
            .HasFilter($"[State] = {(int)RegimeProfileVersionState.Draft}");
        builder.HasIndex(v => v.ProfileId, "UX_RegimeProfileVersions_Published").IsUnique()
            .HasFilter($"[State] = {(int)RegimeProfileVersionState.Published}");
    }
}

internal sealed class PowerOfAttorneyConfiguration : IEntityTypeConfiguration<PowerOfAttorney>
{
    public void Configure(EntityTypeBuilder<PowerOfAttorney> builder)
    {
        WarehouseTables.ConfigureCommon(builder, "PowersOfAttorney");
        builder.Property(p => p.ValidFrom).IsRequired();
        builder.Property(p => p.Scope).HasMaxLength(PowerOfAttorney.ScopeMaxLength);
        builder.Property(p => p.DocumentReference).HasMaxLength(PowerOfAttorney.DocumentMaxLength);
        builder.Property(p => p.IsActive).HasDefaultValue(true);
        builder.ToTable(t => t.HasCheckConstraint("CK_PowersOfAttorney_Dates", "[ValidTo] IS NULL OR [ValidTo] >= [ValidFrom]"));

        // Müşavirin hangi ithalatçılar için geçerli vekâleti olduğunu bulmak için (ASN kapsamı).
        builder.HasIndex(p => new { p.TenantId, p.BrokerPartyId, p.ImporterPartyId });
        builder.HasIndex(p => new { p.TenantId, p.ImporterPartyId });

        // Ortak kayıtlar (ADR-0006): ithalatçı ve müşavir aynı tenant'ın firmasıdır; vekâleti olan firma silinemez.
        builder.HasOne<Party>().WithMany().HasForeignKey(p => new { p.TenantId, p.ImporterPartyId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Party>().WithMany().HasForeignKey(p => new { p.TenantId, p.BrokerPartyId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CustomsDeclarationConfiguration : IEntityTypeConfiguration<CustomsDeclaration>
{
    public void Configure(EntityTypeBuilder<CustomsDeclaration> builder)
    {
        WarehouseTables.ConfigureCommon(builder, "CustomsDeclarations");
        builder.Property(d => d.RegistrationNo).HasMaxLength(CustomsDeclaration.RegistrationNoMaxLength).IsRequired();
        builder.Property(d => d.RegistrationDate).HasColumnType("date");
        builder.Property(d => d.CustomsOffice).HasMaxLength(CustomsDeclaration.OfficeMaxLength);
        builder.Property(d => d.RegimeKey).HasMaxLength(ChoiceValueKeys.MaxLength).IsRequired();
        builder.Property(d => d.StatusKey).HasMaxLength(ChoiceValueKeys.MaxLength).IsRequired();
        builder.Property(d => d.ExternalReference).HasMaxLength(CustomsDeclaration.ExternalReferenceMaxLength);
        builder.Property(d => d.Description).HasMaxLength(CustomsDeclaration.DescriptionMaxLength);
        builder.HasIndex(d => new { d.TenantId, d.OwnerId }).HasDatabaseName("IX_CustomsDeclarations_Owner");

        builder.HasIndex(d => new { d.TenantId, d.RegistrationNo }).IsUnique().HasDatabaseName("UX_CustomsDeclarations_RegistrationNo");

        // Dış sistemden gelen aynı kayıt ikinci beyanname üretmez (K8); boş referanslar çakışmaz.
        builder.HasIndex(d => new { d.TenantId, d.ExternalReference }).IsUnique().HasDatabaseName("UX_CustomsDeclarations_ExternalReference")
            .HasFilter("[ExternalReference] IS NOT NULL");
        builder.HasIndex(d => new { d.TenantId, d.ImporterPartyId });
        builder.HasIndex(d => new { d.TenantId, d.BrokerPartyId });
        builder.HasIndex(d => new { d.TenantId, d.RegistrationDate });

        // Ortak kayıtlar (ADR-0006): ithalatçı ve müşavir aynı tenant'ın firmasıdır; beyannamesi olan firma silinemez.
        builder.HasOne<Party>().WithMany().HasForeignKey(d => new { d.TenantId, d.ImporterPartyId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Party>().WithMany().HasForeignKey(d => new { d.TenantId, d.BrokerPartyId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CustomsDeclarationLineConfiguration : IEntityTypeConfiguration<CustomsDeclarationLine>
{
    public void Configure(EntityTypeBuilder<CustomsDeclarationLine> builder)
    {
        WarehouseTables.ConfigureCommon(builder, "CustomsDeclarationLines");
        // GTİP metin: baştaki sıfırlar kaybolmasın (K9).
        builder.Property(l => l.Gtip).HasMaxLength(GtipRules.MaxLength).IsUnicode(false).IsRequired();
        builder.Property(l => l.Description).HasMaxLength(CustomsDeclarationLine.DescriptionMaxLength).IsRequired();
        builder.Property(l => l.ContainerTypeKey).HasMaxLength(ChoiceValueKeys.MaxLength).IsRequired();
        builder.Property(l => l.OriginCountryKey).HasMaxLength(ChoiceValueKeys.MaxLength).IsRequired();
        builder.Property(l => l.UnitKey).HasMaxLength(ChoiceValueKeys.MaxLength).IsRequired();
        builder.Property(l => l.GrossKg).HasPrecision(18, 3);
        builder.Property(l => l.NetKg).HasPrecision(18, 3);
        builder.Property(l => l.Quantity).HasPrecision(18, 3);

        // Net kilo brüt kilodan büyük olamaz (K17 değişmezi) ve satır numarası beyanname içinde benzersizdir.
        builder.ToTable(t => t.HasCheckConstraint("CK_CustomsDeclarationLines_Weights", "[NetKg] >= 0 AND [NetKg] <= [GrossKg]"));
        builder.HasIndex(l => new { l.TenantId, l.DeclarationId, l.LineNo }).IsUnique().HasDatabaseName("UX_CustomsDeclarationLines_LineNo");
        builder.HasIndex(l => new { l.TenantId, l.Gtip });

        // Beyanname aynı tenant'ta olmalıdır; satırı olan beyanname silinemez (önce satırlar silinir).
        builder.HasOne<CustomsDeclaration>().WithMany().HasForeignKey(l => new { l.TenantId, l.DeclarationId })
            .HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RegimeBindingConfiguration : IEntityTypeConfiguration<RegimeBinding>
{
    public void Configure(EntityTypeBuilder<RegimeBinding> builder)
    {
        WarehouseTables.ConfigureCommon(builder, "RegimeBindings");
        builder.Property(b => b.RegimeKey).HasMaxLength(ChoiceValueKeys.MaxLength).IsRequired();
        builder.Property(b => b.Enforcement).HasMaxLength(10).IsRequired();

        // Rejim başına tek bağlama. Profil platform tablosundadır; modül Core'a başvurmadığı için yabancı anahtar yoktur (profil silinmez, pasife alınır).
        builder.HasIndex(b => new { b.TenantId, b.RegimeKey }).IsUnique().HasDatabaseName("UX_RegimeBindings_RegimeKey");
    }
}
