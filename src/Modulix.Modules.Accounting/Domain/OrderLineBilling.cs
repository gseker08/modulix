using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>
/// Sipariş kaleminin faturalama defteri (dilim 5): kalem başına tek satır, faturalanan (taslakta rezerve edilen ya da kesilmiş) toplam miktar.
/// Yalnızca muhasebe servisi okur ve yazar; sipariş tablosuna bağ yoktur (kimlikler anlık referanstır, ADR-0044). Sipariş tek şirkete faturalanır
/// (<see cref="CompanyId"/>); defter şirkete göre süzülmez (<see cref="ICompanyShared"/>), başka şirkete faturalama servis kuralıyla 422 olur.
/// Eşzamanlı rezervde sürüm belirteci ikinci isteği reddeder; kalan miktar etkin miktarı aşamaz.
/// </summary>
public sealed class OrderLineBilling : ITenantEntity, ICompanyShared
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; internal set; }

    public Guid OrderId { get; internal set; }

    public Guid OrderLineId { get; internal set; }

    /// <summary>Faturalanan (rezerve edilmiş ya da kesilmiş) toplam miktar; sıfırın altına inmez.</summary>
    public decimal BilledQuantity { get; internal set; }

    public long Version { get; internal set; } = 1;

    public DateTimeOffset UpdatedAt { get; internal set; } = DateTimeOffset.UtcNow;
}
