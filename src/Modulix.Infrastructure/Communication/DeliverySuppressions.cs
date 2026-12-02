using Modulix.Core.Communication;
using Modulix.Core.Contracts.Communication;

namespace Modulix.Infrastructure.Communication;

/// <summary>Sağlayıcı teslim olayını engel olarak kaydeder (<see cref="IDeliverySuppressions"/>). Engel, denetim kaydı ve tekrar koruması çekirdek servistedir.</summary>
internal sealed class DeliverySuppressions(ICommunicationAdministration administration) : IDeliverySuppressions
{
    public async Task<bool> RecordAsync(CommunicationChannel channel, string address, SuppressionReason reason, string? note, CancellationToken cancellationToken)
    {
        if (reason is not (SuppressionReason.HardBounce or SuppressionReason.Complaint or SuppressionReason.InvalidAddress)
            || CommunicationAddress.Normalize(channel, address) is not { } normalized)
        {
            return false;
        }

        await administration.SuppressAsync(new SuppressionRequest(channel, normalized, reason, ConsentSources.Provider, note), cancellationToken);
        return true;
    }
}
