using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Api.Tenancy;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Organization;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// Gerçek SQL Server'a bağlı API. Bağlantı cümleleri yerelde user-secrets'tan (scripts\db-up.ps1),
/// CI'da ortam değişkenlerinden gelir. Her test kendi tenant ve kullanıcılarını rastgele adlarla oluşturur;
/// testler birbirini ve örnek veriyi etkilemez.
/// </summary>
public sealed class ModulixApiFactory : WebApplicationFactory<Program>
{
    public const string Password = "Test.Password1";
    public const string SignatureWebhookSecret = "test-only-signature-webhook-secret";
    public const string DeliveryWebhookSecret = "test-only-delivery-webhook-secret";

    /// <summary>Dosya içerik deposunun bu fabrikaya özel kökü (ADR-0040).</summary>
    public string BlobRoot { get; } = Path.Combine(Path.GetTempPath(), "modulix-blobs-" + Guid.NewGuid().ToString("N"));

    // Bu fabrikanın oluşturduğu tenant'lar; Dispose yalnızca bunların platform kayıtlarını temizler.
    private readonly System.Collections.Concurrent.ConcurrentBag<Guid> createdTenants = [];

    // Bu fabrikanın sunucusunda oluşturulan faaliyet kataloğu düğümleri (oluşturulma sırasıyla). Katalog platform tablosudur,
    // tenant'a bağlı değildir: temizlenmezse test düğümleri ("Test düğümü", "Geçici faaliyet") her tenant'ın faaliyet seçiminde görünür.
    private readonly System.Collections.Concurrent.ConcurrentQueue<Guid> createdCatalogNodes = [];

    // Dispose sırasında Services artık kullanılamaz (ObjectDisposedException; her test sınıfı "Test Class Cleanup Failure" verip çıkış kodunu 1 yapıyordu):
    // temizlik için gereken bağlantı ayarları tenant oluşturulurken alınır.
    private ModulixDatabaseOptions? cleanupOptions;

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder
            .UseEnvironment("Development")

            // E-posta işleyicisi testlerde çalışmaz; e-posta testleri işleyiciyi kendisi çağırır (EmailTests).
            .UseSetting("Email:WorkerEnabled", "false")

            // Platform hesapları için iki adımlı doğrulama zorunluluğu testlerde kapalıdır; zorunluluğu sınayan testler açar (PlatformRolesTests).
            .UseSetting("Platform:RequireTwoFactor", "false")

            // Olay işleyicisi de çalışmaz; olay testleri işleyiciyi kendisi çağırır (EventTests).
            .UseSetting("Events:WorkerEnabled", "false")
            .UseSetting("Jobs:WorkerEnabled", "false")

            // e-belge işi "bulunamadı" yanıtında belgeyi beklemeden kuyruğa alır (bekleme süresi ayrıca sınanır).
            .UseSetting("Jobs:accounting.e-documents:RequeueAfterSeconds", "0")
            .UseSetting("Automation:WorkerEnabled", "false")
            .UseSetting("Approvals:WorkerEnabled", "false")
            .UseSetting("ReportJobs:WorkerEnabled", "false")
            .UseSetting("CommunicationCleanup:WorkerEnabled", "false")
            .UseSetting("FileCleanup:WorkerEnabled", "false")
            .UseSetting("ImportReportCleanup:WorkerEnabled", "false")

            // Dosya içerikleri testlerde bu fabrikaya özel geçici dizine yazılır (ADR-0040); testler dizini doğrudan inceleyebilir.
            .UseSetting("Storage:LocalRoot", BlobRoot)

            // Oturumsuz kimlik uçlarının IP başına hız sınırı testlerde pratikte kapalıdır; sınırı sınayan test düşürür (HardeningTests).
            .UseSetting("Auth:RateLimitPerMinute", "100000")

            // Oturum açmış isteklerin kişi ve firma başına genel sınırı da testlerde kapalıdır; sınırı sınayan test açar (HardeningTests).
            .UseSetting("RateLimiting:UserPerMinute", "0")
            .UseSetting("RateLimiting:TenantPerMinute", "0")

