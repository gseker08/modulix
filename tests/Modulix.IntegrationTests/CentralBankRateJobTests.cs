using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Api;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Currency;

namespace Modulix.IntegrationTests;

/// <summary>
/// Merkez bankası kur işi (ADR-0049 dilim 5d): bülten firmanın kur defterine <c>CentralBank</c> kaynağıyla yazılır, tekrar çalışmak kur çoğaltmaz,
/// elle girilmiş kur ezilmez, kaynak kapalıyken hiçbir şey yazılmaz ve başka firmanın defteri etkilenmez. Dış ağ yoktur: bülten sahte beslemeden gelir.
/// </summary>
public class CentralBankRateJobTests : IClassFixture<ModulixApiFactory>
{
    private const string JobKey = "core.exchange-rates";

    private static readonly DateOnly Day = new(2026, 11, 26);

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;
    // Sunucu sınıf başına bir kez kurulur (SharedHost); sahte kur kaynağı bu yüzden sınıf düzeyindedir ve her testin başında sıfırlanır.
    private static readonly FakeFeed SharedFeed = new();

    private readonly FakeFeed feed = SharedFeed.Reset();

    public CentralBankRateJobTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("central-bank-rate-job", builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICentralBankFeed>();
            services.AddSingleton<ICentralBankFeed>(SharedFeed);
        }));
    }

    [Fact]
    public async Task The_bulletin_is_written_once_updated_when_it_changes_and_never_over_a_manual_rate()
    {
        var tenant = await factory.CreateTenantAsync();
        feed.Snapshot = Bulletin(usd: 34.10m, eur: 37.50m);

        // Elle girilmiş EUR kuru aynı gün için varsa merkez bankası onu ezmez.
        await WriteManualAsync(tenant, "EUR", 40m);

        var first = await RunAsync(tenant.Id);
        Assert.Equal((1, 0, 1, 1), (first.Created, first.Updated, first.Skipped, first.Missing)); // USD yeni; EUR elle; GBP bültende yok
        Assert.Equal(34.10m, (await FindAsync(tenant.Id, "USD"))!.Rate);
        Assert.Equal(40m, (await FindAsync(tenant.Id, "EUR"))!.Rate);

        // Aynı bülten tekrar: değişiklik yok.
        var again = await RunAsync(tenant.Id);
        Assert.Equal((0, 0, 2, 1), (again.Created, again.Updated, again.Skipped, again.Missing));

        // Aynı gün düzeltilmiş kur: merkez bankası kaynaklı kayıt güncellenir.
        feed.Snapshot = Bulletin(usd: 34.20m, eur: 37.50m);
        var corrected = await RunAsync(tenant.Id);
        Assert.Equal((0, 1, 1, 1), (corrected.Created, corrected.Updated, corrected.Skipped, corrected.Missing));
        Assert.Equal(34.20m, (await FindAsync(tenant.Id, "USD"))!.Rate);
    }

    [Fact]
    public async Task A_disabled_or_unreachable_source_writes_nothing_and_other_tenants_are_untouched()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        feed.Snapshot = null;
        var none = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, a, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, none.Status);
        Assert.Null(await FindAsync(a, "USD"));

        // Yalnız çalıştırılan firmanın defterine yazılır.
        feed.Snapshot = Bulletin(usd: 34.10m, eur: 37.50m);
        await RunAsync(a);
        Assert.NotNull(await FindAsync(a, "USD"));
        Assert.Null(await FindAsync(b, "USD"));
    }

    private async Task<Guid> SetUpAsync() => (await factory.CreateTenantAsync()).Id;

    private async Task<CentralBankSyncResult> RunAsync(Guid tenantId)
    {
        var run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return (CentralBankSyncResult)run.Result!.Details!;
    }

    private async Task<ExchangeRateQuote?> FindAsync(Guid tenantId, string from)
    {
        using var tenantScope = factory.OpenScope(tenantId);
        return await tenantScope.ServiceProvider.GetRequiredService<IExchangeRateReader>().FindAsync(from, "TRY", Day, CancellationToken.None);
    }

    // Elle kur, firma yöneticisinin kendi kimliğiyle ve kayıt ucundan yazılır (kur yazma izni core.exchange-rates.manage).
    private async Task WriteManualAsync(Modulix.Core.Platform.Tenant tenant, string from, decimal rate)
    {
        var admin = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<Modulix.Core.Authorization.IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        using var client = factory.CreateBrowserClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new Modulix.Shared.Auth.LoginRequest(admin.Email!, ModulixApiFactory.Password));
        Assert.Equal(System.Net.HttpStatusCode.OK, login.StatusCode);
        var response = await client.PostAsJsonAsync("/api/records/core.exchange-rate", new Modulix.Shared.Records.RecordWriteRequest(new System.Text.Json.Nodes.JsonObject
        {
            ["fromCurrency"] = from,
            ["toCurrency"] = "TRY",
            ["rate"] = rate,
            ["validOn"] = Day.ToString("yyyy-MM-dd"),
            ["source"] = ExchangeRateSources.Manual,
        }));
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    private static CentralBankSnapshot Bulletin(decimal usd, decimal eur) =>
        new(Day, [new("USD", usd), new("EUR", eur), new("JPY", 0.225m)]);

    private sealed class FakeFeed : ICentralBankFeed
    {
        public CentralBankSnapshot? Snapshot { get; set; }

        public FakeFeed Reset()
        {
            Snapshot = null;
            return this;
        }

        public Task<CentralBankSnapshot?> FetchAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot);
    }
}
