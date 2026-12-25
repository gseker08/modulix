namespace Modulix.Modules.Orders.Contracts.Billing;

/// <summary>
/// Siparişten faturalanan miktarın okunuşu (ADR-0044 genişleme noktası; muhasebe uygular). Sipariş iptali ve miktar azaltma faturalananın altına
/// inilmesini buradan denetler. Koruma yetkiden bağımsızdır: uygulama izin, modül durumu ya da şirket erişimi aramaz, bütün şirketlerin
/// faturalarını sayar ve yalnızca miktar döndürür; tenant süzgeci korunur.
/// </summary>
public interface IOrderBillingGuard
{
    /// <summary>Sipariş kalemi kimliği → faturalanan miktar (taslak ve kesilmiş). Faturalanmamış kalem sözlükte bulunmayabilir.</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> BilledQuantitiesAsync(Guid orderId, CancellationToken cancellationToken);
}
