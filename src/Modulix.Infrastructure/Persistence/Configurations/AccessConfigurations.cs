using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Core.Teams;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class ModuleEntitlementConfiguration : IEntityTypeConfiguration<ModuleEntitlement>
{
    public void Configure(EntityTypeBuilder<ModuleEntitlement> builder)
    {
        // Platform geneli: tenant kullanıcıları değil, platform yönetir. RLS dışındadır.
        builder.ToTable("ModuleEntitlements", DatabaseSchemas.Platform);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.ModuleKey).HasMaxLength(AccessKeys.ModuleKeyMaxLength).IsRequired();
        builder.Property(e => e.IsEnabled).IsRequired();
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.Source).IsRequired().HasDefaultValue(EntitlementSource.Manual);
        builder.Property(e => e.Note).HasMaxLength(ModuleEntitlement.NoteMaxLength);
        builder.HasIndex(e => new { e.TenantId, e.ModuleKey }).IsUnique();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        // Tenant verisi: core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("Roles", DatabaseSchemas.Core);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.TenantId).IsRequired();
        builder.Property(r => r.Name).HasMaxLength(Role.NameMaxLength).IsRequired();
        builder.PrimitiveCollection(r => r.Permissions).IsRequired();
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.HasIndex(r => new { r.TenantId, r.Name }).IsUnique();
        builder.Property(r => r.IsSystem).IsRequired();
        builder.Property(r => r.Scope).IsRequired().HasDefaultValue(Core.Contracts.Authorization.RecordScope.All);

        // Atanabilir düzey (ADR-0026 K6): mevcut roller yalnızca kullanıcıya atanır; departmana atama açık işaretlemeyle başlar.
        builder.Property(r => r.AssignLevel).IsRequired().HasDefaultValue(Core.Contracts.Authorization.RoleAssignLevel.User);
        builder.Ignore(r => r.AssignableToUnit);

        // Kapsam dışı ortak firma/kişileri gizleme (ADR-0026 K8): mevcut roller bugünkü davranışı korur (asgari kimlik görünür).
        builder.Property(r => r.HideOutOfScopeShared).IsRequired().HasDefaultValue(false);
        builder.Ignore(r => r.AssignableToUser);
        builder.Ignore(r => r.AssignableToTeam);

        // Her tenant'ta en fazla bir sistem rolü ("Yönetici").
        builder.HasIndex(r => r.TenantId)
            .IsUnique()
            .HasFilter("[IsSystem] = 1")
            .HasDatabaseName("IX_Roles_TenantId_SystemRole");

        // Rol atamaları (TenantId, RoleId) ile bağlanır: başka tenant'ın rolü veritabanı düzeyinde de atanamaz.
        builder.HasAlternateKey(r => new { r.TenantId, r.Id });
    }
}

