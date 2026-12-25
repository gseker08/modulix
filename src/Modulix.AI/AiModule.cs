using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Core.Contracts.Ai;
using Modulix.Core.Contracts.Modules;

namespace Modulix.AI;

/// <summary>
/// Yapay zekâ modülü (ADR-0047 dilim 1): yalnızca iskelet. Sayfa, uç, iş ve gerçek model sağlayıcısı yoktur. Modül hiçbir firmada
/// kendiliğinden açılmaz. Dış asistan bağlayıcısından (<c>core.ai-connector.*</c>) bağımsızdır.
/// </summary>
public sealed class AiModule : IModule
{
    public const string ModuleKey = "ai";

    public static class Permissions
    {
        public const string AssistantUse = "ai.assistant.use";
    }

    public string Key => ModuleKey;

    public string DisplayName => "Yapay zekâ";

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.AssistantUse, "Yapay zekâ asistanını kullanır", "Yapay zekâ asistanı"),
    ];

    public void ConfigureServices(IServiceCollection services)
    {
        // TryAdd: gerçek sağlayıcı (ya da test) kendi uygulamasını kaydettiğinde bunlar devreye girmez.
        services.TryAddSingleton<IAiModelProvider, NoAiModelProvider>();
        services.TryAddSingleton(new AiGatewayLimits());
        services.AddScoped<IAiGateway, AiGateway>();
    }
}
