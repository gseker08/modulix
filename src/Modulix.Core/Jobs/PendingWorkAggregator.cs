using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Jobs;

/// <summary>
/// Bekleyen iş sağlayıcılarını toplar. Oturum firmasında modülü kapalı olan sağlayıcı atlanır; bir sağlayıcının hatası günlüğe yazılır ve
/// yalnızca o sağlayıcının satırları düşer (ekran açılmaya devam eder).
/// </summary>
public sealed class PendingWorkAggregator(
    IEnumerable<IPendingWorkProvider> providers, ICurrentAccess access, ILogger<PendingWorkAggregator> logger)
{
    public async Task<IReadOnlyList<PendingWorkItem>> ListAsync(CancellationToken cancellationToken)
    {
        List<PendingWorkItem> items = [];
        foreach (IPendingWorkProvider provider in providers)
        {
            try
            {
                if (!await access.IsModuleEnabledAsync(provider.ModuleKey, cancellationToken))
                {
                    continue;
                }

                items.AddRange(await provider.ListAsync(cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Bekleyen iş sağlayıcısı ({Module}) okunamadı; atlandı.", provider.ModuleKey);
            }
        }

        return [.. items.Where(i => i.Count > 0).OrderBy(i => i.Key, StringComparer.Ordinal)];
    }
}
