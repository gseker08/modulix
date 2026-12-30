namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Randevu yazma kapısı: randevuyu yalnızca modül uçları yazar (çakışma denetimi rampa kilidi altında yapılır). Uç kapıyı açar, kayıt boru
/// hattından oluşturur ya da günceller, kapıyı kapatır; kapalıyken (genel kayıt uçları, içe aktarma, toplu güncelleme) depo yazmayı reddeder.
/// Durum geçişinde hedef durum kapıyla taşınır: istemcinin gönderdiği değerlerle durum değiştirilemez.
/// </summary>
internal sealed class DockAppointmentGate
{
    public bool IsOpen { get; private set; }

    /// <summary>Durum geçişinin hedefi; oluşturma ve düzenlemede boştur.</summary>
    public string? Target { get; private set; }

    public IDisposable Open(string? target = null)
    {
        IsOpen = true;
        Target = target;
        return new Closer(this);
    }

    private sealed class Closer(DockAppointmentGate gate) : IDisposable
    {
        public void Dispose()
        {
            gate.IsOpen = false;
            gate.Target = null;
        }
    }
}
