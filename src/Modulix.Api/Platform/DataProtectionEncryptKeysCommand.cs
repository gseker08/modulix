using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Auth;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Platform;

/// <summary>
/// Sertifika verilmeden önce yazılmış Data Protection anahtarlarını şifreler (çerçeve yalnızca yeni anahtarı şifreler).
///   dotnet run --project src/Modulix.Api -- dataprotection-encrypt-keys
/// Anahtar kimliği ve değeri değişmez: oturumlar ve saklı sırlar geçerli kalır. Satır silinmez; tekrar çalıştırmak güvenlidir.
/// Geri alınamaz sayılmalıdır: sertifika kaybolursa şifrelenen anahtarlar okunamaz.
/// </summary>
public static class DataProtectionEncryptKeysCommand
{
    public const string Name = "dataprotection-encrypt-keys";

    public static bool Matches(IReadOnlyList<string> args) => args.Contains(Name, StringComparer.OrdinalIgnoreCase);

    public static async Task<(string Output, bool Succeeded)> RunAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var certificates = scope.ServiceProvider.GetRequiredService<DataProtectionCertificates>();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var (rows, error) = await EncryptAsync(db, certificates, CancellationToken.None);
        if (error is not null)
        {
            return (error, false);
        }

        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DataProtectionEncryptKeysCommand))
            .LogWarning("Data Protection anahtarları şifrelendi: {Rows} satır.", rows);
        return ($"{rows} anahtar satırı sertifikayla şifrelendi.", true);
    }

    /// <summary>
    /// Şifresiz satırları güncel sertifikayla şifreler; değiştirilen satır sayısını döner. Hata varsa hiçbir satır değişmez.
    /// Bütün satırlar önce bellekte şifrelenip çözülerek doğrulanır, sonra tek <c>SaveChanges</c> ile (tek işlem; açık bir işlem
    /// varsa onun içinde) yazılır.
    /// </summary>
    public static async Task<(int Rows, string? Error)> EncryptAsync(
        ModulixDbContext db, DataProtectionCertificates certificates, CancellationToken cancellationToken)
    {
        if (certificates.Current is not { } certificate)
        {
            return (0, $"{DataProtectionSetup.SectionName}:CertificatePath verilmemiş; hiçbir anahtar değiştirilmedi.");
        }

        var keys = await db.DataProtectionKeys.ToListAsync(cancellationToken);
        var parsed = keys.Where(key => !string.IsNullOrWhiteSpace(key.Xml))
            .Select(key => (Key: key, Xml: XElement.Parse(key.Xml!)))
            .ToList();

        var known = certificates.All.Select(c => c.Thumbprint).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var state = DataProtectionSetup.Inspect(parsed.Select(row => row.Xml));
        if (state.EncryptedThumbprints.Any(thumbprint => thumbprint is null || !known.Contains(thumbprint)))
        {
            return (0, "Tabloda tanımlı olmayan bir sertifikayla şifrelenmiş anahtar var; o sertifikayı " +
                $"{DataProtectionSetup.SectionName}:PreviousCertificates listesine ekleyin. Hiçbir anahtar değiştirilmedi.");
        }

        ServiceCollection verification = new();
        verification.AddDataProtection().UnprotectKeysWithAnyCertificate(certificate);
        await using var verificationServices = verification.BuildServiceProvider();
        EncryptedXmlDecryptor decryptor = new(verificationServices);
        CertificateXmlEncryptor encryptor = new(certificate, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);

        List<(Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey Key, string Xml)> changes = [];
        foreach (var (key, original) in parsed)
        {
            XElement encrypted = new(original);
            if (DataProtectionKeyXml.Encrypt(encrypted, encryptor) == 0)
            {
                continue;
            }

            var stored = encrypted.ToString(SaveOptions.DisableFormatting);
            if (!DataProtectionKeyXml.SameContent(DataProtectionKeyXml.Decrypt(XElement.Parse(stored), decryptor), original))
            {
                return (0, $"Doğrulama başarısız (satır {key.Id}): şifrelenen anahtar çözülünce aslıyla uyuşmuyor. Hiçbir anahtar değiştirilmedi.");
            }

            changes.Add((key, stored));
        }

        foreach (var (key, xml) in changes)
        {
            key.Xml = xml;
        }

        await db.SaveChangesAsync(cancellationToken);
        return (changes.Count, null);
    }
}
