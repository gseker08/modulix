namespace Modulix.Core.Contracts.Modules;

/// <summary>Bekleyen işin durumu (sistem işleri ekranının "Bekleyen işler" sekmesi). Değerler sabit kodlardır.</summary>
public static class PendingWorkStates
{
    /// <summary>Zamanlanmış, vakti henüz gelmedi.</summary>
    public const string Scheduled = "scheduled";

    /// <summary>Şu anda çalışıyor.</summary>
    public const string Running = "running";

    /// <summary>Vakti geldi ama henüz başlamadı (gecikmiş).</summary>
    public const string Overdue = "overdue";

    /// <summary>Kuyrukta sırasını bekliyor.</summary>
    public const string Queued = "queued";

    /// <summary>Hata verdi, yeniden deneme beklemiyor.</summary>
    public const string Failed = "failed";

    public static IReadOnlyList<string> All { get; } = [Scheduled, Running, Overdue, Queued, Failed];
}

/// <summary>
/// Bekleyen iş özeti: yalnızca sayı ve zaman taşır; kayıt verisi, kimlik ya da ad taşımaz.
/// </summary>
/// <param name="Key">Kararlı kimlik (ör. "crm.bulk-delete").</param>
/// <param name="LabelKey">Çeviri sözlüğü anahtarı (ör. "sysjobs.pending.crm.bulk-delete").</param>
/// <param name="Count">Bekleyen adet.</param>
/// <param name="OldestAt">En eski bekleyenin zamanı (bilinmiyorsa boş).</param>
/// <param name="State">Durum, <see cref="PendingWorkStates"/> değerlerinden biri.</param>
/// <param name="LinkPath">İşin sahibi ekranın yolu (ör. "/yonetim/veri"); durdurma ve iptal orada kendi izniyle yapılır.</param>
public sealed record PendingWorkItem(string Key, string LabelKey, int Count, DateTimeOffset? OldestAt, string State, string LinkPath);

/// <summary>
/// Modülün (ya da çekirdeğin) bekleyen işlerini salt okunur özetleyen sağlayıcı. Oturum firması için çağrılır; yalnızca o firmanın
/// verisini okur. Sağlayıcı modülü firmada kapalıysa toplayıcı çağırmaz.
/// </summary>
public interface IPendingWorkProvider
{
    /// <summary>Sağlayıcının modül anahtarı (çekirdek için "core").</summary>
    string ModuleKey { get; }

    Task<IReadOnlyList<PendingWorkItem>> ListAsync(CancellationToken cancellationToken);
}
