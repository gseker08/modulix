using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Orders.Contracts.Billing;

namespace Modulix.Modules.Accounting.Records;

/// <summary>
/// Sipariş iptali ve miktar azaltma için faturalanan miktar (taslak ve kesilmiş, bütün şirketler). Yalnız faturalama defterini okur; izin, modül
/// durumu ya da lisans aramaz (muhasebe kapalıyken de koruma sürer), tenant süzgeci veri katmanında uygulanır.
/// </summary>
internal sealed class OrderBillingGuard(IModuleData data) : IOrderBillingGuard
{
    public async Task<IReadOnlyDictionary<Guid, decimal>> BilledQuantitiesAsync(Guid orderId, CancellationToken cancellationToken) =>
        await new OrderBillingLedger(data).BilledAsync(orderId, cancellationToken);
}
