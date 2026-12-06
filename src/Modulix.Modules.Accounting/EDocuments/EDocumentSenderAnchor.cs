using Modulix.Core.Contracts.Events;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>Gönderim işinin sistem kimliğini taşıyan abonelik; olay işlemez, yalnızca işin izinlerini tanımlar.</summary>
internal sealed class EDocumentSenderAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
