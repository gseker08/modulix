using Modulix.Core.Contracts.Events;

namespace Modulix.Core.Sanctions;

/// <summary>Yaptırım taraması işinin sistem kimliği için abonelik çapası; olay işlemez.</summary>
public sealed class SanctionsScreeningAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
