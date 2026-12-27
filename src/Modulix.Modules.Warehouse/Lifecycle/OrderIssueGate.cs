namespace Modulix.Modules.Warehouse.Lifecycle;

/// <summary>Hareketin bağlanacağı sipariş, teslimat ve sipariş kalemi.</summary>
internal sealed record OrderIssueLink(Guid OrderId, Guid DeliveryId, Guid OrderLineId);

/// <summary>
/// Sipariş bağı kapısı: bağ alanlarını yalnızca teslimattan çıkış yazar (K10). Köprü kapıyı açar, kayıt boru hattından hareketi oluşturur,
/// kapıyı kapatır; kapalıyken oluşturulan hareket bağsızdır.
/// </summary>
internal sealed class OrderIssueGate
{
    public OrderIssueLink? Link { get; private set; }

    public IDisposable Open(OrderIssueLink link)
    {
        Link = link;
        return new Closer(this);
    }

    private sealed class Closer(OrderIssueGate gate) : IDisposable
    {
        public void Dispose() => gate.Link = null;
    }
}
