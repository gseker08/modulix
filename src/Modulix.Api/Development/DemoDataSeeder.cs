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
/// (<see cref="DemoSeedHost"/>). Acme ve Beta'da bütün modüller açıktır; Beta üyeleri Acme üyelerinin yerine geçer (<see cref="DemoMember.ActsAs"/>), sınırlı rolli üyeler (üç Beta, iki Boyss üyesi) yönetici değildir.
/// Boyss Petrokimya kimyasal hammadde ithalatçısı/dağıtıcısıdır (<see cref="DemoProfiles.Petrochemical"/>): kendi sektörüne göre yazılmış
/// bölümlerle dolar; bir bölüm hangi profillerde çalışacağını <see cref="IDemoSeedPart.AppliesTo"/> ile söyler.
/// </summary>
public static class DemoDataSeeder
{
    /// <summary>Yalnızca yerel geliştirme şifresi; gerçek ortamda bu kullanıcılar oluşturulmaz.</summary>
    public const string DemoPassword = "Modulix.Demo1";

    public const string PlatformEmail = "platform@modulix.demo";

    /// <summary>Demo firmaları ve üyeleri. Her firmanın ilk üyesi yöneticidir; içerik bölümleri varsayılan olarak onun oturumuyla yazar.</summary>
    public static readonly IReadOnlyList<DemoTenant> Tenants =
    [
        new("Acme Lojistik", "acme", "acmelojistik",
            ["crm", "logistics", "contracts", "orders", "support", "marketing", "warehouse", "customs", "fleet", "hr", "accounting"],
            [
                new("ayse", "ayse@acme.demo", "Ayşe Yılmaz", "Genel Müdür"),
                new("deniz", "deniz@ortak.demo", "Deniz Demir", "Mali İşler Müdürü"),
                new("can", "can@acme.demo", "Can Öztürk", "Satış Temsilcisi"),
                new("elif", "elif@acme.demo", "Elif Şahin", "Müşteri Destek Uzmanı"),
                new("burak", "burak@acme.demo", "Burak Çelik", "Operasyon ve Depo Sorumlusu"),
                new("zeynep", "zeynep@acme.demo", "Zeynep Arslan", "İnsan Kaynakları Uzmanı"),
            ]),
        new("Beta Taşımacılık", "beta", "betatasimacilik",
            ["crm", "logistics", "contracts", "orders", "support", "marketing", "warehouse", "customs", "fleet", "hr", "accounting"],
            [
                new("mehmet", "mehmet@beta.demo", "Mehmet Kaya", "Firma Sahibi", "ayse"),
                new("deniz", "deniz@ortak.demo", "Deniz Demir", "Mali İşler Danışmanı", "deniz"),
                new("hakan", "hakan@beta.demo", "Hakan Aksoy", "Sevkiyat Planlama Sorumlusu", "burak"),
                new("selinb", "selin@beta.demo", "Selin Aydın", "Satış ve Müşteri İlişkileri Sorumlusu", "can"),
                new("gizemk", "gizem@beta.demo", "Gizem Koç", "Müşteri Hizmetleri Uzmanı", "elif"),
                new("tugba", "tugba@beta.demo", "Tuğba Erdem", "İK ve Bordro Uzmanı", "zeynep"),

                // Sınırlı rolli üyeler (Yönetici rolü verilmez; rolleri LimitedRolesDemoPart kurar). İçerik bölümlerinde yer almazlar.
                new("murat", "murat@beta.demo", "Murat Yıldız", "Sürücü", null, Limited: true),
                new("esra", "esra@beta.demo", "Esra Polat", "Muhasebe Uzmanı", null, Limited: true),
                new("okan", "okan@beta.demo", "Okan Güneş", "Depo Görevlisi", null, Limited: true),
            ]),

        // Kimyasal hammadde ve katkı ithalatı/dağıtımı. Şirket adı ve ürün grupları firmanın genel web sitesinden alınmıştır;
        // üyeler, müşteriler, fiyatlar ve bütün kayıtlar uydurmadır. Yalnızca içeriği bu profile göre yazılmış modüller açıktır.
        new("Boyss Petrokimya", "boyss", "boysspetrokimya",
            ["crm", "orders", "accounting", "marketing"],
            [
                new("kerem", "kerem@boyss.demo", "Kerem Aydoğan", "Genel Müdür", "ayse"),
                new("nilay", "nilay@boyss.demo", "Nilay Sönmez", "Finans ve Muhasebe Müdürü", "deniz"),
                new("baris", "baris@boyss.demo", "Barış Uçar", "Satış Müdürü (Polimerler ve Kauçuk)", "can"),
                new("irem", "irem@boyss.demo", "İrem Toprak", "Müşteri Hizmetleri ve Sipariş Uzmanı", "elif"),
                new("volkan", "volkan@boyss.demo", "Volkan Erdem", "Tedarik Zinciri ve Lojistik Sorumlusu", "burak"),
                new("ozge", "ozge@boyss.demo", "Özge Demirel", "Satış Temsilcisi (Katkılar ve Özel Kimyasallar)"),

                // Sınırlı rolli üyeler (Yönetici rolü verilmez; rolü ve pozisyonları BoyssHierarchyDemoPart kurar): pozisyon
                // hiyerarşisinin etkisi bütün kayıtları görmeyen bu iki üyede görülür. İçerik bölümlerinde yer almazlar.
                new("tolga", "tolga@boyss.demo", "Tolga Şimşek", "Bölge Satış Şefi", null, Limited: true),
                new("ece", "ece@boyss.demo", "Ece Karaca", "Saha Satış Temsilcisi", null, Limited: true),
            ],
            DemoProfiles.Petrochemical),

        // Bütün modülleri açık dördüncü lojistik firması: içerik bölümlerinin verisine ek olarak her firma tablosu en az
        // DemoVolume.Target satıra tamamlanır (VolumeDemoPart). Üyeler ve bütün kayıtlar uydurmadır.
        new("Şeker Lojistik", "seker", "sekerlojistik",
            ["crm", "logistics", "contracts", "orders", "support", "marketing", "warehouse", "customs", "fleet", "hr", "accounting"],
            [
                new("nazan", "nazan@seker.demo", "Nazan Korkmaz", "Genel Müdür", "ayse"),
                new("ferhat", "ferhat@seker.demo", "Ferhat Tunç", "Mali İşler Müdürü", "deniz"),
                new("pinar", "pinar@seker.demo", "Pınar Aktaş", "Satış Müdürü", "can"),
                new("sibel", "sibel@seker.demo", "Sibel Yavuz", "Müşteri Hizmetleri Uzmanı", "elif"),
                new("ridvan", "ridvan@seker.demo", "Rıdvan Bulut", "Operasyon ve Depo Müdürü", "burak"),
                new("derya", "derya@seker.demo", "Derya Özkan", "İK ve Bordro Uzmanı", "zeynep"),
                .. SekerStaff(),
            ]),
    ];

