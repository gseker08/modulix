using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modulix.Api.Auth;
using Modulix.Api.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// Data Protection anahtarlarının korunması. Tablo platform tablosudur ve uç noktası yoktur; tenant izolasyonu ve yetki testi uygulanamaz.
/// Ortak <c>platform.DataProtectionKeys</c> tablosuna hiçbir değişiklik kesinleştirilmez (paralel testler o anahtarları okuyamazdı).
/// Sertifikalar test sırasında üretilir ve geçici dosyaları silinir.
/// </summary>
public sealed class DataProtectionKeyProtectionTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>, IDisposable
{
    private const string PfxPassword = "test-only-pfx-password";
    private const string Purpose = "Modulix.Test";

    private readonly List<string> files = [];
    private readonly List<IDisposable> disposables = [];

    public void Dispose()
    {
        disposables.ForEach(d => d.Dispose());
        files.ForEach(File.Delete);
    }

    [Fact]
    public void Plain_keys_are_encrypted_and_old_payloads_still_open()
    {
        MemoryRepository repository = new();
        var plain = Provider(repository);
        var payload = plain.GetDataProtector(Purpose).Protect("gizli");
        plain.GetRequiredService<IKeyManager>().RevokeKey(Guid.NewGuid(), "test");
        var ids = repository.Elements.Select(e => (string?)e.Attribute("id")).ToList();
        var revocation = repository.Elements.Single(e => e.Name == "revocation").ToString();

        var path = CreatePfx();
        var certificates = DataProtectionSetup.LoadCertificates(Configuration(path));
        Assert.Equal(1, Encrypt(repository, certificates.Current!));
        Assert.Equal(0, Encrypt(repository, certificates.Current!));

        Assert.Equal(ids, repository.Elements.Select(e => (string?)e.Attribute("id")));
        Assert.Equal(revocation, repository.Elements.Single(e => e.Name == "revocation").ToString());
        Assert.DoesNotContain(repository.Elements, e => e.Descendants("value").Any());
        Assert.Equal("gizli", Provider(repository, path).GetDataProtector(Purpose).Unprotect(payload));
    }

    [Fact]
    public void Keys_of_previous_certificate_are_readable_after_rotation()
    {
        MemoryRepository repository = new();
        var oldPath = CreatePfx();
        var newPath = CreatePfx();
        var payload = Provider(repository, oldPath).GetDataProtector(Purpose).Protect("gizli");

        Assert.Throws<CryptographicException>(() => Provider(repository, newPath).GetDataProtector(Purpose).Unprotect(payload));
        Assert.Equal("gizli", Provider(repository, newPath, oldPath).GetDataProtector(Purpose).Unprotect(payload));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Server_does_not_start_without_certificate_outside_development(string environment)
    {
        var options = factory.Services.GetRequiredService<ModulixDatabaseOptions>();
        using var host = factory.WithWebHostBuilder(builder => builder
            .UseEnvironment(environment)
            .UseSetting("ConnectionStrings:Modulix", options.AppConnectionString)
            .UseSetting("ConnectionStrings:ModulixMigrations", options.MigrationsConnectionString)
            .UseSetting("DataProtection:CertificatePath", "")
            .UseSetting("DataProtection:AllowUnprotectedKeys", "false"));

        var exception = Assert.ThrowsAny<Exception>(() => host.CreateClient());
        Assert.Contains("DataProtection:CertificatePath verilmemiş", exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_decision_table()
    {
        var current = DataProtectionSetup.LoadCertificates(Configuration(CreatePfx()));
        var expired = DataProtectionSetup.LoadCertificates(Configuration(CreatePfx(DateTimeOffset.UtcNow.AddDays(-1))));
        DataProtectionCertificates none = new(null, []);
        var now = DateTimeOffset.UtcNow;
        var empty = DataProtectionKeyState.Empty;
        DataProtectionKeyState plain = new(2, 0, []);
        DataProtectionKeyState own = new(0, 1, [current.Current!.Thumbprint]);
        DataProtectionKeyState unknown = new(0, 1, ["0000"]);
        DataProtectionKeyState unreadable = new(0, 1, [null]);

        // Geliştirme: hiçbir denetim yok.
        Assert.Equal((null, 0), Summary(DataProtectionSetup.Evaluate(true, none, false, unknown, now)));

        // Sertifikasız: kaçış yoksa hata; varsa uyarı; şifreli satır varsa kaçış da aşmaz.
        Assert.NotNull(DataProtectionSetup.Evaluate(false, none, false, empty, now).Error);
        Assert.Equal((null, 1), Summary(DataProtectionSetup.Evaluate(false, none, true, plain, now)));
        Assert.NotNull(DataProtectionSetup.Evaluate(false, none, true, own, now).Error);

        // Sertifikalı.
        Assert.Equal((null, 0), Summary(DataProtectionSetup.Evaluate(false, current, false, own, now)));
        Assert.Contains(
            DataProtectionEncryptKeysCommand.Name, Assert.Single(DataProtectionSetup.Evaluate(false, current, false, plain, now).Warnings));
        Assert.NotNull(DataProtectionSetup.Evaluate(false, current, true, unknown, now).Error);
        Assert.NotNull(DataProtectionSetup.Evaluate(false, current, true, unreadable, now).Error);
        Assert.Equal((null, 1), Summary(DataProtectionSetup.Evaluate(false, expired, false, empty, now)));

        static (string?, int) Summary(DataProtectionDecision decision) => (decision.Error, decision.Warnings.Count);
    }

    [Fact]
    public void Unusable_certificate_is_rejected_without_leaking_password()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pfx");
        Assert.Contains("bulunamadı", Assert.Throws<InvalidOperationException>(
            () => DataProtectionSetup.LoadCertificates(Configuration(missing))).Message);

        var path = CreatePfx();
        var wrong = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:CertificatePath"] = path,
            ["DataProtection:CertificatePassword"] = "yanlis-sifre",
        }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => DataProtectionSetup.LoadCertificates(wrong));
        Assert.Contains("yüklenemedi", error.Message);
        Assert.DoesNotContain("yanlis-sifre", error.Message);

        var publicOnly = CreatePfx(includePrivateKey: false);
        Assert.Contains("özel anahtarı", Assert.Throws<InvalidOperationException>(
            () => DataProtectionSetup.LoadCertificates(Configuration(publicOnly))).Message);
    }

