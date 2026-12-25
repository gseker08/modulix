using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Api.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;

namespace Modulix.IntegrationTests;

/// <summary>
/// Migration bağlantısı web sunucusu için isteğe bağlıdır; yalnızca komut satırı komutları ister. Uç nokta eklenmediği için
/// yetki testi uygulanamaz.
/// </summary>
public sealed class MigrationsConnectionTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string SettingName = "ConnectionStrings:ModulixMigrations";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_migrations_connection_fails_only_when_read(string? value)
    {
        ModulixDatabaseOptions options = new("Server=app", value);

        Assert.False(options.HasMigrationsConnection);
        var exception = Assert.Throws<InvalidOperationException>(() => options.MigrationsConnectionString);
        Assert.Contains(SettingName, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Given_migrations_connection_is_returned()
    {
        ModulixDatabaseOptions options = new("Server=app", "Server=migrator");

        Assert.True(options.HasMigrationsConnection);
        Assert.Equal("Server=migrator", options.MigrationsConnectionString);
    }

    [Fact]
    public async Task Server_runs_without_migrations_connection()
    {
        var tenant = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        using var host = factory.WithWebHostBuilder(builder => builder.UseSetting(SettingName, ""));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

        Assert.False(host.Services.GetRequiredService<ModulixDatabaseOptions>().HasMigrationsConnection);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var current = await client.GetFromJsonAsync<CurrentTenantResponse>("/api/tenant/current");
        Assert.Equal(tenant.Id, current!.TenantId);
    }

    // Beklenen parçalar ASCII: alt sürecin konsol kodlaması (Windows) Türkçe harfleri bozabilir.
    // "{dir}" testte var olmayan geçici dizinle değiştirilir.
    [Theory]
    [InlineData("migrate")]
    [InlineData("tenant-export", "yok-slug", "--dir", "{dir}")]
    [InlineData("tenant-delete", "yok-slug", "--confirm", "yok-slug")]
    [InlineData("audit-archive")]
    public async Task Command_fails_without_migrations_connection(params string[] args)
    {
        var directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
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
            start.ArgumentList.Add(arg == "{dir}" ? directory : arg);
        }

        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ConnectionStrings__Modulix"] = factory.Services.GetRequiredService<ModulixDatabaseOptions>().AppConnectionString;
        start.Environment["ConnectionStrings__ModulixMigrations"] = "";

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
        Assert.True(process.ExitCode != 0, text);
        Assert.Contains(SettingName, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Tenant bulunamad", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", text, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(directory));
    }

    [Theory]
    [InlineData(true, "Server=x;Password=gizli-deger", 0)]
    [InlineData(false, "Server=x;Password=gizli-deger", 1)]
    [InlineData(false, "", 0)]
    public void Warns_only_outside_development_when_connection_is_given(bool isDevelopment, string value, int expected)
    {
        WarningLogger logger = new();

        MigrationsConnectionCheck.WarnIfExposed(isDevelopment, new ModulixDatabaseOptions("Server=app", value), logger);

        Assert.Equal(expected, logger.Warnings.Count);
        Assert.DoesNotContain(logger.Warnings, warning => warning.Contains("gizli-deger", StringComparison.Ordinal));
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
}
