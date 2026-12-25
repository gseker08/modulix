namespace Modulix.Modules.Orders.Contracts.Billing;

/// <summary>
/// Sipariş başına faturalama kilidinin kaynak adı. Faturalanan miktarı artıran ya da etkin miktarı azaltan yollar aynı adı işlem kapsamlı
/// kilitte kullanır; böylece biri diğerinin yazdığını görmeden karar veremez.
/// </summary>
public static class OrderBillingLock
{
    public static string Resource(Guid tenantId, Guid orderId) => $"orders.billing:{tenantId:N}:{orderId:N}";
}
