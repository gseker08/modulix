namespace Modulix.Core.Contracts.Ai;

/// <summary>Sağlayıcıya giden içerik; tenant ya da kullanıcı kimliği taşımaz.</summary>
public sealed record AiModelRequest(string Instructions, string Input, int MaxOutputTokens);

public sealed record AiModelCompletion(string Text, int InputTokens, int OutputTokens);

/// <summary>
/// Model sağlayıcısı soyutlaması (ADR-0047 dilim 1). Bugün gerçek sağlayıcı yoktur: varsayılan uygulama yapılandırılmamıştır. Uygulayan
/// sınıf istem, yanıt ya da anahtarı loglamaz.
/// </summary>
public interface IAiModelProvider
{
    bool IsConfigured { get; }

    /// <summary>Model ve sürümü; deftere ve denetime yazılır.</summary>
    string Model { get; }

    Task<AiModelCompletion> CompleteAsync(AiModelRequest request, CancellationToken cancellationToken);
}

/// <summary>Geçidin platform sınırları.</summary>
public sealed record AiGatewayLimits
{
    /// <summary>Sağlayıcı bu sürede yanıt vermezse çağrı zaman aşımına uğrar.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
}
