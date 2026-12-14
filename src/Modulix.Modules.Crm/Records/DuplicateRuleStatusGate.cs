namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Mükerrer kuralının durum geçişi kapısı: durum (Taslak/Yayında) yalnızca yayınlama ve yayından kaldırma uçlarından değişir. Uç, kilitli
/// işlem içinde kapıyı açar; genel PUT ucu kapalı kapıyla durumu değiştiremez (yayın sınırı ve koşul doğrulaması atlanamaz).
/// İstemci bu kapıyı açamaz: servis kodu dışında hiçbir yerden erişilmez.
/// </summary>
internal sealed class DuplicateRuleStatusGate
{
    public bool IsOpen { get; private set; }

    public IDisposable Open()
    {
        IsOpen = true;
        return new Closer(this);
    }

    private sealed class Closer(DuplicateRuleStatusGate gate) : IDisposable
    {
        public void Dispose() => gate.IsOpen = false;
    }
}
