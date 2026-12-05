using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Development.Demo;
using Modulix.Api.Tenancy;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Organization;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;

namespace Modulix.Api.Development;

/// <summary>
/// Yalnızca geliştirme ortamı için örnek veri. Tekrar çalıştırmak güvenlidir.
///   dotnet run --project src/Modulix.Api -- seed
/// İki adımda çalışır: önce temel (2 tenant, demo kullanıcıları, platform yöneticisi, modül hakları; her tenant'ta tüm
/// izinleri olan "Yönetici" rolü bütün demo üyelerine atanır), sonra içerik: her tenant için açık modüllerin
/// <see cref="IDemoSeedPart"/> bölümleri gerçek API uçlarından demo kullanıcılarının oturumuyla yazar
/// (<see cref="DemoSeedHost"/>). Acme'de bütün modüller, Beta'da yalnızca Lojistik açıktır.
/// </summary>
public static class DemoDataSeeder
{
    /// <summary>Yalnızca yerel geliştirme şifresi; gerçek ortamda bu kullanıcılar oluşturulmaz.</summary>
    public const string DemoPassword = "Modulix.Demo1";

    public const string PlatformEmail = "platform@modulix.demo";

    /// <summary>Demo firmaları ve üyeleri. Her firmanın ilk üyesi yöneticidir; içerik bölümleri varsayılan olarak onun oturumuyla yazar.</summary>
    public static readonly IReadOnlyList<DemoTenant> Tenants =
    [
        new("Acme Lojistik", "acme",
            ["crm", "logistics", "contracts", "orders", "support", "marketing", "warehouse", "fleet", "hr", "accounting"],
            [
                new("ayse", "ayse@acme.demo", "Ayşe Yılmaz", "Genel Müdür"),
                new("deniz", "deniz@ortak.demo", "Deniz Demir", "Mali İşler Müdürü"),
                new("can", "can@acme.demo", "Can Öztürk", "Satış Temsilcisi"),
                new("elif", "elif@acme.demo", "Elif Şahin", "Müşteri Destek Uzmanı"),
                new("burak", "burak@acme.demo", "Burak Çelik", "Operasyon ve Depo Sorumlusu"),
                new("zeynep", "zeynep@acme.demo", "Zeynep Arslan", "İnsan Kaynakları Uzmanı"),
            ]),
        new("Beta Taşımacılık", "beta",
            ["logistics"],
            [
                new("mehmet", "mehmet@beta.demo", "Mehmet Kaya", "Firma Sahibi"),
                new("deniz", "deniz@ortak.demo", "Deniz Demir", "Mali İşler Danışmanı"),
                new("hakan", "hakan@beta.demo", "Hakan Aksoy", "Sevkiyat Planlama Sorumlusu"),
            ]),
    ];

    /// <summary>Temel: tenant'lar, kullanıcılar, üyelikler, modül hakları ve yönetici rolü. API gerektirmez.</summary>
    public static async Task SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        var entitlements = scope.ServiceProvider.GetRequiredService<IModuleEntitlements>();

        // Platform yöneticisi (Y4): hiçbir firmaya üye değildir.
        var platform = await EnsureUserAsync(users, PlatformEmail, "Platform Yöneticisi");
        if (!platform.IsPlatformAdministrator)
        {
            platform.IsPlatformAdministrator = true;
            await users.UpdateAsync(platform);
        }

        foreach (DemoTenant demo in Tenants)
        {
            var tenant = await EnsureTenantAsync(db, demo.Name, demo.Slug, cancellationToken);
            foreach (DemoMember member in demo.Members)
            {
                var user = await EnsureUserAsync(users, member.Email, member.DisplayName);
                await EnsureMembershipAsync(db, tenant, user, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);

            // Modül hakları bağımlılık sırasıyla verilir (ör. Pazarlama CRM'i ister); liste o sırada yazılıdır.
            foreach (string moduleKey in demo.Modules)
            {
                await entitlements.SetEnabledAsync(tenant.Id, moduleKey, enabled: true, cancellationToken);
            }

            await EnsureAdministratorsAsync(services, tenant, cancellationToken);
        }
    }

