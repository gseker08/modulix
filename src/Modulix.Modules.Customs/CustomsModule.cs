using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Customs.Contracts;

namespace Modulix.Modules.Customs;

/// <summary>
/// Gümrük modülü. Şimdilik yalnız GTİP kataloğu ile rejim profili başvuru verisini taşır (izin, kayıt türü ve uç noktası yok);
/// kalan gümrük kodu sonraki adımlarda Depo'dan buraya taşınacak (ADR-0085). Modül anahtarı ve firma/plan hakları önceden açılır;
/// böylece taşıma sırasında hiçbir firma erişim kaybetmez.
/// </summary>
public sealed class CustomsModule : IModule
{
    public const string ModuleKey = "customs";

    public string Key => ModuleKey;

    public string DisplayName => "Gümrük";

    public IReadOnlyList<PermissionDefinition> Permissions => [];

    public void ConfigureServices(IServiceCollection services)
    {
        // Gümrük başvuru verisi (ADR-0046 bölüm 6): tenant okur, platform yönetir (yönetim uçları host'ta, /api/platform).
        // Servisler modül hakkından bağımsız her zaman kayıtlıdır: Depo bunları Gümrük kapalıyken de çözebilmelidir.
        services.AddScoped<GtipCatalogService>();
        services.AddScoped<IGtipCatalog>(sp => sp.GetRequiredService<GtipCatalogService>());
        services.AddScoped<IGtipCatalogAdmin>(sp => sp.GetRequiredService<GtipCatalogService>());
        services.AddScoped<RegimeProfileService>();
        services.AddScoped<IRegimeProfileCatalog>(sp => sp.GetRequiredService<RegimeProfileService>());
        services.AddScoped<IRegimeProfileAdmin>(sp => sp.GetRequiredService<RegimeProfileService>());
        services.AddSingleton<IGtipFileReader, GtipFileReader>();
    }
}