    [Fact]
    public async Task Command_encrypts_plain_rows_once_and_changes_nothing_on_error()
    {
        MemoryRepository source = new();
        var payload = Provider(source).GetDataProtector(Purpose).Protect("gizli");
        var plainXml = source.Elements.Single().ToString(SaveOptions.DisableFormatting);
        var path = CreatePfx();
        var certificates = DataProtectionSetup.LoadCertificates(Configuration(path));

        // Geliştirici user-secrets'taki sertifika ortak tabloyu kalıcı şifrelemesin diye sertifika ayarları açıkça boşaltılır.
        var previous = factory.Services.GetRequiredService<IConfiguration>()
            .GetSection("DataProtection:PreviousCertificates").GetChildren().Select(entry => entry.Path).ToList();
        using var uncertified = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataProtection:CertificatePath", "");
            previous.ForEach(path => builder.UseSetting($"{path}:Path", ""));
        });

        var (output, succeeded) = await DataProtectionEncryptKeysCommand.RunAsync(uncertified.Services);
        Assert.False(succeeded);
        Assert.Contains("DataProtection:CertificatePath", output);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();

        // İşlem kesinleştirilmez; Serializable, paralel testlerin bu sırada anahtar eklemesini bekletir.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM [platform].[DataProtectionKeys]");
        db.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = "test", Xml = plainXml });
        await db.SaveChangesAsync();

        var refused = await DataProtectionEncryptKeysCommand.EncryptAsync(db, new(null, []), CancellationToken.None);
        Assert.NotNull(refused.Error);
        Assert.Equal(plainXml, (await db.DataProtectionKeys.AsNoTracking().SingleAsync()).Xml);

        Assert.Equal((1, null), await DataProtectionEncryptKeysCommand.EncryptAsync(db, certificates, CancellationToken.None));
        Assert.Equal((0, null), await DataProtectionEncryptKeysCommand.EncryptAsync(db, certificates, CancellationToken.None));

        var stored = XElement.Parse((await db.DataProtectionKeys.AsNoTracking().SingleAsync()).Xml!);
        Assert.Empty(DataProtectionKeyXml.PlainSecrets(stored));
        Assert.Empty(stored.Descendants("value"));
        MemoryRepository encrypted = new();
        encrypted.Elements.Add(stored);
        Assert.Equal("gizli", Provider(encrypted, path).GetDataProtector(Purpose).Unprotect(payload));

        // Tanımlı olmayan sertifikayla şifreli satır varken hiçbir satır değişmez.
        db.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = "test-2", Xml = plainXml });
        await db.SaveChangesAsync();
        var other = DataProtectionSetup.LoadCertificates(Configuration(CreatePfx()));
        Assert.NotNull((await DataProtectionEncryptKeysCommand.EncryptAsync(db, other, CancellationToken.None)).Error);
        Assert.Equal(plainXml, (await db.DataProtectionKeys.AsNoTracking().SingleAsync(k => k.FriendlyName == "test-2")).Xml);

        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Startup_check_reads_stored_rows()
    {
        MemoryRepository plain = new();
        Provider(plain).GetDataProtector(Purpose).Protect("gizli");
        var plainXml = plain.Elements.Single().ToString(SaveOptions.DisableFormatting);
        MemoryRepository foreign = new();
        Provider(foreign, CreatePfx()).GetDataProtector(Purpose).Protect("gizli");
        var foreignXml = foreign.Elements.Single().ToString(SaveOptions.DisableFormatting);
        var certificates = DataProtectionSetup.LoadCertificates(Configuration(CreatePfx()));
        DataProtectionCertificates none = new(null, []);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();

        // İşlem kesinleştirilmez; Serializable, paralel testlerin bu sırada anahtar eklemesini bekletir.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

        // Açık satır: açılır, uyarı yazılır.
        await ReplaceRowsAsync(db, plainXml);
        Assert.Contains(DataProtectionEncryptKeysCommand.Name, Assert.Single(await CheckAsync(db, certificates, false)));

        // Tanımlı olmayan sertifikayla şifreli satır: açılmaz.
        await ReplaceRowsAsync(db, foreignXml);
        Assert.Contains("PreviousCertificates", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => CheckAsync(db, certificates, false))).Message);

        // Şifreli satır, sertifika yok: kaçış açık olsa da açılmaz.
        Assert.Contains("AllowUnprotectedKeys bu durumu aşmaz", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => CheckAsync(db, none, true))).Message);

        // Temiz: satır güncel sertifikayla şifreli, uyarı yok.
        await ReplaceRowsAsync(db, plainXml);
        Assert.Equal((1, null), await DataProtectionEncryptKeysCommand.EncryptAsync(db, certificates, CancellationToken.None));
        Assert.Empty(await CheckAsync(db, certificates, false));

        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Startup_check_only_warns_when_database_is_unreachable()
    {
        var options = new DbContextOptionsBuilder<ModulixDbContext>()
            .UseSqlServer("Server=tcp:127.0.0.1,1;Database=Modulix;Connect Timeout=1;ConnectRetryCount=0;Encrypt=False")
            .Options;
        await using ModulixDbContext db = new(options);
        var certificates = DataProtectionSetup.LoadCertificates(Configuration(CreatePfx()));

        Assert.Contains("veritabanına ulaşılamadı", Assert.Single(await CheckAsync(db, certificates, false)));
    }

    [Fact]
    public async Task Startup_check_is_skipped_in_development_and_refuses_before_reading_the_database()
    {
        await using var db = UnreachableDb();
        DataProtectionCertificates none = new(null, []);
        WarningLogger logger = new();

        await DataProtectionSetup.EnsureKeyRowsProtectedAsync(db, true, none, false, DateTimeOffset.UtcNow, logger);
        Assert.Empty(logger.Warnings);

        // Veritabanına ulaşılmaya çalışılsaydı "ulaşılamadı" uyarısı yazılır ve ret daha sonra gelirdi.
        await Assert.ThrowsAsync<InvalidOperationException>(() => CheckAsync(db, none, false));
    }

    /// <summary>Kaçış ayarının okunması: Modulix sunucusu başlatılmaz, yalnızca denetimin kullandığı servisler kurulur.</summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("", false)]
    public async Task Startup_check_honours_the_allow_unprotected_setting(string setting, bool allowed)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration["DataProtection:AllowUnprotectedKeys"] = setting;
        builder.Services.AddSingleton(new DataProtectionCertificates(null, []));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped(_ => UnreachableDb());
        await using var app = builder.Build();

        var exception = await Record.ExceptionAsync(() => DataProtectionSetup.EnsureKeysProtectedAsync(app));

        Assert.Equal(allowed, exception is null);
    }

    [Fact]
    public void Rotation_edge_cases()
    {
        var path = CreatePfx();

        // compose.yaml önceki sertifika değişkenlerini boş geçirir: boş yol atlanır.
        Assert.Empty(DataProtectionSetup.LoadCertificates(Configuration(path, "", " ")).Previous);

        var notYetValid = DataProtectionSetup.LoadCertificates(Configuration(CreatePfx(notBefore: DateTimeOffset.UtcNow.AddDays(1))));
        var decision = DataProtectionSetup.Evaluate(
            false, notYetValid, false, DataProtectionKeyState.Empty, DateTimeOffset.UtcNow);
        Assert.Null(decision.Error);
        Assert.Contains("geçerlilik süresi dışında", Assert.Single(decision.Warnings));

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=Modulix Test", ecdsa, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Contains("RSA", Assert.Throws<InvalidOperationException>(
            () => DataProtectionSetup.LoadCertificates(Configuration(SavePfx(certificate)))).Message);
    }

    [Fact]
    public async Task Command_changes_only_plain_rows_of_a_mixed_table_including_expired_keys()
    {
        var oldPath = CreatePfx();
        var newPath = CreatePfx();

        MemoryRepository old = new();
        var oldPayload = Provider(old, oldPath).GetDataProtector(Purpose).Protect("eski");
        var encryptedXml = old.Elements.Single().ToString(SaveOptions.DisableFormatting);

        MemoryRepository plain = new();
        var plainProvider = Provider(plain);
        var plainPayload = plainProvider.GetDataProtector(Purpose).Protect("gizli");
        var expired = new XElement(plain.Elements.Single());
        expired.Element("activationDate")!.Value = "2000-01-01T00:00:00Z";
        expired.Element("expirationDate")!.Value = "2000-04-01T00:00:00Z";
        var expiredXml = expired.ToString(SaveOptions.DisableFormatting);
        plainProvider.GetRequiredService<IKeyManager>().RevokeKey((Guid)expired.Attribute("id")!, "test");
        var revocationXml = plain.Elements.Single(e => e.Name == "revocation").ToString(SaveOptions.DisableFormatting);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();

        // İşlem kesinleştirilmez.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await ReplaceRowsAsync(db, encryptedXml);
        db.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = "expired", Xml = expiredXml });
        db.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = "revocation", Xml = revocationXml });
        await db.SaveChangesAsync();

        // Komutun kendisi (çıktı ve başarı), açık işlemi taşıyan bağlamla.
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(DataProtectionSetup.LoadCertificates(Configuration(newPath, oldPath)));
        services.AddSingleton(db);
        await using var commandServices = services.BuildServiceProvider();
        var (output, succeeded) = await DataProtectionEncryptKeysCommand.RunAsync(commandServices);
        Assert.True(succeeded);
        Assert.StartsWith("1 anahtar satırı", output);

        var rows = await db.DataProtectionKeys.AsNoTracking().ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.Equal(encryptedXml, rows.Single(k => k.FriendlyName == "test").Xml);
        Assert.Equal(revocationXml, rows.Single(k => k.FriendlyName == "revocation").Xml);
        var stored = XElement.Parse(rows.Single(k => k.FriendlyName == "expired").Xml!);
        Assert.Empty(DataProtectionKeyXml.PlainSecrets(stored));
        Assert.Single(DataProtectionKeyXml.EncryptedSecrets(stored));

        await transaction.RollbackAsync();

        // Eski sertifikayla şifreli ve sonradan şifrelenen anahtarların koruduğu veri yeni sağlayıcıda çözülür.
        MemoryRepository result = new();
        result.Elements.Add(XElement.Parse(encryptedXml));
        Assert.Equal("eski", Provider(result, newPath, oldPath).GetDataProtector(Purpose).Unprotect(oldPayload));
        MemoryRepository reencrypted = new();
        reencrypted.Elements.Add(stored);
        var protector = (IPersistedDataProtector)Provider(reencrypted, newPath).GetDataProtector(Purpose);
        Assert.Equal("gizli", Encoding.UTF8.GetString(protector.DangerousUnprotect(
            WebEncoders.Base64UrlDecode(plainPayload), ignoreRevocationErrors: true, out _, out _)));
    }

    /// <summary>
    /// Komut satırı komutları Production'da sertifikasız ve kaçışsız çalışır (web sunucusu başlamaz). İkisi de veritabanını değiştirmez:
    /// şifreleme komutu sertifikasız reddeder; var olmayan kişinin yöneticiliğini kaldırmak işlemsizdir.
    /// </summary>
    // Beklenen parçalar ASCII: alt sürecin konsol kodlaması (Windows) Türkçe harfleri bozabilir.
    [Theory]
    [InlineData(1, "CertificatePath", "dataprotection-encrypt-keys")]
    [InlineData(0, "kimse-yok@ornek.invalid", "platform-admin", "kimse-yok@ornek.invalid", "--remove")]
    // Yüklenemeyen sertifika: uygulama kurulurken hata verir (çıkış kodu işletim sistemine göre değişir, sıfır değildir).
    [InlineData(null, "modulix.pfx", "dataprotection-encrypt-keys", "--DataProtection:CertificatePath=/yok/modulix.pfx")]
    public async Task Command_line_runs_in_production_without_certificate(int? exitCode, string expected, params string[] args)
    {
        var options = factory.Services.GetRequiredService<ModulixDatabaseOptions>();
        ProcessStartInfo start = new("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ConnectionStrings__Modulix"] = options.AppConnectionString;
        start.Environment["ConnectionStrings__ModulixMigrations"] = options.MigrationsConnectionString;
        start.Environment["DataProtection__CertificatePath"] = "";
        start.Environment["DataProtection__AllowUnprotectedKeys"] = "false";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        var text = await output + await error;
        Assert.True(exitCode is null ? process.ExitCode != 0 : process.ExitCode == exitCode, text);
        Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
    }

    private static ModulixDbContext UnreachableDb() =>
        new(new DbContextOptionsBuilder<ModulixDbContext>()
            .UseSqlServer("Server=tcp:127.0.0.1,1;Database=Modulix;Connect Timeout=1;ConnectRetryCount=0;Encrypt=False")
            .Options);

    /// <summary>Geliştirme dışı açılış denetimini çalıştırır; günlüğe yazılan uyarıları döner.</summary>
    private static async Task<IReadOnlyList<string>> CheckAsync(
        ModulixDbContext db, DataProtectionCertificates certificates, bool allowUnprotected)
    {
        WarningLogger logger = new();
        await DataProtectionSetup.EnsureKeyRowsProtectedAsync(db, false, certificates, allowUnprotected, DateTimeOffset.UtcNow, logger);
        return logger.Warnings;
    }

    private static async Task ReplaceRowsAsync(ModulixDbContext db, string xml)
    {
        await db.Database.ExecuteSqlRawAsync("DELETE FROM [platform].[DataProtectionKeys]");
        db.ChangeTracker.Clear();
        db.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = "test", Xml = xml });
        await db.SaveChangesAsync();
    }

    private static int Encrypt(MemoryRepository repository, X509Certificate2 certificate)
    {
        CertificateXmlEncryptor encryptor = new(certificate, NullLoggerFactory.Instance);
        return repository.Elements.Sum(element => DataProtectionKeyXml.Encrypt(element, encryptor));
    }

    /// <summary>Uygulamanın gerçek kaydı; yalnızca anahtar deposu bellektedir.</summary>
    private ServiceProvider Provider(IXmlRepository repository, string? certificatePath = null, params string[] previousPaths)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddModulixDataProtection(Configuration(certificatePath, previousPaths));
        services.Configure<KeyManagementOptions>(options => options.XmlRepository = repository);
        var provider = services.BuildServiceProvider();
        disposables.Add(provider);
        return provider;
    }

    private static IConfiguration Configuration(string? certificatePath, params string[] previousPaths)
    {
        Dictionary<string, string?> values = new()
        {
            ["DataProtection:CertificatePath"] = certificatePath,
            ["DataProtection:CertificatePassword"] = PfxPassword,
        };
        for (var i = 0; i < previousPaths.Length; i++)
        {
            values[$"DataProtection:PreviousCertificates:{i}:Path"] = previousPaths[i];
            values[$"DataProtection:PreviousCertificates:{i}:Password"] = PfxPassword;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private string CreatePfx(DateTimeOffset? notAfter = null, bool includePrivateKey = true, DateTimeOffset? notBefore = null)
    {
        using var rsa = RSA.Create(2048);
        CertificateRequest request = new("CN=Modulix Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-30), notAfter ?? DateTimeOffset.UtcNow.AddDays(30));
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);

        return SavePfx(includePrivateKey ? certificate : publicOnly);
    }

    private string SavePfx(X509Certificate2 certificate)
    {
        var path = Path.Combine(Path.GetTempPath(), "modulix-dp-" + Guid.NewGuid().ToString("N") + ".pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, PfxPassword));
        files.Add(path);
        return path;
    }

    private sealed class WarningLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }

    private sealed class MemoryRepository : IXmlRepository
    {
        public List<XElement> Elements { get; } = [];

        public IReadOnlyCollection<XElement> GetAllElements() => [.. Elements.Select(element => new XElement(element))];

        public void StoreElement(XElement element, string friendlyName) => Elements.Add(new XElement(element));
    }
}
