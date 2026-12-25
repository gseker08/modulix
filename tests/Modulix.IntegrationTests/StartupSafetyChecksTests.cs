using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modulix.Api.Development;
using Modulix.Api.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;

namespace Modulix.IntegrationTests;

/// <summary>
/// Açılış denetimleri (demo hesap ve AllowedHosts uyarıları) ve HSTS ayarı. Production sunucusu başlatılmaz; denetimin çekirdek
/// yöntemleri doğrudan çağrılır. Veritabanında gerçek demo verisi olabileceğinden testler rastgele e-posta listesi verir.
/// </summary>
public sealed class StartupSafetyChecksTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task DemoAccounts_NoneExists_NoLog()
    {
        ListLogger logger = await CheckAsync(isDevelopment: false, [NewEmail()]);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task DemoAccounts_Exist_SingleErrorWithoutEmail()
    {
        string member = NewEmail();
        string administrator = NewEmail();
        string locked = NewEmail();
        await CreateUserAsync(member);
        await CreateUserAsync(administrator, platformAdministrator: true);
        await CreateUserAsync(locked, lockedOut: true);
        try
        {
            ListLogger logger = await CheckAsync(isDevelopment: false, [member, administrator, locked]);

            (LogLevel level, string message) = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Error, level);
            Assert.Contains("2 demo hesabı", message);
            Assert.Contains("platform yöneticisi: var", message);
            Assert.DoesNotContain("@", message);

            ListLogger lockedOnly = await CheckAsync(isDevelopment: false, [locked]);
            Assert.Empty(lockedOnly.Entries);

            ListLogger development = await CheckAsync(isDevelopment: true, [member]);
            Assert.Empty(development.Entries);
        }
        finally
        {
            await DeleteUsersAsync(member, administrator, locked);
        }
    }

    [Fact]
    public async Task DemoAccounts_TemporarilyLocked_IsCounted()
    {
        // Geçici kilit kendiliğinden kalkar; bu hesap giriş yapabilir hale gelir, bu yüzden sayılmalıdır.
        string temporary = NewEmail();
        await CreateUserAsync(temporary, lockoutEnd: DateTimeOffset.UtcNow.AddMinutes(10));
        try
        {
            ListLogger logger = await CheckAsync(isDevelopment: false, [temporary]);

            (LogLevel level, string message) = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Error, level);
            Assert.Contains("1 demo hesabı", message);
        }
        finally
        {
            await DeleteUsersAsync(temporary);
        }
    }

    [Fact]
    public async Task DemoAccounts_DatabaseUnreachable_WarnsWithoutThrowing()
    {
        using ModulixDbContext db = new(new DbContextOptionsBuilder<ModulixDbContext>()
            .UseSqlServer("Server=tcp:127.0.0.1,1;Database=Modulix;Connect Timeout=1;ConnectRetryCount=0;Encrypt=False")
            .Options);
        ListLogger logger = new();

        await StartupSafetyChecks.WarnIfDemoAccountsAsync(db, isDevelopment: false, logger, [NewEmail()]);

        (LogLevel level, string message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("sorgulanamadı", message);
    }

    [Fact]
    public void DemoEmails_CoverPlatformAdministratorAndTenantMembers()
    {
        Assert.Contains(DemoDataSeeder.PlatformEmail, StartupSafetyChecks.DemoEmails);
        Assert.All(DemoDataSeeder.Tenants.SelectMany(t => t.Members), m => Assert.Contains(m.Email, StartupSafetyChecks.DemoEmails));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("*", true)]
    [InlineData("erp.ornek.com;*", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("[::]", true)]
    [InlineData("erp.ornek.com", false)]
    [InlineData("erp.ornek.com;*.ornek.com", false)]
    public void AllowedHosts_Decision(string? value, bool unrestricted)
    {
        Assert.Equal(unrestricted, StartupSafetyChecks.IsAllowedHostsUnrestricted(value));

        ListLogger production = new();
        StartupSafetyChecks.WarnIfAllowedHostsUnrestricted(isDevelopment: false, value, production);
        Assert.Equal(unrestricted ? 1 : 0, production.Entries.Count(e => e.Level == LogLevel.Warning));

        ListLogger development = new();
        StartupSafetyChecks.WarnIfAllowedHostsUnrestricted(isDevelopment: true, value, development);
        Assert.Empty(development.Entries);
    }

    [Fact]
    public void Hsts_DefaultsAndOverrides()
    {
        HstsOptions defaults = factory.Services.GetRequiredService<IOptions<HstsOptions>>().Value;
        Assert.Equal(TimeSpan.FromDays(365), defaults.MaxAge);
        Assert.False(defaults.IncludeSubDomains);
        Assert.False(defaults.Preload);

        HstsOptions configured = factory.SharedHost("hsts", builder => builder
                .UseSetting("Security:Hsts:MaxAgeDays", "30")
                .UseSetting("Security:Hsts:IncludeSubDomains", "true")
                .UseSetting("Security:Hsts:Preload", "true"))
            .Services.GetRequiredService<IOptions<HstsOptions>>().Value;
        Assert.Equal(TimeSpan.FromDays(30), configured.MaxAge);
        Assert.True(configured.IncludeSubDomains);
        Assert.True(configured.Preload);
    }

    [Theory]
    [InlineData("2147483647", 3650)]
    [InlineData("-5", 0)]
    [InlineData("abc", 365)]
    public void Hsts_BadValuesDoNotThrow(string value, int expectedDays)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:Hsts:MaxAgeDays"] = value,
                ["Security:Hsts:Preload"] = "belki",
            })
            .Build();
        HstsOptions options = new();
        StartupSafetyChecks.ConfigureHsts(options, configuration);
        Assert.Equal(TimeSpan.FromDays(expectedDays), options.MaxAge);
        Assert.False(options.Preload);
    }

    private static string NewEmail() => $"demo-denetim-{Guid.NewGuid():N}@test.local";

    private async Task<ListLogger> CheckAsync(bool isDevelopment, IReadOnlyList<string> emails)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ListLogger logger = new();
        await StartupSafetyChecks.WarnIfDemoAccountsAsync(
            scope.ServiceProvider.GetRequiredService<ModulixDbContext>(), isDevelopment, logger, emails);
        return logger;
    }

    private async Task CreateUserAsync(
        string email, bool platformAdministrator = false, bool lockedOut = false, DateTimeOffset? lockoutEnd = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        UserManager<ModulixUser> users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        ModulixUser user = new()
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = "Denetim testi",
            IsPlatformAdministrator = platformAdministrator,
            LockoutEnd = lockoutEnd ?? (lockedOut ? DateTimeOffset.UtcNow.AddYears(1) : null),
        };
        IdentityResult result = await users.CreateAsync(user, ModulixApiFactory.Password);
        Assert.True(result.Succeeded);
    }

    // Platform yöneticisi hesabı ortak veritabanında bırakılmaz.
    private async Task DeleteUsersAsync(params string[] emails)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        UserManager<ModulixUser> users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        foreach (string email in emails)
        {
            if (await users.FindByEmailAsync(email) is { } user)
            {
                await users.DeleteAsync(user);
            }
        }
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