            // Sözleşme imza simülasyonunun webhook gizli anahtarı (yalnızca testlerde; gerçek ortamda ortam değişkeniyle verilir).
            .UseSetting("ContractSignature:Simulation:WebhookSecret", ModulixApiFactory.SignatureWebhookSecret)

            // Pazarlama teslim olayı webhook'unun (ADR-0060) gizli anahtarı: yalnızca "test" sağlayıcısı için, yalnızca testlerde.
            .UseSetting("Marketing:Delivery:Test:WebhookSecret", ModulixApiFactory.DeliveryWebhookSecret)

            // Yetki önbelleği (ADR-0048) bu fabrikanın ve WithWebHostBuilder ile türetilen bütün sunucuların ortak örneğidir. Testler
            // veriyi çoğu zaman bir sunucunun kapsamından değiştirip başka bir türetilmiş sunucuya istek atar; gerçekte bu iki ayrı sunucu
            // örneğidir ve değişiklik en geç 30 saniyede görünür. Testler aynı süreçteki anında geçersiz kılmayı sınar.
            .ConfigureTestServices(services =>
            {
                services.RemoveAll<AccessCache>();
                services.AddSingleton(sharedAccessCache);
                services.AddSingleton<IStartupFilter>(new CatalogNodeTracking(this));
            });

    private readonly AccessCache sharedAccessCache = new(new MemoryCache(new MemoryCacheOptions()));

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<WebApplicationFactory<Program>>> sharedHosts = new(StringComparer.Ordinal);

    /// <summary>
    /// Bu fabrikadan türetilen, ayarı değiştirilmiş sunucuyu test sınıfı başına BİR KEZ kurar ve sonraki çağrılarda aynısını verir.
    /// Sınıfın her testinde <c>WithWebHostBuilder</c> çağırmak her test için uygulamayı yeniden başlatır; en yavaş test sınıflarının
    /// süresinin çoğu buydu. Sunucu fabrikayla birlikte kapanır, test onu kapatmaz. <paramref name="configure"/> teste özgü durum
    /// yakalamamalıdır (yalnızca ilk çağrıdaki kullanılır); teste özel ayar gereken test kendi <c>WithWebHostBuilder</c>'ını kurar.
    /// </summary>
    public WebApplicationFactory<Program> SharedHost(string key, Action<IWebHostBuilder> configure) =>
        sharedHosts.GetOrAdd(key, _ => new Lazy<WebApplicationFactory<Program>>(() => WithWebHostBuilder(configure))).Value;

    /// <summary>
    /// Testin doğrudan veritabanına yazdığı faaliyet kataloğu düğümünü temizlik listesine ekler. Platform ucundan
    /// (<c>POST /api/platform/sectors/nodes</c>) oluşturulan düğümler kendiliğinden izlenir.
    /// </summary>
    public void TrackCatalogNode(Guid nodeId)
    {
        cleanupOptions ??= Services.GetRequiredService<ModulixDatabaseOptions>();
        createdCatalogNodes.Enqueue(nodeId);
    }

    /// <summary>Çerezleri saklayan, HTTPS üzerinden konuşan istemci (oturum çerezi Secure).</summary>
    public HttpClient CreateBrowserClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    public async Task<Tenant> CreateTenantAsync(string? name = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var tenant = new Tenant(name ?? $"Test {suffix}", $"t-{suffix}");

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();

        cleanupOptions ??= Services.GetRequiredService<ModulixDatabaseOptions>();
        createdTenants.Add(tenant.Id);

        // Gerçek akıştaki gibi (platform yönetimi, ADR-0008) tenant varsayılan şirketiyle açılır: şirket kapsamlı kayıtlar
        // (muhasebe, bordro, lojistik) şirketsiz tenant'ta açılamaz.
        using var tenantScope = OpenScope(tenant.Id);
        var tenantDb = tenantScope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await DefaultCompany.EnsureAsync(tenantDb, tenant.Name, CancellationToken.None);
        await tenantDb.SaveChangesAsync();
        return tenant;
    }

