using Modulix.Core.Contracts.Events;

namespace Modulix.Modules.Crm.Records;

/// <summary>"crm.bulk-delete" kimliğinin izin çapası: olay işlemez; yalnızca iş ve çalışma satırlarını yönetme iznini tanımlar (kayıt izni yok).</summary>
internal sealed class BulkDeleteJobAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>"crm.bulk-delete-cleanup" kimliğinin izin çapası: olay işlemez.</summary>
internal sealed class BulkDeleteHistoryCleanupAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