internal sealed class MembershipRoleConfiguration : IEntityTypeConfiguration<MembershipRole>
{
    public void Configure(EntityTypeBuilder<MembershipRole> builder)
    {
        // Tenant verisi: core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("MembershipRoles", DatabaseSchemas.Core);
        builder.HasKey(mr => mr.Id);
        builder.Property(mr => mr.Id).ValueGeneratedNever();
        builder.Property(mr => mr.TenantId).IsRequired();
        builder.HasIndex(mr => new { mr.TenantId, mr.MembershipId, mr.RoleId }).IsUnique();

        // Bileşik yabancı anahtar (ADR-0020 Dilim 2): atama ile üyelik aynı tenant'ta olmak zorundadır; üyeliğin etkin olduğu
        // servis katmanında ayrıca doğrulanır. Üyelik silinmeden önce rol atamaları kaldırılır.
        builder.Property(mr => mr.MembershipId).IsRequired();
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(mr => new { mr.TenantId, mr.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);

        // Rol yabancı anahtarı tenant içindedir: başka tenant'ın rolü veritabanı düzeyinde de atanamaz.
        builder.HasOne<Role>()
            .WithMany()
            .HasForeignKey(mr => new { mr.TenantId, mr.RoleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TeamConfiguration : IEntityTypeConfiguration<Team>
{
    public void Configure(EntityTypeBuilder<Team> builder)
    {
        // Tenant verisi (Y8): core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("Teams", DatabaseSchemas.Core);
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.Name).HasMaxLength(Team.NameMaxLength).IsRequired();
        builder.Property(t => t.Description).HasMaxLength(Team.DescriptionMaxLength);
        builder.Property(t => t.CreatedAt).IsRequired();
        builder.HasIndex(t => new { t.TenantId, t.Name }).IsUnique();
        builder.HasAlternateKey(t => new { t.TenantId, t.Id });

        // Departmanın varsayılan ekibi (ADR-0068): departman başına en fazla bir ekip; elle yönetilen ekiplerde alan boştur.
        builder.Property(t => t.BusinessUnitId);
        builder.Ignore(t => t.IsDepartmentDefault);
        builder.HasIndex(t => new { t.TenantId, t.BusinessUnitId }).IsUnique().HasFilter("[BusinessUnitId] IS NOT NULL").HasDatabaseName("UX_Teams_BusinessUnit");

        // Servis departmanı silerken ekibi de siler. Basamaklı silme, bu sütunu bilmeyen önceki sürüm kodu içindir:
        // geçiş sırasında eski sürüm departman silerse yabancı anahtar ihlali yerine ekip de (üyeleri ve rolleriyle) silinir.
        builder.HasOne<BusinessUnit>()
            .WithMany()
            .HasForeignKey(t => new { t.TenantId, t.BusinessUnitId })
            .HasPrincipalKey(u => new { u.TenantId, u.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TeamRoleConfiguration : IEntityTypeConfiguration<TeamRole>
{
    public void Configure(EntityTypeBuilder<TeamRole> builder)
    {
        builder.ToTable("TeamRoles", DatabaseSchemas.Core);
        builder.HasKey(tr => tr.Id);
        builder.Property(tr => tr.Id).ValueGeneratedNever();
        builder.Property(tr => tr.TenantId).IsRequired();
        builder.HasIndex(tr => new { tr.TenantId, tr.TeamId, tr.RoleId }).IsUnique();
        builder.HasIndex(tr => new { tr.TenantId, tr.RoleId });

        // Bileşik yabancı anahtarlar tenant içindedir. Ekip silinince ekip rolleri de silinir; rol silinirken atamaları
        // aynı işlemde taşınır ya da kaldırılır (BusinessUnitRole ile aynı davranış).
        builder.HasOne<Team>()
            .WithMany()
            .HasForeignKey(tr => new { tr.TenantId, tr.TeamId })
            .HasPrincipalKey(t => new { t.TenantId, t.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Core.Authorization.Role>()
            .WithMany()
            .HasForeignKey(tr => new { tr.TenantId, tr.RoleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TeamMemberConfiguration : IEntityTypeConfiguration<TeamMember>
{
    public void Configure(EntityTypeBuilder<TeamMember> builder)
    {
        builder.ToTable("TeamMembers", DatabaseSchemas.Core);
        builder.HasKey(tm => tm.Id);
        builder.Property(tm => tm.Id).ValueGeneratedNever();
        builder.Property(tm => tm.TenantId).IsRequired();
        builder.HasIndex(tm => new { tm.TenantId, tm.TeamId, tm.MembershipId }).IsUnique();

        // Kapsam hesabı kişinin ekiplerinden başlar.
        builder.HasIndex(tm => new { tm.TenantId, tm.MembershipId });

        // Birincil ekip: üyelik başına en fazla bir işaretli satır.
        builder.Property(tm => tm.IsPrimary).IsRequired().HasDefaultValue(false);
        builder.HasIndex(tm => new { tm.TenantId, tm.MembershipId }).IsUnique().HasFilter("[IsPrimary] = 1").HasDatabaseName("UX_TeamMembers_Primary");

        // Bileşik yabancı anahtar (ADR-0020 Dilim 2): ekip üyeliği ile üyelik aynı tenant'ta olmak zorundadır. Üyelik silinince
        // ekip üyeliği de silinir.
        builder.Property(tm => tm.MembershipId).IsRequired();
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(tm => new { tm.TenantId, tm.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Cascade);

        // Ekip yabancı anahtarı tenant içindedir. Ekip silinince ekip üyeliği de silinir.
        builder.HasOne<Team>()
            .WithMany()
            .HasForeignKey(tm => new { tm.TenantId, tm.TeamId })
            .HasPrincipalKey(t => new { t.TenantId, t.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RoleScopeOverrideConfiguration : IEntityTypeConfiguration<RoleScopeOverride>
{
    public void Configure(EntityTypeBuilder<RoleScopeOverride> builder)
    {
        // Tenant verisi (ADR-0030 K2): core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("RoleScopeOverrides", DatabaseSchemas.Core);
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.TenantId).IsRequired();
        builder.Property(o => o.EntityKey).HasMaxLength(AccessKeys.EntityKeyMaxLength).IsRequired();
        builder.Property(o => o.Scope).IsRequired();

        // Bir rolün bir türde tek istisnası olur; kapsam hesabı rol kimliklerinden başlar.
        builder.HasIndex(o => new { o.TenantId, o.RoleId, o.EntityKey }).IsUnique();

        // Rol yabancı anahtarı tenant içindedir: başka tenant'ın rolüne istisna veritabanı düzeyinde de bağlanamaz.
        // Rol silinince istisnaları da silinir.
        builder.HasOne<Role>()
            .WithMany()
            .HasForeignKey(o => new { o.TenantId, o.RoleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RoleScopeOperationOverrideConfiguration : IEntityTypeConfiguration<RoleScopeOperationOverride>
{
    public void Configure(EntityTypeBuilder<RoleScopeOperationOverride> builder)
    {
        // Tenant verisi: işlem başına (güncelleme/silme/atama) kapsam hücresi; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("RoleScopeOperationOverrides", DatabaseSchemas.Core);
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.TenantId).IsRequired();
        builder.Property(o => o.EntityKey).HasMaxLength(AccessKeys.EntityKeyMaxLength).IsRequired();
        builder.Property(o => o.Operation).IsRequired();
        builder.Property(o => o.Scope).IsRequired();

        // Bir rolün bir türde bir işlem için tek hücresi olur.
        builder.HasIndex(o => new { o.TenantId, o.RoleId, o.EntityKey, o.Operation }).IsUnique();

        // Rol yabancı anahtarı tenant içindedir; rol silinince hücreleri de silinir.
        builder.HasOne<Role>()
            .WithMany()
            .HasForeignKey(o => new { o.TenantId, o.RoleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TenantScopeLimitConfiguration : IEntityTypeConfiguration<TenantScopeLimit>
{
    public void Configure(EntityTypeBuilder<TenantScopeLimit> builder)
    {
        // Platform geneli (ADR-0030 K4): tavanı platform yöneticisi yazar, firma okur. RLS dışındadır; okuma her zaman
        // aktif tenant'ın kimliğiyle açıkça süzülür.
        builder.ToTable("TenantScopeLimits", DatabaseSchemas.Platform);
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.EntityKey).HasMaxLength(AccessKeys.EntityKeyMaxLength).IsRequired();
        builder.Property(l => l.MaxScope).IsRequired();
        builder.Property(l => l.AppliesToAdministrators).IsRequired().HasDefaultValue(false);
        builder.Property(l => l.UpdatedAt).IsRequired();
        builder.HasIndex(l => new { l.TenantId, l.EntityKey }).IsUnique();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(l => l.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoleMenuItemConfiguration : IEntityTypeConfiguration<RoleMenuItem>
{
    public void Configure(EntityTypeBuilder<RoleMenuItem> builder)
    {
        // Tenant verisi (E8 dilim 2): core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("RoleMenuItems", DatabaseSchemas.Core);
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.TenantId).IsRequired();
        builder.Property(i => i.ItemKey).HasMaxLength(RoleMenuItem.KeyMaxLength).IsUnicode(false).IsRequired();
        builder.Property(i => i.Hidden).IsRequired();

        // Bir rolün bir menü öğesinde tek satırı olur; menü hesabı rol kimliklerinden başlar.
        builder.HasIndex(i => new { i.TenantId, i.RoleId, i.ItemKey }).IsUnique();

        // Rol yabancı anahtarı tenant içindedir: başka tenant'ın rolüne düzen veritabanı düzeyinde de bağlanamaz. Rol silinince düzeni de silinir.
        builder.HasOne<Role>()
            .WithMany()
            .HasForeignKey(i => new { i.TenantId, i.RoleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecordShareConfiguration : IEntityTypeConfiguration<RecordShare>
{
    public void Configure(EntityTypeBuilder<RecordShare> builder)
    {
        // Tenant verisi (ADR-0069): core şemasında; Row-Level Security ile korunur (migration: TenantIsolationSql).
        builder.ToTable("RecordShares", DatabaseSchemas.Core, t => t.HasCheckConstraint(
            "CK_RecordShares_Target",
            "([TargetMembershipId] IS NOT NULL AND [TargetTeamId] IS NULL) OR ([TargetMembershipId] IS NULL AND [TargetTeamId] IS NOT NULL)"));
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TenantId).IsRequired();
        builder.Property(s => s.EntityKey).HasMaxLength(RecordShare.EntityKeyMaxLength).IsRequired();
        builder.Property(s => s.RecordId).IsRequired();
        builder.Property(s => s.TargetKind).IsRequired();
        builder.Property(s => s.Rights).IsRequired();
        builder.Property(s => s.CreatedAt).IsRequired();

        // Bir kayıt aynı hedefe tek satırla paylaşılır.
        builder.HasIndex(s => new { s.TenantId, s.EntityKey, s.RecordId, s.TargetMembershipId })
            .IsUnique().HasFilter("[TargetMembershipId] IS NOT NULL").HasDatabaseName("UX_RecordShares_Member");
        builder.HasIndex(s => new { s.TenantId, s.EntityKey, s.RecordId, s.TargetTeamId })
            .IsUnique().HasFilter("[TargetTeamId] IS NOT NULL").HasDatabaseName("UX_RecordShares_Team");

        // Arama hedeften başlar (kullanıcıya paylaşılanlar).
        builder.HasIndex(s => new { s.TenantId, s.TargetMembershipId, s.EntityKey });
        builder.HasIndex(s => new { s.TenantId, s.TargetTeamId, s.EntityKey });

        // Bileşik yabancı anahtarlar tenant içindedir (ADR-0020). Üyelik ya da ekip silinince paylaşım da silinir.
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(s => new { s.TenantId, s.TargetMembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Team>()
            .WithMany()
            .HasForeignKey(s => new { s.TenantId, s.TargetTeamId })
            .HasPrincipalKey(t => new { t.TenantId, t.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