    /// <summary>
    /// Şeker Lojistik'in üye tablosunu hacim hedefine tamamlayan kadro: içerik bölümlerinde yer almazlar (<see cref="DemoMember.Limited"/>),
    /// rollerini ve ekiplerini hacim bölümü dağıtır. Adlar uydurmadır; e-posta sırayla numaralanır.
    /// </summary>
    private static IEnumerable<DemoMember> SekerStaff()
    {
        string[] firstNames = ["Ahmet", "Bahar", "Cemal", "Dilek", "Erdem", "Figen", "Gökhan", "Hande", "İsmail", "Jale", "Kaan"];
        string[] lastNames = ["Akın", "Bozkurt", "Ceylan", "Duman"];
        string[] titles = ["Sürücü", "Depo Görevlisi", "Sevkiyat Planlama Uzmanı", "Satış Temsilcisi", "Müşteri Temsilcisi", "Muhasebe Uzmanı", "Filo Bakım Teknisyeni", "Gümrük Operasyon Uzmanı"];
        for (int i = 0; i < Demo.Volume.VolumeDemoPart.Target - 6; i++)
        {
            yield return new DemoMember(
                $"kadro{i + 1:00}", $"kadro{i + 1:00}@seker.demo", $"{firstNames[i % firstNames.Length]} {lastNames[i % lastNames.Length]}", titles[i % titles.Length],
                null, Limited: true);
        }
    }

