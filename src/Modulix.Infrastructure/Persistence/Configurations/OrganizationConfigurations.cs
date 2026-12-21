using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Organization;
using Modulix.Core.Platform;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        // Tenant verisi (ADR-0008): core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("Companies", DatabaseSchemas.Core);
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.TenantId).IsRequired();
        builder.Property(c => c.Name).HasMaxLength(Company.NameMaxLength).IsRequired();
        builder.Property(c => c.IsDefault).IsRequired();
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.HasIndex(c => new { c.TenantId, c.Name }).IsUnique();

        // Tenant başına tek varsayılan şirket.
        builder.HasIndex(c => c.TenantId).IsUnique().HasDatabaseName("IX_Companies_TenantId_Default").HasFilter("[IsDefault] = 1");
        builder.HasAlternateKey(c => new { c.TenantId, c.Id });
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> builder)
    {
        builder.ToTable("Branches", DatabaseSchemas.Core);
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.TenantId).IsRequired();
        builder.Property(b => b.Name).HasMaxLength(Branch.NameMaxLength).IsRequired();
        builder.Property(b => b.CreatedAt).IsRequired();
        builder.HasIndex(b => new { b.TenantId, b.CompanyId, b.Name }).IsUnique();

        // Bileşik yabancı anahtar: şube ile şirket aynı tenant'ta olmak zorundadır. Şirket silinmeden önce şubeleri kaldırılır.
        builder.HasOne<Company>()
            .WithMany()
            .HasForeignKey(b => new { b.TenantId, b.CompanyId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MembershipCompanyConfiguration : IEntityTypeConfiguration<MembershipCompany>
{
    public void Configure(EntityTypeBuilder<MembershipCompany> builder)
    {
        // Üyeliğin şirket görevi (ADR-0008, adım 2): tenant verisidir; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("MembershipCompanies", DatabaseSchemas.Core);
        builder.HasKey(mc => mc.Id);
        builder.Property(mc => mc.Id).ValueGeneratedNever();
        builder.Property(mc => mc.TenantId).IsRequired();
        builder.Property(mc => mc.MembershipId).IsRequired();
        builder.Property(mc => mc.CompanyId).IsRequired();

        // Bileşik yabancı anahtar (ADR-0020 Dilim 2): görev ile üyelik aynı tenant'ta olmak zorundadır. Üyelik silinmeden önce
        // görevleri kaldırılır.
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(mc => new { mc.TenantId, mc.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(mc => mc.CreatedAt).IsRequired();

        // Geçici vekâlet (ADR-0008, adım 5): boş = süresiz görev; dolu = tarihli vekâlet.
        builder.Property(mc => mc.ValidFrom);
        builder.Property(mc => mc.ValidUntil);

        // Görevin idari varsayılan şubesi (ADR-0008, adım 5): boş = şube yok. Kapsam sınırı değildir.
        builder.Property(mc => mc.BranchId);

        // Aynı üyeliğe aynı şirket iki kez verilmez; erişilebilir şirket sorgusu bu üyelik üzerinden çalışır.
        builder.HasIndex(mc => new { mc.MembershipId, mc.CompanyId }).IsUnique();
        builder.HasIndex(mc => mc.CompanyId);

        // Bileşik yabancı anahtar: görev ile şirket aynı tenant'ta olmak zorundadır. Şirket silinmeden önce görevleri kaldırılır.
        builder.HasOne<Company>()
            .WithMany()
            .HasForeignKey(mc => new { mc.TenantId, mc.CompanyId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id })
            .OnDelete(DeleteBehavior.Restrict);

        // Varsayılan şube yabancı anahtarı (basit): şubenin aynı şirkete ait olduğu servis katmanında doğrulanır. Şube
        // silinmeden önce bu görevdeki varsayılanı kaldırılır.
        builder.HasOne<Branch>()
            .WithMany()
            .HasForeignKey(mc => mc.BranchId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MembershipManagerConfiguration : IEntityTypeConfiguration<MembershipManager>
{
    public void Configure(EntityTypeBuilder<MembershipManager> builder)
    {
        // Üyeliğin doğrudan yöneticisi (ADR-0070): tenant verisidir; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("MembershipManagers", DatabaseSchemas.Core, table =>
            table.HasCheckConstraint("CK_MembershipManagers_NotSelf", "[MembershipId] <> [ManagerMembershipId]"));
        builder.HasKey(mm => mm.Id);
        builder.Property(mm => mm.Id).ValueGeneratedNever();
        builder.Property(mm => mm.TenantId).IsRequired();
        builder.Property(mm => mm.MembershipId).IsRequired();
        builder.Property(mm => mm.ManagerMembershipId).IsRequired();
        builder.Property(mm => mm.CreatedAt).IsRequired();

        // Üyelik başına tek yönetici; yöneticinin astlarını bulan sorgu için ikinci dizin.
        builder.HasIndex(mm => new { mm.TenantId, mm.MembershipId }).IsUnique();
        builder.HasIndex(mm => new { mm.TenantId, mm.ManagerMembershipId });

        // Bileşik yabancı anahtarlar (aynı tenant). Ast tarafı Cascade (üyelik silinince satır gider); yönetici tarafı Restrict
        // (SQL Server aynı tabloya birden çok basamaklı yol kabul etmez; yönetici silinmeden önce satırlar kaldırılır).
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(mm => new { mm.TenantId, mm.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(mm => new { mm.TenantId, mm.ManagerMembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PositionConfiguration : IEntityTypeConfiguration<Position>
{
    public void Configure(EntityTypeBuilder<Position> builder)
    {
        // Pozisyon ağacı (ADR-0071): tenant verisidir; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("Positions", DatabaseSchemas.Core, table =>
            table.HasCheckConstraint("CK_Positions_NotSelfParent", "[ParentPositionId] <> [Id]"));
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.TenantId).IsRequired();
        builder.Property(p => p.Name).IsRequired().HasMaxLength(200);
        builder.Property(p => p.IsActive).IsRequired();
        builder.Property(p => p.Version).IsRequired().IsConcurrencyToken();
        builder.Property(p => p.CreatedAt).IsRequired();

        builder.HasAlternateKey(p => new { p.TenantId, p.Id });

        // Aynı üst altında ad benzersiz; süzgeçsiz, bu yüzden kökler (ParentPositionId NULL) de dahildir.
        builder.HasIndex(p => new { p.TenantId, p.ParentPositionId, p.Name }).IsUnique().HasFilter(null);

        // Üst pozisyon: bileşik yabancı anahtar (aynı tenant); silmede önce alt pozisyonlar kaldırılır.
        builder.HasOne<Position>()
            .WithMany()
            .HasForeignKey(p => new { p.TenantId, p.ParentPositionId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MembershipPositionConfiguration : IEntityTypeConfiguration<MembershipPosition>
{
    public void Configure(EntityTypeBuilder<MembershipPosition> builder)
    {
        // Üyeliğin pozisyonu (ADR-0071): tenant verisidir; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("MembershipPositions", DatabaseSchemas.Core);
        builder.HasKey(mp => mp.Id);
        builder.Property(mp => mp.Id).ValueGeneratedNever();
        builder.Property(mp => mp.TenantId).IsRequired();
        builder.Property(mp => mp.MembershipId).IsRequired();
        builder.Property(mp => mp.PositionId).IsRequired();
        builder.Property(mp => mp.CreatedAt).IsRequired();

        // Üyelik başına tek pozisyon; pozisyonun üyelerini bulan sorgu için ikinci dizin.
        builder.HasIndex(mp => new { mp.TenantId, mp.MembershipId }).IsUnique();
        builder.HasIndex(mp => new { mp.TenantId, mp.PositionId });

        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(mp => new { mp.TenantId, mp.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Position>()
            .WithMany()
            .HasForeignKey(mp => new { mp.TenantId, mp.PositionId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