    /// <summary>
    /// Yalnızca bu test çalıştırmasının oluşturduğu tenant'ların platform kayıtlarını (üyelik, modül hakkı, tenant) siler;
    /// böylece firma listesi test tenant'larıyla şişmez. Tenant iş satırları tek veritabanında TenantId ile kalır
    /// (ADR-0020); RLS yüzünden rastgele tenant kimlikleriyle kimseye görünmezler. En iyi çaba: hata olursa test
    /// başarısını etkilemez. Ardından bu fabrikanın oluşturduğu faaliyet kataloğu düğümleri silinir; başka bir kayıt hâlâ
    /// başvuruyorsa (kural paketi, başka tenant'ın seçimi) düğüm silinemez, pasife alınır ki seçim listelerinde görünmesin.
    /// Başlangıç paketinin kurduğu düğümler ürün verisidir, izlenmez ve kalır.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && (!createdTenants.IsEmpty || !createdCatalogNodes.IsEmpty) && cleanupOptions is { } options)
        {
            try
            {
                using var platform = new SqlConnection(options.AppConnectionString);
                platform.Open();
                foreach (var tenant in createdTenants.Distinct())
                {
                    try
                    {
                        // Üyeliğe bağlı tenant satırları (ADR-0020 Dilim 2 yabancı anahtarları) önce, oturum tenant'ı yazılarak
                        // (RLS) silinir; ardından platform kayıtları.
                        using var command = platform.CreateCommand();
                        command.CommandText =
                            "EXEC sys.sp_set_session_context @key = N'TenantId', @value = @t;" +
                            "DELETE FROM [core].[ActivitySelections] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[TeamRoles] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[TeamMembers] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[Teams] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[BusinessUnitRoles] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[BusinessUnitMembers] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[BusinessUnits] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[MembershipRoles] WHERE [TenantId] = @t;" +
                            "DELETE FROM [core].[MembershipCompanies] WHERE [TenantId] = @t;" +
                            "DELETE FROM [platform].[Memberships] WHERE [TenantId] = @t;" +
                            "DELETE FROM [platform].[ModuleEntitlements] WHERE [TenantId] = @t;" +
                            "DELETE FROM [platform].[Tenants] WHERE [Id] = @t;";
                        command.Parameters.AddWithValue("@t", tenant);
                        command.ExecuteNonQuery();
                    }
                    catch (SqlException)
                    {
                    }
                }

                // Alt düğüm üst düğümden önce: oluşturulma sırasının tersi.
                foreach (var node in createdCatalogNodes.Distinct().Reverse())
                {
                    RemoveCatalogNode(platform, node);
                }
            }
            catch (SqlException)
            {
            }
        }

