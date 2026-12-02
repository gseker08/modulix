using Modulix.Core.Contracts.Communication;

namespace Modulix.Modules.Marketing.Delivery;

/// <summary>Sağlayıcıdan bağımsız teslim olayı (ADR-0060, dilim b): sağlayıcı bağdaştırıcısı kendi yükünü bu biçime çevirir. Adres yalnızca engel kaydına girer.</summary>
public sealed record DeliveryEventInput(string Type, string Channel, string Address, string? Note);

/// <summary>Olay türü ve kanal eşlemesi. Bilinmeyen tür ya da kanal reddedilir (engel yazılmaz).</summary>
public static class DeliveryEventTypes
{
    public const string HardBounce = "hard-bounce";
    public const string Complaint = "complaint";
    public const string InvalidAddress = "invalid-address";

    public static bool TryReason(string? type, out SuppressionReason reason)
    {
        (var known, reason) = type?.Trim().ToLowerInvariant() switch
        {
            HardBounce => (true, SuppressionReason.HardBounce),
            Complaint => (true, SuppressionReason.Complaint),
            InvalidAddress => (true, SuppressionReason.InvalidAddress),
            _ => (false, default),
        };
        return known;
    }

    public static bool TryChannel(string? channel, out CommunicationChannel value)
    {
        (var known, value) = channel?.Trim().ToLowerInvariant() switch
        {
            "email" => (true, CommunicationChannel.Email),
            "sms" => (true, CommunicationChannel.Sms),
            _ => (false, default),
        };
        return known;
    }
}

public interface IDeliveryEvents
{
    /// <returns>Engel yazıldı ya da zaten vardı ise true; tür/kanal/adres geçersizse false.</returns>
    Task<bool> ApplyAsync(DeliveryEventInput input, CancellationToken cancellationToken);
}

internal sealed class DeliveryEvents(IDeliverySuppressions suppressions) : IDeliveryEvents
{
    public const int NoteMaxLength = 500;

    public async Task<bool> ApplyAsync(DeliveryEventInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!DeliveryEventTypes.TryReason(input.Type, out var reason)
            || !DeliveryEventTypes.TryChannel(input.Channel, out var channel)
            || string.IsNullOrWhiteSpace(input.Address))
        {
            return false;
        }

        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note?.Length > NoteMaxLength)
        {
            note = note[..NoteMaxLength];
        }

        return await suppressions.RecordAsync(channel, input.Address, reason, note, cancellationToken);
    }
}

/// <summary>"marketing.delivery-webhook" kimliğinin izin çapası (sağlayıcı webhook'u kendi tenant kapsamında çalışır); olay işlemez, engeli çekirdek yazar.</summary>
internal sealed class MarketingDeliveryAnchor : Modulix.Core.Contracts.Events.IEventSubscriber
{
    public Task HandleAsync(Modulix.Core.Contracts.Events.EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
