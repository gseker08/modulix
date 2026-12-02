using Modulix.Core.Platform;

namespace Modulix.Api.Development.Demo;

/// <summary>Demo kullanıcısı: <see cref="Key"/> bölümlerin kullandığı kısa ad (ör. "ayse").</summary>
public sealed record DemoUser(string Key, string Email, string DisplayName, string JobTitle, Guid UserId, Guid MembershipId);

/// <summary>
/// Bir tenant'ın örnek verisini yazan bölümlerin ortak bağlamı: tenant, açık modüller, demo kullanıcıları ve onların
/// oturumlarıyla API istemcileri. Bölümler birbirinin kaydına kimlikle değil, <see cref="DemoApi.RequireRecordAsync"/>
/// ile adından ulaşır (yeniden çalıştırmada önceki bölüm atlanmış olabilir).
/// </summary>
public sealed class DemoSeedContext(
    Tenant tenant,
    IReadOnlySet<string> modules,
    IReadOnlyList<DemoUser> users,
    IServiceProvider services,
    Func<string, bool, Task<DemoApi>> login) : IAsyncDisposable
{
    private readonly Dictionary<string, DemoApi> clients = new(StringComparer.Ordinal);

    public Tenant Tenant => tenant;

    /// <summary>Tenant için açık modül anahtarları ("crm", "logistics" …).</summary>
    public IReadOnlySet<string> Modules => modules;

    /// <summary>Tenant'ın demo üyeleri; ilki firmanın yöneticisidir (<see cref="Api"/> onun oturumudur).</summary>
    public IReadOnlyList<DemoUser> Users => users;

    /// <summary>Uygulamanın servis sağlayıcısı: API'de karşılığı olmayan nadir işler (ör. işi <c>ModuleJobRunner</c> ile koşturmak) için.</summary>
    public IServiceProvider Services => services;

    /// <summary>Firma yöneticisinin (ilk demo üyesi) oturumu; bölümlerin varsayılan istemcisi.</summary>
    public DemoApi Api { get; private set; } = null!;

    /// <summary>Platform yöneticisinin oturumu (<c>/api/platform</c> uçları); yalnızca istenirse açılır.</summary>
    public Task<DemoApi> PlatformAsync() => ClientAsync(DemoDataSeeder.PlatformEmail, selectTenant: false);

    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;

    public DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    public bool HasModule(string moduleKey) => modules.Contains(moduleKey);

    public DemoUser User(string key) =>
        users.FirstOrDefault(u => u.Key == key) ?? throw new DemoSeedException($"Örnek veri: '{key}' kullanıcısı {tenant.Slug} firmasının üyesi değil.");

    /// <summary>Verilen üye varsa onu, yoksa firmanın yöneticisini döner (bölüm her iki demo firmasında çalışabilsin diye).</summary>
    public DemoUser UserOrAdmin(string key) => users.FirstOrDefault(u => u.Key == key) ?? users[0];

    /// <summary>Verilen demo üyesinin oturumuyla istemci (kayıt sahibi, onaylayan, talep açan farklı kişiler olsun diye).</summary>
    public Task<DemoApi> AsAsync(string userKey) => ClientAsync(User(userKey).Email, selectTenant: true);

    public async Task OpenAsync() => Api = await AsAsync(users[0].Key);

    public ValueTask DisposeAsync()
    {
        foreach (DemoApi client in clients.Values)
        {
            client.Dispose();
        }

        clients.Clear();
        return ValueTask.CompletedTask;
    }

    private async Task<DemoApi> ClientAsync(string email, bool selectTenant)
    {
        if (!clients.TryGetValue(email, out DemoApi? client))
        {
            client = await login(email, selectTenant);
            clients[email] = client;
        }

        return client;
    }
}

/// <summary>
/// Örnek verinin bir bölümü (bir modül ya da ortak alan). Bölümler <see cref="Order"/> sırasıyla, modülü tenant için açıksa
/// çalışır; <see cref="IsSeededAsync"/> true dönerse atlanır (seed tekrar çalıştırılabilir). Uygulamalar yansımayla bulunur.
/// </summary>
public interface IDemoSeedPart
{
    /// <summary>Konsola yazılan ad (ör. "CRM").</summary>
    string Name { get; }

    /// <summary>Bölümün modül anahtarı; null ise her tenant'ta çalışır (ortak/core verisi).</summary>
    string? ModuleKey { get; }

    /// <summary>Çalışma sırası: ana veri 10, CRM 20, ona dayanan modüller 30+, en son core 90.</summary>
    int Order { get; }

    Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken);

    Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken);
}
