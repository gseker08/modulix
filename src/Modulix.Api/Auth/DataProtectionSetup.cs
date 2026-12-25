using System.Data.Common;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Auth;

/// <summary>
/// Data Protection anahtar halkası: oturum çerezi, davet ve şifre sıfırlama belirteçleri bu anahtarlarla korunur.
/// Anahtarlar <c>platform.DataProtectionKeys</c> tablosunda saklanır; böylece uygulama yeniden başlayınca oturumlar ve
/// e-postadaki bağlantılar geçerli kalır ve birden fazla örnek aynı anahtarları kullanır.
/// <c>DataProtection:CertificatePath</c> (PFX, RSA) verilirse anahtarlar veritabanına bu sertifikayla şifrelenerek yazılır;
/// şifresi <c>DataProtection:CertificatePassword</c> (ortam değişkeni ya da user-secrets, repoya yazılmaz). Sertifika değişince
/// eskisi <c>DataProtection:PreviousCertificates:N:Path|Password</c> ile verilir: eski anahtarlar okunmaya devam eder.
/// Geliştirme dışında sertifikasız açılmaz (<see cref="EnsureKeysProtectedAsync"/>).
/// </summary>
public static class DataProtectionSetup
{
    public const string SectionName = "DataProtection";

    /// <summary>Uygulama adı: farklı örneklerin aynı anahtar halkasını paylaşması için sabittir; değiştirilirse bütün oturumlar düşer.</summary>
    public const string ApplicationName = "Modulix";

    public static IServiceCollection AddModulixDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var certificates = LoadCertificates(configuration);
        services.AddSingleton(certificates);

        var builder = services.AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToDbContext<ModulixDbContext>();

        if (certificates.Current is { } certificate)
        {
            builder.ProtectKeysWithCertificate(certificate);
        }

        if (certificates.Previous.Count > 0)
        {
            builder.UnprotectKeysWithAnyCertificate([.. certificates.Previous]);
        }

