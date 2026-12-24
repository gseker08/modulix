using Microsoft.Extensions.Configuration;
using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// Anlık bildirim işi: yalnız bildirim almış bağlantıları hemen eşitler. <see cref="CalendarSyncJob"/> ile aynı kilidi ve sistem kimliğini
/// kullanır; 5 dakikalık yoklama yedek olarak sürer. <c>CalendarSync:PublicBaseUrl</c> boşsa bir şey yapmaz. Yapılandırma
/// <c>Jobs:crm.calendar-notify</c>.
/// </summary>
internal sealed class CalendarNotifyJob(
    CalendarSynchronizer synchronizer, CalendarNotifications notifications, IConfiguration configuration) : IModuleJob
{
    public const string JobKey = "crm.calendar-notify";

    /// <summary>Aynı bağlantı bundan sık eşitlenmez (sağlayıcı kotası); bildirim damgası bekler.</summary>
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(30);

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        if (CalendarPublicBaseUrl.Resolve(configuration, out _) is null)
        {
            return ModuleJobResult.Nothing;
        }

        List<Guid> notified = await notifications.PendingAsync(MinGap, cancellationToken);
        return notified.Count == 0
            ? ModuleJobResult.Nothing
            : CalendarSyncJob.ResultOf(await synchronizer.RunAsync(context.TenantId, cancellationToken, notified));
    }
}