    /// <summary>
    /// İçerik: her demo firması için bölümleri sırayla çalıştırır. <paramref name="login"/> verilen e-postayla oturum açmış
    /// API istemcisi döner (tenant kimliği, tenant seçilsin mi). Dolu bölüm atlanır.
    /// </summary>
    public static async Task SeedContentAsync(
        IServiceProvider services, Func<string, Guid, bool, Task<DemoApi>> login, Action<string> log, CancellationToken cancellationToken = default)
    {
        IDemoSeedPart[] parts =
        [
            .. typeof(DemoDataSeeder).Assembly.GetTypes()
                .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IDemoSeedPart).IsAssignableFrom(t))
                .Select(t => (IDemoSeedPart)Activator.CreateInstance(t)!)
                .OrderBy(p => p.Order).ThenBy(p => p.Name, StringComparer.Ordinal),
        ];

        foreach (DemoTenant demo in Tenants)
        {
            await using DemoSeedContext context = await OpenContextAsync(services, demo, login, cancellationToken);
            foreach (IDemoSeedPart part in parts)
            {
                if (part.ModuleKey is { } moduleKey && !context.HasModule(moduleKey))
                {
                    continue;
                }

                if (await part.IsSeededAsync(context, cancellationToken))
                {
                    log($"  {demo.Slug}: {part.Name} zaten dolu, atlandı.");
                    continue;
                }

                await part.SeedAsync(context, cancellationToken);
                log($"  {demo.Slug}: {part.Name} dolduruldu.");
            }
        }
    }

    private static async Task<DemoSeedContext> OpenContextAsync(
        IServiceProvider services, DemoTenant demo, Func<string, Guid, bool, Task<DemoApi>> login, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var tenant = await db.Tenants.SingleAsync(t => t.Slug == demo.Slug, ct);
        var modules = await scope.ServiceProvider.GetRequiredService<IModuleEntitlements>().GetEnabledAsync(tenant.Id, ct);

        List<DemoUser> members = [];
        foreach (DemoMember member in demo.Members)
        {
            var ids = await (
                from m in db.Memberships
                join u in db.Users on m.UserId equals u.Id
                where m.TenantId == tenant.Id && u.Email == member.Email
                select new { m.UserId, MembershipId = m.Id }).SingleAsync(ct);
            members.Add(new DemoUser(member.Key, member.Email, member.DisplayName, member.JobTitle, ids.UserId, ids.MembershipId));
        }

        DemoSeedContext context = new(tenant, modules, members, services, (email, selectTenant) => login(email, tenant.Id, selectTenant));
        await context.OpenAsync();
        return context;
    }

    /// <summary>Tenant'ın sistem rolünü ("Yönetici": tüm izinler) oluşturur ve tenant'ın tüm üyelerine atar.</summary>
    private static async Task EnsureAdministratorsAsync(IServiceProvider services, Tenant tenant, CancellationToken ct)
    {
        using var scope = services.CreateScope();

        // Roller tenant verisidir; yazmak için o tenant'ın bağlamı gerekir.
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current =
            new TenantContext(tenant.Id, Guid.Empty, Guid.Empty);

        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        var tenantDb = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var platform = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();

        var admin = await roles.EnsureSystemRoleAsync(ct);
        await DefaultCompany.EnsureAsync(tenantDb, tenant.Name, ct);
        var root = await DefaultBusinessUnit.EnsureRootAsync(tenantDb, tenant.Name, ct);
        await tenantDb.SaveChangesAsync(ct);

        var membershipIds = await platform.Memberships.Where(m => m.TenantId == tenant.Id).Select(m => m.Id).ToListAsync(ct);
        foreach (var membershipId in membershipIds)
        {
            await DefaultBusinessUnit.EnsureMemberAsync(tenantDb, membershipId, root, ct);
            var assigned = await roles.GetMembershipRolesAsync(membershipId, ct) ?? [];
            if (assigned.All(r => r.Id != admin.Id))
            {
                await roles.SetMembershipRolesAsync(membershipId, [.. assigned.Select(r => r.Id), admin.Id], ct);
            }
        }

        await tenantDb.SaveChangesAsync(ct);
    }

    private static async Task<Tenant> EnsureTenantAsync(ModulixDbContext db, string name, string slug, CancellationToken ct)
    {
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Slug == slug, ct);
        if (tenant is null)
        {
            tenant = new Tenant(name, slug);
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync(ct);
        }

        return tenant;
    }

    private static async Task<ModulixUser> EnsureUserAsync(UserManager<ModulixUser> users, string email, string displayName)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is not null)
        {
            return user;
        }

        user = new ModulixUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = displayName,
        };

        var result = await users.CreateAsync(user, DemoPassword);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Örnek kullanıcı oluşturulamadı ({email}): {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }

        return user;
    }

    private static async Task EnsureMembershipAsync(ModulixDbContext db, Tenant tenant, ModulixUser user, CancellationToken ct)
    {
        var exists = await db.Memberships.AnyAsync(m => m.TenantId == tenant.Id && m.UserId == user.Id, ct);
        if (!exists)
        {
            db.Memberships.Add(new Membership(tenant.Id, user.Id));
        }
    }
}

/// <summary>Demo firması: açık modüller (bağımlılık sırasıyla) ve üyeler.</summary>
public sealed record DemoTenant(string Name, string Slug, IReadOnlyList<string> Modules, IReadOnlyList<DemoMember> Members);

/// <summary>Demo üyesi: <see cref="Key"/> bölümlerin kullandığı kısa ad; <see cref="JobTitle"/> örnek veride unvan olarak kullanılır.</summary>
public sealed record DemoMember(string Key, string Email, string DisplayName, string JobTitle);
