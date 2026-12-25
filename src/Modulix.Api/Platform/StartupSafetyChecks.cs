using System.Data.Common;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Development;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Platform;

/// <summary>
/// Web sunucusu açılışında yanlış yapılandırmayı görünür kılan denetimler ve HSTS ayarı. Denetimler yalnızca günlüğe yazar,
/// açılışı engellemez.
/// </summary>
public static class StartupSafetyChecks
{
    public const int DefaultHstsMaxAgeDays = 365;

    /// <summary>Demo seed'in oluşturduğu giriş hesapları (platform yöneticisi ve demo firmalarının üyeleri).</summary>
    public static IReadOnlyList<string> DemoEmails { get; } =
    [
        .. DemoDataSeeder.Tenants.SelectMany(t => t.Members).Select(m => m.Email)
            .Append(DemoDataSeeder.PlatformEmail)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>Açılış denetimlerinin tamamı.</summary>
    public static async Task RunAsync(WebApplication app)
    {
        bool isDevelopment = app.Environment.IsDevelopment();
        WarnIfAllowedHostsUnrestricted(isDevelopment, app.Configuration["AllowedHosts"], app.Logger);

        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await WarnIfDemoAccountsAsync(db, isDevelopment, app.Logger, DemoEmails);
    }

    /// <summary>
    /// Development dışında, herkesçe bilinen şifreyle oluşturulmuş demo hesaplarından giriş yapabilen (kilitli olmayan) varsa
    /// hata düzeyinde tek uyarı yazar. E-posta ve şifre günlüğe yazılmaz. Kullanıcı tablosu platform düzeyindedir (RLS dışı).
    /// </summary>
    public static async Task WarnIfDemoAccountsAsync(
        ModulixDbContext db, bool isDevelopment, ILogger logger, IReadOnlyList<string> demoEmails,
        CancellationToken cancellationToken = default)
    {
        if (isDevelopment)
        {
            return;
        }

        List<string> normalized = [.. demoEmails.Select(e => e.ToUpperInvariant())];
        // Hatalı giriş kilidi kendiliğinden kalkar; yalnızca uzun süreli (yönetici eliyle) kilitlenmiş hesap sayılmaz.
        DateTimeOffset lockedUntil = DateTimeOffset.UtcNow.AddDays(30);
        try
        {
            List<bool> accounts = await db.Users.AsNoTracking()
                .Where(u => normalized.Contains(u.NormalizedEmail!) && u.PasswordHash != null
                    && (u.LockoutEnd == null || u.LockoutEnd <= lockedUntil))
                .Select(u => u.IsPlatformAdministrator)
                .ToListAsync(cancellationToken);
            if (accounts.Count > 0)
            {
                logger.LogError(
                    "Veritabanında giriş yapabilen {Count} demo hesabı var (platform yöneticisi: {PlatformAdministrator}). " +
                    "Demo şifresi herkesçe bilinir; bu hesapları kilitleyin ya da silin.",
                    accounts.Count, accounts.Contains(true) ? "var" : "yok");
            }
        }
        catch (Exception ex) when (ex is DbException || ex.InnerException is DbException)
        {
            logger.LogWarning(ex, "Demo hesap denetimi yapılamadı: veritabanı sorgulanamadı.");
        }
    }

    /// <summary>
    /// Host süzgeci her adresi kabul ediyor mu: değer boşsa ya da listede joker (<c>*</c>, <c>0.0.0.0</c>, <c>[::]</c>) varsa.
    /// </summary>
    public static bool IsAllowedHostsUnrestricted(string? allowedHosts)
    {
        string[] hosts = allowedHosts?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        return hosts.Length == 0 || hosts.Any(h => h is "*" or "0.0.0.0" or "[::]");
    }

    public static void WarnIfAllowedHostsUnrestricted(bool isDevelopment, string? allowedHosts, ILogger logger)
    {
        if (!isDevelopment && IsAllowedHostsUnrestricted(allowedHosts))
        {
            logger.LogWarning(
                "AllowedHosts sınırlanmamış: sunucu her Host başlığını kabul ediyor. Gerçek alan adlarını yazın " +
                "(ör. AllowedHosts=erp.ornek.com).");
        }
    }

    /// <summary><c>Security:Hsts</c> ayarları: <c>MaxAgeDays</c> (365), <c>IncludeSubDomains</c> ve <c>Preload</c> (kapalı).</summary>
    public static void ConfigureHsts(HstsOptions options, IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection("Security:Hsts");
        // Bozuk ya da aşırı değer açılışı düşürmez: sayı değilse varsayılan, aralık 0..3650 gün.
        int days = int.TryParse(section["MaxAgeDays"], out int configured) ? configured : DefaultHstsMaxAgeDays;
        options.MaxAge = TimeSpan.FromDays(Math.Clamp(days, 0, 3650));
        options.IncludeSubDomains = bool.TryParse(section["IncludeSubDomains"], out bool includeSubDomains) && includeSubDomains;
        options.Preload = bool.TryParse(section["Preload"], out bool preload) && preload;
    }
}
