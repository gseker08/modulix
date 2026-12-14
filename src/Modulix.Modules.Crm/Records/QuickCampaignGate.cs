namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Hızlı kampanya kapısı (istek ömürlü), <see cref="LeadWorkflowGate"/> ile aynı kalıp: kampanya ve hedef kayıtları genel kayıt uçlarından
/// yazılamaz; yalnızca <c>QuickCampaignRunner</c> kapıyı <c>crm.quick-campaigns.run</c> iziyle açarak boru hattı üzerinden yazar. İstemci
/// bu kapıyı açamaz: servis kodu dışında hiçbir yerden erişilmez.
/// </summary>
internal sealed class QuickCampaignGate
{
    /// <summary>Kapı açıksa yazmanın gerektirdiği izin; kapalıysa null.</summary>
    public string? Permission { get; private set; }

    public bool IsOpen => Permission is not null;

    public IDisposable Open(string permission)
    {
        Permission = permission;
        return new Closer(this);
    }

    private sealed class Closer(QuickCampaignGate gate) : IDisposable
    {
        public void Dispose() => gate.Permission = null;
    }
}