        return services;
    }

    /// <summary>Güncel ve önceki sertifikaları yükler. Verilen her sertifika RSA özel anahtarı taşımalıdır.</summary>
    public static DataProtectionCertificates LoadCertificates(IConfiguration configuration)
    {
        var current = Load(configuration, $"{SectionName}:CertificatePath", $"{SectionName}:CertificatePassword");

        List<X509Certificate2> previous = [];
        foreach (var entry in configuration.GetSection($"{SectionName}:PreviousCertificates").GetChildren())
        {
            if (Load(configuration, $"{entry.Path}:Path", $"{entry.Path}:Password") is { } certificate)
            {
                previous.Add(certificate);
            }
        }

        return new DataProtectionCertificates(current, previous);
    }

    /// <summary>
    /// Açılış kararı. Geliştirmede hiçbir denetim yoktur. Dışında: sertifika yoksa <c>AllowUnprotectedKeys</c> olmadan açılmaz;
    /// tabloda şifreli anahtar varken güncel sertifika yoksa ya da anahtarın sertifikası tanımlı değilse kaçış açık olsa da açılmaz.
    /// </summary>
    public static DataProtectionDecision Evaluate(
        bool isDevelopment, DataProtectionCertificates certificates, bool allowUnprotected, DataProtectionKeyState keys, DateTimeOffset now)
    {
        if (isDevelopment)
        {
            return new DataProtectionDecision(null, []);
        }

        if (certificates.Current is not { } current)
        {
            if (keys.EncryptedRows > 0)
            {
                return new DataProtectionDecision(
                    $"Data Protection: veritabanında sertifikayla şifrelenmiş anahtar var ama {SectionName}:CertificatePath verilmemiş. " +
                    $"Anahtarları şifreleyen sertifikayı verin ({SectionName}:AllowUnprotectedKeys bu durumu aşmaz).",
                    []);
            }

            if (!allowUnprotected)
            {
                return new DataProtectionDecision(
                    $"Data Protection: {SectionName}:CertificatePath verilmemiş; anahtarlar veritabanına şifresiz yazılacağı için " +
                    $"uygulama açılmadı. Bir sertifika verin ya da riski kabul ediyorsanız {SectionName}:AllowUnprotectedKeys=true yapın " +
                    "(docs/tenant-isletim.md).",
                    []);
            }

            return new DataProtectionDecision(
                null,
                [$"Data Protection anahtarları veritabanında şifresiz saklanıyor. Üretimde {SectionName}:CertificatePath ile bir sertifika verin."]);
        }

        var known = certificates.All.Select(c => c.Thumbprint).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.EncryptedThumbprints.Any(thumbprint => thumbprint is null || !known.Contains(thumbprint)))
        {
            return new DataProtectionDecision(
                "Data Protection: veritabanında tanımlı olmayan bir sertifikayla şifrelenmiş anahtar var. O sertifikayı " +
                $"{SectionName}:PreviousCertificates listesine ekleyin.",
                []);
        }

        List<string> warnings = [];
        if (now < new DateTimeOffset(current.NotBefore) || now > new DateTimeOffset(current.NotAfter))
        {
            warnings.Add(
                $"Data Protection sertifikasının geçerlilik süresi dışında ({current.NotBefore:yyyy-MM-dd} – {current.NotAfter:yyyy-MM-dd}). " +
                "Anahtarlar okunmaya devam eder; sertifikayı yenileyin.");
        }

        if (keys.PlainRows > 0)
        {
            warnings.Add(
                $"Data Protection: veritabanında {keys.PlainRows} anahtar hâlâ şifresiz. " +
                "Şifrelemek için dataprotection-encrypt-keys komutunu çalıştırın.");
        }

        return new DataProtectionDecision(null, warnings);
    }

    /// <summary>Tablodaki satırları sınıflandırır: şifresiz, şifreli (hangi sertifikayla) ya da gizli bölümsüz (iptal kaydı).</summary>
    public static DataProtectionKeyState Inspect(IEnumerable<XElement> rows)
    {
        var plain = 0;
        var encrypted = 0;
        List<string?> thumbprints = [];
        foreach (var row in rows)
        {
            if (DataProtectionKeyXml.PlainSecrets(row).Count > 0)
            {
                plain++;
            }

            var secrets = DataProtectionKeyXml.EncryptedSecrets(row);
            if (secrets.Count > 0)
            {
                encrypted++;
                thumbprints.AddRange(secrets.Select(DataProtectionKeyXml.CertificateThumbprint));
            }
        }

        return new DataProtectionKeyState(plain, encrypted, thumbprints);
    }

    /// <summary>
    /// Web sunucusu başlamadan önceki denetim (komut satırı komutları buraya gelmeden çıkar).
    /// </summary>
    public static async Task EnsureKeysProtectedAsync(WebApplication app)
    {
        var certificates = app.Services.GetRequiredService<DataProtectionCertificates>();
        var allowUnprotected = bool.TryParse(app.Configuration[$"{SectionName}:AllowUnprotectedKeys"], out var allow) && allow;
        var now = app.Services.GetRequiredService<TimeProvider>().GetUtcNow();

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await EnsureKeyRowsProtectedAsync(db, app.Environment.IsDevelopment(), certificates, allowUnprotected, now, app.Logger);
    }

    /// <summary>
    /// Anahtar satırlarını okuyup açılış kararını uygular: ret <see cref="InvalidOperationException"/> fırlatır, uyarılar günlüğe
    /// yazılır. Sertifika ve kaçış yoksa veritabanına dokunmadan hata verir; veritabanına ulaşılamazsa uyarı yazıp devam eder.
    /// </summary>
    public static async Task EnsureKeyRowsProtectedAsync(
        ModulixDbContext db, bool isDevelopment, DataProtectionCertificates certificates, bool allowUnprotected, DateTimeOffset now,
        ILogger logger)
    {
        if (isDevelopment)
        {
            return;
        }

        var decision = Evaluate(false, certificates, allowUnprotected, DataProtectionKeyState.Empty, now);
        ThrowIfRefused(decision);

        try
        {
            var rows = await db.DataProtectionKeys.AsNoTracking().Select(k => k.Xml).ToListAsync();
            var keys = Inspect(rows.Where(xml => !string.IsNullOrWhiteSpace(xml)).Select(xml => XElement.Parse(xml!)));

            decision = Evaluate(false, certificates, allowUnprotected, keys, now);
            ThrowIfRefused(decision);
        }
        // EF, geçici bağlantı hatalarını InvalidOperationException içine sarar.
        catch (Exception exception) when (exception is DbException || exception.InnerException is DbException)
        {
            logger.LogWarning(exception, "Data Protection anahtar satırları denetlenemedi (veritabanına ulaşılamadı).");
        }

        foreach (var warning in decision.Warnings)
        {
            logger.LogWarning("{Warning}", warning);
        }
    }

    private static void ThrowIfRefused(DataProtectionDecision decision)
    {
        if (decision.Error is { } error)
        {
            throw new InvalidOperationException(error);
        }
    }

    private static X509Certificate2? Load(IConfiguration configuration, string pathKey, string passwordKey)
    {
        var path = configuration[pathKey];
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"{pathKey} bulunamadı: {path}");
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, configuration[passwordKey]);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Şifrenin kendisi iletiye yazılmaz.
            throw new InvalidOperationException($"{pathKey} yüklenemedi: {path}. Dosyayı, okuma iznini ve {passwordKey} değerini denetleyin.", exception);
        }

        using var privateKey = certificate.HasPrivateKey ? certificate.GetRSAPrivateKey() : null;
        if (privateKey is null)
        {
            certificate.Dispose();
            throw new InvalidOperationException($"{pathKey}: sertifika RSA özel anahtarı taşımalıdır: {path}");
        }

        return certificate;
    }
}

/// <summary>Yapılandırılmış sertifikalar: yeni anahtarları şifreleyen güncel sertifika ve yalnızca okumada kullanılan öncekiler.</summary>
public sealed record DataProtectionCertificates(X509Certificate2? Current, IReadOnlyList<X509Certificate2> Previous)
{
    public IEnumerable<X509Certificate2> All => Current is null ? Previous : [Current, .. Previous];
}

/// <summary>Anahtar tablosunun özeti; <see cref="EncryptedThumbprints"/> içindeki null, sertifikası anlaşılamayan şifreli bölümdür.</summary>
public sealed record DataProtectionKeyState(int PlainRows, int EncryptedRows, IReadOnlyList<string?> EncryptedThumbprints)
{
    public static DataProtectionKeyState Empty { get; } = new(0, 0, []);
}

/// <summary>Açılış kararı: <see cref="Error"/> doluysa uygulama açılmaz.</summary>
public sealed record DataProtectionDecision(string? Error, IReadOnlyList<string> Warnings);
