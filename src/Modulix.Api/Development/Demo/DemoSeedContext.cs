using Modulix.Core.Platform;

namespace Modulix.Api.Development.Demo;

/// <summary>Demo kullanıcısı: <see cref="Key"/> bölümlerin kullandığı kısa ad (ör. "ayse").</summary>
public sealed record DemoUser(
    string Key, string Email, string DisplayName, string JobTitle, Guid UserId, Guid MembershipId, string? ActsAs = null, bool Limited = false)
{
    /// <summary>Üye bu anahtarla anılıyor mu? Kendi anahtarı ya da yerine geçtiği Acme anahtarı eşleşir.</summary>
    public bool Is(string key) => Key == key || ActsAs == key;
}

/// <summary>
/// Bir tenant'ın örnek verisini yazan bölümlerin ortak bağlamı: tenant, açık modüller, demo kullanıcıları ve onların
/// oturumlarıyla API istemcileri. Bölümler birbirinin kaydına kimlikle değil, <see cref="DemoApi.RequireRecordAsync"/>
/// ile adından ulaşır (yeniden çalıştırmada önceki bölüm atlanmış olabilir).
/// </summary>
public sealed class DemoSeedContext(
    Tenant tenant,
    DemoTenant demo,
    IReadOnlySet<string> modules,
    IReadOnlyList<DemoUser> allUsers,
    IServiceProvider services,
    Func<string, bool, Task<DemoApi>> login) : IAsyncDisposable
{
    private readonly Dictionary<string, DemoApi> clients = new(StringComparer.Ordinal);

    // İçerik bölümlerinin kullandığı üyeler; sınırlı rolli üyeler (yalnızca rollerini kuran bölümlerde kullanılır) dışarıda tutulur.
    private readonly IReadOnlyList<DemoUser> users = [.. allUsers.Where(u => !u.Limited)];

    public Tenant Tenant => tenant;

    /// <summary>Firmanın sektör profili (<see cref="DemoProfiles"/>); bölümler verisini buna göre seçer.</summary>
    public string Profile => demo.Profile;

    /// <summary>Firmanın uydurma alan adı gövdesi (ör. "acmelojistik").</summary>
    public string Domain => demo.Domain;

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

    /// <summary>Sınırlı rolli üyeler dahil bütün demo üyeleri.</summary>
    public IReadOnlyList<DemoUser> AllUsers => allUsers;

    /// <summary>Anahtarla (ya da yerine geçtiği Acme anahtarıyla) üye; yoksa null.</summary>
    public DemoUser? FindUser(string key) => users.FirstOrDefault(u => u.Key == key) ?? users.FirstOrDefault(u => u.ActsAs == key);

    public DemoUser User(string key) =>
        FindUser(key) ?? throw new DemoSeedException($"Örnek veri: '{key}' kullanıcısı {tenant.Slug} firmasının üyesi değil.");

    /// <summary>Verilen üye varsa onu, yoksa firmanın yöneticisini döner (bölüm her iki demo firmasında çalışabilsin diye).</summary>
    public DemoUser UserOrAdmin(string key) => FindUser(key) ?? users[0];

    /// <summary>Verilen demo üyesinin oturumuyla istemci (kayıt sahibi, onaylayan, talep açan farklı kişiler olsun diye).</summary>
    public Task<DemoApi> AsAsync(string userKey) => ClientAsync(User(userKey).Email, selectTenant: true);

    /// <summary>Sınırlı rolli üyeler dahil herhangi bir demo üyesinin oturumu (rolü kuran bölüm kendi kayıtlarını onunla yazar).</summary>
    public Task<DemoApi> AsMemberAsync(string userKey) =>
        ClientAsync((allUsers.FirstOrDefault(u => u.Key == userKey)
            ?? throw new DemoSeedException($"Örnek veri: '{userKey}' kullanıcısı {tenant.Slug} firmasının üyesi değil.")).Email, selectTenant: true);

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

    /// <summary>
    /// Bölümlerin Acme için yazılmış metnini bu tenant'a uyarlar (Acme'de aynen döner): firma adı, web/e-posta alan adları ve
    /// Acme üyelerinin adı/e-postası yerine geçen üyeninkiyle değişir. İstek gövdesine <see cref="DemoApi.Text"/> ile uygulanır.
    /// </summary>
    public string Localize(string value)
    {
        if (tenant.Slug == "acme" || string.IsNullOrEmpty(value))
        {
            return value;
        }

        foreach (DemoMember acme in DemoDataSeeder.Tenants.First(t => t.Slug == "acme").Members)
        {
            if (users.FirstOrDefault(u => u.ActsAs == acme.Key) is { } actor && actor.Email != acme.Email)
            {
                value = value.Replace(acme.Email, actor.Email, StringComparison.Ordinal)
                    .Replace(acme.DisplayName, actor.DisplayName, StringComparison.Ordinal);
            }
        }

        return value
            .Replace("acmelojistik.example", $"{demo.Domain}.example", StringComparison.Ordinal)
            .Replace("acmelojistik.demo", $"{demo.Domain}.demo", StringComparison.Ordinal)
            .Replace("@acme.demo", $"@{tenant.Slug}.demo", StringComparison.Ordinal)
            .Replace("Acme Lojistik", tenant.Name, StringComparison.Ordinal)
            .Replace("Acme Pack", $"{tenant.Name.Split(' ')[0]} Pack", StringComparison.Ordinal);
    }

    private async Task<DemoApi> ClientAsync(string email, bool selectTenant)
    {
        if (!clients.TryGetValue(email, out DemoApi? client))
        {
            client = await login(email, selectTenant);
            client.Text = Localize;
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

    /// <summary>
    /// Bölüm bu firmada çalışır mı? Varsayılan: yalnızca lojistik profilinde (bölümlerin özgün verisi Acme/Beta içindir).
    /// Verisini profile göre seçen ya da sektörden bağımsız olan bölüm bunu genişletir.
    /// </summary>
    bool AppliesTo(DemoSeedContext context) => context.Profile == DemoProfiles.Logistics;

    Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken);

    Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken);
}