    /// <summary>Temel: tenant'lar, kullanıcılar, üyelikler, modül hakları ve yönetici rolü. API gerektirmez.</summary>
    public static async Task SeedAsync(IServiceProvider services, IReadOnlySet<string>? only = null, CancellationToken cancellationToken = default)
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

        foreach (DemoTenant demo in Selected(only))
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

            await EnsureAdministratorsAsync(services, tenant, demo.Members.Where(m => m.Limited).Select(m => m.Email).ToHashSet(), cancellationToken);
        }
    }

    /// <summary>
    /// İçerik: her demo firması için bölümleri sırayla çalıştırır. <paramref name="login"/> verilen e-postayla oturum açmış
    /// API istemcisi döner (tenant kimliği, tenant seçilsin mi). Dolu bölüm atlanır. <paramref name="only"/> verilirse yalnızca
    /// o slug'lı firmalar yazılır (<c>seed --Seed:Tenants=boyss</c>).
    /// </summary>
    public static async Task SeedContentAsync(
        IServiceProvider services, Func<string, Guid, bool, Task<DemoApi>> login, Action<string> log, IReadOnlySet<string>? only = null,
        CancellationToken cancellationToken = default)
    {
        foreach (DemoTenant demo in Selected(only))
        {
            // Bölümler firma başına yeniden oluşturulur: bazıları çalışırken kayıt kimliklerini kendi alanlarında tutar.
            IDemoSeedPart[] parts =
            [
                .. typeof(DemoDataSeeder).Assembly.GetTypes()
                    .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IDemoSeedPart).IsAssignableFrom(t))
                    .Select(t => (IDemoSeedPart)Activator.CreateInstance(t)!)
                    .OrderBy(p => p.Order).ThenBy(p => p.Name, StringComparer.Ordinal),
            ];

            await using DemoSeedContext context = await OpenContextAsync(services, demo, login, cancellationToken);
            foreach (IDemoSeedPart part in parts)
            {
                if (!part.AppliesTo(context) || (part.ModuleKey is { } moduleKey && !context.HasModule(moduleKey)))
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

    /// <summary>Yazılacak demo firmaları: süzgeç boşsa hepsi; bilinmeyen slug hata verir (yazım yanlışı sessizce boş geçmesin).</summary>
    private static IReadOnlyList<DemoTenant> Selected(IReadOnlySet<string>? only)
    {
        if (only is null || only.Count == 0)
        {
            return Tenants;
        }

        string[] unknown = [.. only.Where(slug => Tenants.All(t => t.Slug != slug))];
        return unknown.Length > 0
            ? throw new InvalidOperationException($"Örnek veri: bilinmeyen demo firması: {string.Join(", ", unknown)}. Geçerli: {string.Join(", ", Tenants.Select(t => t.Slug))}.")
            : [.. Tenants.Where(t => only.Contains(t.Slug))];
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
            members.Add(new DemoUser(member.Key, member.Email, member.DisplayName, member.JobTitle, ids.UserId, ids.MembershipId, member.ActsAs, member.Limited));
        }

        DemoSeedContext context = new(tenant, demo, modules, members, services, (email, selectTenant) => login(email, tenant.Id, selectTenant));
        await context.OpenAsync();
        return context;
    }

    /// <summary>Tenant'ın sistem rolünü ("Yönetici": tüm izinler) oluşturur ve tenant'ın tüm üyelerine atar.</summary>
    private static async Task EnsureAdministratorsAsync(IServiceProvider services, Tenant tenant, IReadOnlySet<string> limitedEmails, CancellationToken ct)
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

        var members = await (
            from m in platform.Memberships
            join u in platform.Users on m.UserId equals u.Id
            where m.TenantId == tenant.Id
            select new { m.Id, u.Email }).ToListAsync(ct);
        foreach (var member in members)
        {
            Guid membershipId = member.Id;
            await DefaultBusinessUnit.EnsureMemberAsync(tenantDb, membershipId, root, ct);
            if (member.Email is not null && limitedEmails.Contains(member.Email))
            {
                continue;
            }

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

    /// <summary>
    /// Var olan demo hesabını seed'in oturum açabileceği duruma getirir: iki adımlı doğrulama (giriş 202 döner, oturum açılmaz ve sonraki
    /// istekler 401 olur), kilitlenme ve değişmiş şifre seed'i durdurur. Yalnızca geliştirme ortamındaki demo hesapları için çalışır.
    /// </summary>
    private static async Task RestoreDemoStateAsync(UserManager<ModulixUser> users, ModulixUser user)
    {
        // Yalnızca demo alan adlı (.demo) hesaplara dokunulur; aynı veritabanındaki başka hesap etkilenmez.
        if (user.Email is null || !user.Email.EndsWith(".demo", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!await users.CheckPasswordAsync(user, DemoPassword))
        {
            string token = await users.GeneratePasswordResetTokenAsync(user);
            Require(await users.ResetPasswordAsync(user, token, DemoPassword), user, "şifresi sıfırlanamadı");
        }

        if (user.TwoFactorEnabled)
        {
            Require(await users.SetTwoFactorEnabledAsync(user, false), user, "iki adımlı doğrulaması kapatılamadı");
        }

        if (await users.IsLockedOutAsync(user))
        {
            Require(await users.SetLockoutEndDateAsync(user, null), user, "kilidi kaldırılamadı");
        }

        Require(await users.ResetAccessFailedCountAsync(user), user, "hatalı giriş sayacı sıfırlanamadı");
    }

    private static void Require(IdentityResult result, ModulixUser user, string what)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Örnek kullanıcı ({user.Email}) {what}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
    }

    private static async Task<ModulixUser> EnsureUserAsync(UserManager<ModulixUser> users, string email, string displayName)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is not null)
        {
            await RestoreDemoStateAsync(users, user);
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

/// <summary>
/// Demo firması: açık modüller (bağımlılık sırasıyla) ve üyeler. <see cref="Domain"/> uydurma web/e-posta alan adının gövdesidir
/// (<c>https://www.{Domain}.example</c>, <c>info@{Domain}.demo</c>); <see cref="Profile"/> hangi içerik bölümlerinin çalışacağını belirler.
/// </summary>
public sealed record DemoTenant(
    string Name, string Slug, string Domain, IReadOnlyList<string> Modules, IReadOnlyList<DemoMember> Members, string Profile = DemoProfiles.Logistics);

/// <summary>Demo firmasının sektör profili: içerik bölümleri verisini buna göre seçer.</summary>
public static class DemoProfiles
{
    /// <summary>Lojistik ve antrepo (Acme, Beta): bölümlerin özgün verisi.</summary>
    public const string Logistics = "lojistik";

    /// <summary>Kimyasal hammadde ithalatı ve dağıtımı (Boyss Petrokimya).</summary>
    public const string Petrochemical = "petrokimya";
}

/// <summary>
/// Demo üyesi: <see cref="Key"/> bölümlerin kullandığı kısa ad; <see cref="JobTitle"/> örnek veride unvan olarak kullanılır.
/// <see cref="ActsAs"/> bölümlerin Acme üyesi anahtarıyla yazdığı yerde bu üyenin kullanılmasını sağlar (ör. Beta'da "selin" → "can").
/// <see cref="Limited"/> üye yönetici değildir ve içerik bölümlerinde kullanılmaz.
/// </summary>
public sealed record DemoMember(string Key, string Email, string DisplayName, string JobTitle, string? ActsAs = null, bool Limited = false);
