using Modulix.Core.Contracts.Ai;

namespace Modulix.AI;

/// <summary>Varsayılan sağlayıcı: hiçbir yere veri göndermez; geçit <see cref="AiResultCode.NotConfigured"/> döndürür.</summary>
public sealed class NoAiModelProvider : IAiModelProvider
{
    public bool IsConfigured => false;

    public string Model => string.Empty;

    public Task<AiModelCompletion> CompleteAsync(AiModelRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Yapay zekâ model sağlayıcısı yapılandırılmamış.");
}
