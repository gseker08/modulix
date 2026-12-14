using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Modulix.Api.Development.Demo;

namespace Modulix.Api.Development;

/// <summary>
/// "seed" komutunun barındırıcısı. İçerik gerçek API uçlarından yazıldığı için uygulama süreç içinde, yalnızca bu makineden
/// erişilen geçici bir HTTPS adresinde (rastgele port, o çalıştırmaya özel sertifika) ayağa kalkar; demo kullanıcıları oturum
/// açar, bölümler çalışır ve süreç kapanır. Arka plan işleyicileri ve hız sınırları bu çalıştırmada kapalıdır.
/// </summary>
public static class DemoSeedHost
{
    public const string CommandName = "seed";

    public static bool Matches(string[] args) => args.Contains(CommandName, StringComparer.OrdinalIgnoreCase);

    /// <summary>Uygulama kurulmadan önce: yalnızca Development'ta izin verir, işleyicileri kapatır ve geçici HTTPS adresini dinler.</summary>
    public static X509Certificate2 Configure(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException("Örnek veri yalnızca Development ortamında oluşturulabilir.");
        }

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            // Örnek veri yazılırken arka plan işleri araya girmesin; bekleyen e-posta ve olaylar uygulama açılınca işlenir.
            ["Email:WorkerEnabled"] = "false",
            ["Events:WorkerEnabled"] = "false",
            ["Jobs:WorkerEnabled"] = "false",
            ["Automation:WorkerEnabled"] = "false",
            ["Approvals:WorkerEnabled"] = "false",
            ["ReportJobs:WorkerEnabled"] = "false",
            ["CommunicationCleanup:WorkerEnabled"] = "false",
            ["FileCleanup:WorkerEnabled"] = "false",
            ["ImportReportCleanup:WorkerEnabled"] = "false",

            // Tek süreçten art arda yüzlerce istek gelir; hız sınırları bu çalıştırmada anlamsızdır.
            ["Auth:RateLimitPerMinute"] = "100000",
            ["RateLimiting:UserPerMinute"] = "0",
            ["RateLimiting:TenantPerMinute"] = "0",

            // Demo platform yöneticisinin iki adımlı doğrulaması yoktur; platform uçlarına (plan, faturalama) bu çalıştırmada erişebilsin.
            ["Platform:RequireTwoFactor"] = "false",
        });

        // E-postalardaki bağlantılar (anket, abonelikten çıkma, teklif paylaşımı) uygulamanın genel adresiyle kurulur; ayarlı değilse
        // geliştirme profilindeki yerel adres kullanılır ki bağlantılar uygulama açıkken çalışsın.
        if (string.IsNullOrWhiteSpace(builder.Configuration["App:PublicUrl"]))
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["App:PublicUrl"] = "https://localhost:7026" });
        }

        X509Certificate2 certificate = CreateCertificate();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        return certificate;
    }

    /// <summary>Uç noktalar eşlendikten sonra: temeli yazar, uygulamayı başlatır, içerik bölümlerini çalıştırır ve durdurur.</summary>
    public static async Task RunAsync(WebApplication app, X509Certificate2 certificate)
    {
        // İsteğe bağlı süzgeç: "seed --Seed:Tenants=boyss" yalnızca o firmayı (virgülle birden çok) yazar.
        HashSet<string> only =
        [
            .. (app.Configuration["Seed:Tenants"] ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        ];
        await DemoDataSeeder.SeedAsync(app.Services, only);

        await app.StartAsync();
        try
        {
            string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            Uri baseAddress = new(address);

            async Task<DemoApi> LoginAsync(string email, Guid tenantId, bool selectTenant)
            {
                HttpClientHandler handler = new()
                {
                    UseCookies = true,
                    CookieContainer = new CookieContainer(),
                    AllowAutoRedirect = false,

                    // Yalnızca bu çalıştırmanın ürettiği sertifikaya güvenilir.
                    ServerCertificateCustomValidationCallback = (_, presented, _, _) => presented?.Thumbprint == certificate.Thumbprint,
                };
                DemoApi api = new(new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromMinutes(5) }, email);
                await api.LoginAsync(DemoDataSeeder.DemoPassword, tenantId, selectTenant, CancellationToken.None);
                return api;
            }

            Console.WriteLine("Örnek veri yazılıyor...");
            await DemoDataSeeder.SeedContentAsync(app.Services, LoginAsync, Console.WriteLine, only);
        }
        finally
        {
            await app.StopAsync();
        }

        string users = string.Join(", ", DemoDataSeeder.Tenants.Where(t => only.Count == 0 || only.Contains(t.Slug)).SelectMany(t => t.Members).Select(m => m.Email).Distinct());
        Console.WriteLine($"Örnek veri hazır. Kullanıcılar: {users}; platform yöneticisi {DemoDataSeeder.PlatformEmail} (şifre: {DemoDataSeeder.DemoPassword})");
    }

    private static X509Certificate2 CreateCertificate()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));

        // Windows'ta Kestrel geçici anahtarlı sertifikayı kullanamaz; PFX üzerinden yeniden yüklenir.
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }
}