        base.Dispose(disposing);
    }

    private static void RemoveCatalogNode(SqlConnection platform, Guid node)
    {
        try
        {
            using var delete = platform.CreateCommand();
            delete.CommandText =
                "DELETE FROM [platform].[ActivityNodeCapabilities] WHERE [NodeId] = @n;" +
                "DELETE FROM [platform].[ActivityNodes] WHERE [Id] = @n;";
            delete.Parameters.AddWithValue("@n", node);
            delete.ExecuteNonQuery();
        }
        catch (SqlException)
        {
            try
            {
                using var deactivate = platform.CreateCommand();
                deactivate.CommandText = "UPDATE [platform].[ActivityNodes] SET [IsActive] = 0 WHERE [Id] = @n;";
                deactivate.Parameters.AddWithValue("@n", node);
                deactivate.ExecuteNonQuery();
            }
            catch (SqlException)
            {
            }
        }
    }

    /// <summary>Platform ucundan oluşturulan faaliyet düğümlerini (201 + Location) fabrikanın temizlik listesine yazar.</summary>
    private sealed class CatalogNodeTracking(ModulixApiFactory factory) : IStartupFilter
    {
        private const string NodesPath = "/api/platform/sectors/nodes";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, pipeline) =>
            {
                await pipeline(context);
                if (HttpMethods.IsPost(context.Request.Method)
                    && context.Request.Path.Equals(NodesPath, StringComparison.OrdinalIgnoreCase)
                    && context.Response.StatusCode == StatusCodes.Status201Created
                    && Guid.TryParse(context.Response.Headers.Location.ToString().Split('/')[^1], out var id))
                {
                    factory.cleanupOptions ??= context.RequestServices.GetRequiredService<ModulixDatabaseOptions>();
                    factory.createdCatalogNodes.Enqueue(id);
                }
            });
            next(app);
        };
    }

    public async Task<ModulixUser> CreateUserAsync(params Tenant[] memberOf)
    {
        var email = $"u-{Guid.NewGuid():N}@test.modulix";
        var user = new ModulixUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = "Test Kullanıcı" };

        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        var result = await users.CreateAsync(user, Password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));

        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var memberships = memberOf.Select(tenant => (Tenant: tenant, Membership: new Membership(tenant.Id, user.Id))).ToList();
        foreach (var (_, membership) in memberships)
        {
            db.Memberships.Add(membership);
        }

        await db.SaveChangesAsync();

        // Her üyelik bir departmandadır (ADR-0026 K4): gerçek akışlar köke bağlar, test yardımcısı da aynısını yapar.
        foreach (var (tenant, membership) in memberships)
        {
            using var tenantScope = OpenScope(tenant.Id);
            var tenantDb = tenantScope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var root = await DefaultBusinessUnit.EnsureRootAsync(tenantDb, tenant.Name, CancellationToken.None);
            await DefaultBusinessUnit.EnsureMemberAsync(tenantDb, membership.Id, root, CancellationToken.None);
            await tenantDb.SaveChangesAsync();
        }

        return user;
    }

    /// <summary>
    /// İstek benzeri bir kapsam açar. <paramref name="tenantId"/> verilirse o tenant aktif sayılır
    /// (gerçek istekte bunu sunucudaki üyelik doğrulaması yapar); null ise aktif tenant yoktur. İşlemi yapan üyelik
    /// <paramref name="actor"/> ile verilirse yetki kontrolleri onun üzerinden çalışır; verilmezse rastgele (yetkisiz) bir üyeliktir.
    /// </summary>
    public IServiceScope OpenScope(Guid? tenantId, (Guid UserId, Guid MembershipId)? actor = null)
    {
        var scope = Services.CreateScope();
        if (tenantId is { } id)
        {
            scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current =
                new TenantContext(id, actor?.UserId ?? Guid.NewGuid(), actor?.MembershipId ?? Guid.NewGuid());
        }

        return scope;
    }

    public async Task DisableMembershipAsync(Guid userId, Guid tenantId)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var membership = await db.Memberships.SingleAsync(m => m.UserId == userId && m.TenantId == tenantId);
        membership.Disable();
        await db.SaveChangesAsync();
    }

    public async Task CloseTenantAsync(Guid tenantId)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId);
        tenant.Close();
        await db.SaveChangesAsync();
    }

    public async Task SetModuleAsync(Guid tenantId, string moduleKey, bool enabled)
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IModuleEntitlements>()
            .SetEnabledAsync(tenantId, moduleKey, enabled, CancellationToken.None);
    }

    /// <summary>
    /// Modül hakkının bitiş tarihini doğrudan ayarlar (ADR-0028). API geçmiş tarih kabul etmez; ek süre ve salt okunur evreleri
    /// sınamak için tarih sonradan geriye alınır. Tarih verilmezse hak süresiz olur.
    /// </summary>
    public async Task SetEntitlementEndAsync(Guid tenantId, string moduleKey, DateTimeOffset? validUntil)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var changed = await db.Database.ExecuteSqlAsync(
            $"UPDATE platform.ModuleEntitlements SET ValidUntil = {validUntil} WHERE TenantId = {tenantId} AND ModuleKey = {moduleKey}");
        Assert.Equal(1, changed);
    }

    public async Task<Guid> GetMembershipIdAsync(Guid userId, Guid tenantId)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Memberships.Where(m => m.UserId == userId && m.TenantId == tenantId).Select(m => m.Id).SingleAsync();
    }

    /// <summary>
    /// Uygulama kullanıcısıyla ham SQL'den tek değer okur. <paramref name="sessionTenantId"/> verilirse önce oturum
    /// tenant'ı yazılır ve Row-Level Security yalnızca o tenant'ın satırlarını gösterir; verilmezse hiçbir tenant satırı
    /// görünmez (ADR-0002, katman 2).
    /// </summary>
    public async Task<T?> ScalarAsync<T>(Guid? sessionTenantId, string sql, params (string Name, object Value)[] parameters)
    {
        var options = Services.GetRequiredService<ModulixDatabaseOptions>();
        await using var connection = new SqlConnection(options.AppConnectionString);
        await connection.OpenAsync();

        if (sessionTenantId is { } tenantId)
        {
            await using var session = connection.CreateCommand();
            session.CommandText = "EXEC sys.sp_set_session_context @key = N'TenantId', @value = @t;";
            session.Parameters.AddWithValue("@t", tenantId);
            await session.ExecuteNonQueryAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)Convert.ChangeType(result, typeof(T));
    }

    /// <summary>
    /// Tenant'a işletici şirket ekler (ADR-0008). <see cref="CreateTenantAsync"/> tenant'ı varsayılan şirketiyle açar; şirket testleri
    /// ek şirketlerini bu yardımcıyla kurar, <paramref name="isDefault"/> verilirse mevcut varsayılan şirket yeniden adlandırılır.
    /// </summary>
    public async Task<Company> CreateCompanyAsync(Guid tenantId, string? name = null, bool isDefault = false)
    {
        using var scope = OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        name ??= $"Şirket {Guid.NewGuid():N}"[..24];

        // Tenant varsayılan şirketiyle açılır (CreateTenantAsync); test "varsayılan şirket" isterse yenisi eklenmez, o şirket adlandırılır.
        if (isDefault && await db.Companies.SingleOrDefaultAsync(c => c.IsDefault) is { } existing)
        {
            existing.Rename(name);
            await db.SaveChangesAsync();
            return existing;
        }

        var company = new Company(name, isDefault);
        db.Companies.Add(company);
        await db.SaveChangesAsync();
        return company;
    }

    /// <summary>Kullanıcıyı tenant'ın yöneticisi yapar (sistem rolü): ADR-0008'e göre bütün şirketlere erişir.</summary>
    public async Task MakeAdministratorAsync(Guid tenantId, params ModulixUser[] users)
    {
        using var scope = OpenScope(tenantId);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
        foreach (var user in users)
        {
            var membershipId = await GetMembershipIdAsync(user.Id, tenantId);
            Assert.True(await roles.SetMembershipRolesAsync(membershipId, [system.Id], CancellationToken.None));
        }
    }

    /// <summary>Üyeliğe bir işletici şirket görevi verir (ADR-0008); geçici vekâlet için tarih, varsayılan şube verilebilir.</summary>
    public async Task AssignCompanyAsync(
        Guid tenantId, Guid membershipId, Guid companyId, DateTimeOffset? validFrom = null, DateTimeOffset? validUntil = null, Guid? branchId = null)
    {
        using var scope = OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        db.MembershipCompanies.Add(new MembershipCompany(membershipId, companyId, validFrom, validUntil, branchId));
        await db.SaveChangesAsync();
    }

    /// <summary>Şirkete bir şube ekler (ADR-0008).</summary>
    public async Task<Branch> CreateBranchAsync(Guid tenantId, Guid companyId, string? name = null)
    {
        using var scope = OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var branch = new Branch(companyId, name ?? $"Şube {Guid.NewGuid():N}"[..24]);
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch;
    }

    /// <summary>Tenant'ta rol oluşturur ve verilen kullanıcılara (üyelikleri üzerinden) atar.</summary>
    public Task<RoleSummary> CreateRoleAsync(Guid tenantId, IReadOnlyCollection<string> permissions, params ModulixUser[] assignTo) =>
        CreateRoleAsync(tenantId, permissions, RecordScope.All, assignTo);

    /// <summary>Kayıt kapsamlı rol (Y8); verilen kullanıcıların rolleri bu rolle değiştirilir.</summary>
    public async Task<RoleSummary> CreateRoleAsync(
        Guid tenantId, IReadOnlyCollection<string> permissions, RecordScope recordScope, params ModulixUser[] assignTo)
    {
        using var scope = OpenScope(tenantId);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        var role = await roles.CreateAsync($"Rol {Guid.NewGuid():N}"[..20], permissions, CancellationToken.None, scope: recordScope);

        foreach (var user in assignTo)
        {
            var membershipId = await GetMembershipIdAsync(user.Id, tenantId);
            Assert.True(await roles.SetMembershipRolesAsync(membershipId, [role.Id], CancellationToken.None));
        }

        return role;
    }
}
