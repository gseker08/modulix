namespace Modulix.Modules.Orders.Contracts.Billing;

/// <summary>
/// Kesim denetimi için siparişin durumu ("Draft", "PendingApproval", "Approved", "Closed", "Cancelled") ve sipariş kalemi kimliği → etkin miktar
/// (miktar eksi iptal edilen).
/// </summary>
public sealed record OrderBillingState(string Status, IReadOnlyDictionary<Guid, decimal> EffectiveQuantities)
{
    /// <summary>Teslim sınırı olan kalemler: sipariş kalemi kimliği → en çok faturalanabilecek toplam miktar. null ise okunamamıştır.</summary>
    public IReadOnlyDictionary<Guid, decimal>? DeliveredLimits { get; init; }
}

/// <summary>
/// Siparişin fatura kesim denetimi için okunuşu (ADR-0044). <see cref="IBillableOrderSource"/>'tan farklı olarak izin, görünürlük ve tutar izni
/// aramaz; yalnızca durum ve miktar döndürür, tenant süzgeci korunur.
/// </summary>
public interface IOrderBillingState
{
    /// <summary>Sipariş bulunamazsa null.</summary>
    Task<OrderBillingState?> GetAsync(Guid orderId, CancellationToken cancellationToken);
}
