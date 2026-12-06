using System.Collections.Concurrent;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>Alıcının e-Fatura kaydı: kayıtlıysa posta kutusu etiketiyle.</summary>
public sealed record TaxpayerLookup(bool IsEInvoiceUser, string? Alias);

/// <summary>Sağlayıcıya gönderilen belge. İçerik imzasız UBL-TR'dir; iç alanlar ve fatura kimliği sağlayıcıya gitmez.</summary>
public sealed record EDocumentSendRequest(
    Guid Ettn, string Number, string Kind, string ProfileId, string Xml, string SenderTaxNumber, string? SenderAlias, string ReceiverTaxNumber, string? ReceiverAlias);

/// <summary>Gönderimin kesin sonucu: kabul (sağlayıcı referansıyla) ya da ret (nedeniyle). Belirsiz sonuç istisnadır.</summary>
public sealed record EDocumentSendResult(bool Accepted, string? ProviderReference, string? Error)
{
    public static EDocumentSendResult Ok(string providerReference) => new(true, providerReference, null);

    public static EDocumentSendResult Refused(string error) => new(false, null, error);
}

/// <summary>Belgenin sağlayıcıdaki durumu.</summary>
public enum EDocumentProviderState
{
    /// <summary>Sağlayıcı bu ETTN'yi tanımıyor: belge ulaşmamıştır, yeniden göndermek güvenlidir.</summary>
    NotFound = 0,

    /// <summary>Sağlayıcı belgeyi aldı, GİB'e iletim bekliyor.</summary>
    Received = 1,

    Delivered = 2,

    Accepted = 3,

    Rejected = 4,

    Cancelled = 5,
}

public sealed record EDocumentStatusResult(EDocumentProviderState State, string? Message = null);

/// <summary>
/// e-belge sağlayıcısı (özel entegratör bağdaştırıcısı; değiştirilebilir, ADR-0065). Gerçek bir entegratör eklemek bu arayüzü uygulamak ve
/// sağlayıcıyı kaydetmektir; muhasebe modülü entegratöre özgü bir şey bilmez. İmzalama ve GİB'e iletim sağlayıcının işidir.
/// <para>
/// Sözleşme: yöntemler yalnızca <b>kesin</b> sonucu döndürür. Sonucu bilinmeyen çağrı (zaman aşımı, bağlantı kopması, beklenmeyen yanıt)
/// istisna fırlatır; çağıran bunu "belirsiz" sayar ve aynı belgeyi körlemesine yeniden göndermez, önce <see cref="GetStatusAsync"/> ile sorar.
/// <see cref="SendAsync"/> aynı ETTN ile ikinci kez çağrılırsa belgeyi çoğaltmamalıdır.
/// </para>
/// </summary>
public interface IEDocumentProvider
{
    /// <summary>Ayarda ve belgede saklanan küçük harfli ad (ör. "simulation").</summary>
    string Name { get; }

    string DisplayName { get; }

    /// <summary>Test simülasyonu mu? Doğruysa belge hiçbir hukuki değer taşımaz ve ekranlarda böyle gösterilir.</summary>
    bool IsSimulation { get; }

    Task<TaxpayerLookup> LookupTaxpayerAsync(string taxNumber, CancellationToken cancellationToken);

    Task<EDocumentSendResult> SendAsync(EDocumentSendRequest request, CancellationToken cancellationToken);

    Task<EDocumentStatusResult> GetStatusAsync(Guid ettn, string kind, CancellationToken cancellationToken);

    /// <summary>e-Arşiv belgesini sağlayıcıda iptal eder; e-Fatura iptal edilmez. Dönen değer: iptal edildi mi (edilemediyse neden).</summary>
    Task<EDocumentSendResult> CancelArchiveAsync(Guid ettn, string reason, CancellationToken cancellationToken);
}

/// <summary>Kayıtlı sağlayıcılar (adla bulunur).</summary>
public interface IEDocumentProviders
{
    IReadOnlyList<IEDocumentProvider> All { get; }

    IEDocumentProvider? Find(string? name);
}

internal sealed class EDocumentProviders(IEnumerable<IEDocumentProvider> providers) : IEDocumentProviders
{
    private readonly IReadOnlyList<IEDocumentProvider> all = [.. providers];

    public IReadOnlyList<IEDocumentProvider> All => all;

    public IEDocumentProvider? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : all.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Test simülasyonu: ağ çağrısı yapmaz, GİB'e ya da bir entegratöre hiçbir şey göndermez. <b>Gerçek bir entegrasyon değildir</b>; ürettiği
/// sonuçların hukuki değeri yoktur. Belgeler süreç belleğinde tutulur (uygulama yeniden başlayınca unutulur; unutulan belge "bulunamadı" olur
/// ve yeniden gönderilir). Davranış alıcının vergi numarasına göre belirlidir, böylece her akış denenebilir:
/// <list type="bullet">
///   <item>Mükellef sorgusu: 10 haneli (VKN) ve son hanesi çift olan alıcı e-Fatura kullanıcısıdır; diğerleri değildir (e-Arşiv).</item>
///   <item>Numara <c>99</c> ile bitiyorsa sağlayıcı gönderimi kesin olarak reddeder.</item>
///   <item><c>98</c> ile bitiyorsa belge alınır ama yanıt gelmez (zaman aşımı): durum sorgusu belgeyi bulur.</item>
///   <item><c>97</c> ile bitiyorsa belge alınmaz ve yanıt gelmez: durum sorgusu "bulunamadı" döner.</item>
///   <item><c>96</c> ile bitiyorsa belge alınır, GİB reddeder.</item>
///   <item>Diğerleri: gönderim başarılı; ilk durum sorgusunda "GİB'e ulaştı", sonrakinde "kabul edildi".</item>
/// </list>
/// </summary>
public sealed class SimulationEDocumentProvider : IEDocumentProvider
{
    public const string ProviderName = "simulation";

    public const string ReceiverAlias = "urn:mail:defaultpk@simulasyon.modulix";

    private sealed record Entry(EDocumentProviderState State, bool WillReject);

    private readonly ConcurrentDictionary<Guid, Entry> documents = new();

    public string Name => ProviderName;

    public string DisplayName => "Simülasyon (test)";

    public bool IsSimulation => true;

    public Task<TaxpayerLookup> LookupTaxpayerAsync(string taxNumber, CancellationToken cancellationToken)
    {
        bool registered = taxNumber.Length == 10 && (taxNumber[^1] - '0') % 2 == 0;
        return Task.FromResult(new TaxpayerLookup(registered, registered ? ReceiverAlias : null));
    }

    public Task<EDocumentSendResult> SendAsync(EDocumentSendRequest request, CancellationToken cancellationToken)
    {
        string receiver = request.ReceiverTaxNumber;
        if (receiver.EndsWith("99", StringComparison.Ordinal))
        {
            return Task.FromResult(EDocumentSendResult.Refused("Simülasyon: sağlayıcı belgeyi reddetti (alıcı numarası 99 ile bitiyor)."));
        }

        if (receiver.EndsWith("97", StringComparison.Ordinal))
        {
            throw new TimeoutException("Simülasyon: sağlayıcı yanıt vermedi, belge alınmadı.");
        }

        // Aynı ETTN ikinci kez gelirse belge çoğalmaz: var olan kayıt korunur.
        documents.TryAdd(request.Ettn, new Entry(EDocumentProviderState.Received, WillReject: receiver.EndsWith("96", StringComparison.Ordinal)));
        if (receiver.EndsWith("98", StringComparison.Ordinal))
        {
            throw new TimeoutException("Simülasyon: sağlayıcı yanıt vermedi, belge alınmış olabilir.");
        }

        return Task.FromResult(EDocumentSendResult.Ok("SIM-" + request.Ettn.ToString("N")[..12].ToUpperInvariant()));
    }

    public Task<EDocumentStatusResult> GetStatusAsync(Guid ettn, string kind, CancellationToken cancellationToken)
    {
        if (!documents.TryGetValue(ettn, out Entry? entry))
        {
            return Task.FromResult(new EDocumentStatusResult(EDocumentProviderState.NotFound));
        }

        // Her sorgu belgeyi bir adım ilerletir: alındı → GİB'e ulaştı → kabul (ya da ret).
        Entry next = entry.State switch
        {
            EDocumentProviderState.Received => entry with { State = EDocumentProviderState.Delivered },
            EDocumentProviderState.Delivered => entry with { State = entry.WillReject ? EDocumentProviderState.Rejected : EDocumentProviderState.Accepted },
            _ => entry,
        };
        documents[ettn] = next;
        string? message = next.State == EDocumentProviderState.Rejected ? "Simülasyon: GİB belgeyi reddetti (alıcı numarası 96 ile bitiyor)." : null;
        return Task.FromResult(new EDocumentStatusResult(next.State, message));
    }

    public Task<EDocumentSendResult> CancelArchiveAsync(Guid ettn, string reason, CancellationToken cancellationToken)
    {
        if (!documents.TryGetValue(ettn, out Entry? entry))
        {
            return Task.FromResult(EDocumentSendResult.Refused("Simülasyon: belge sağlayıcıda bulunamadı."));
        }

        documents[ettn] = entry with { State = EDocumentProviderState.Cancelled };
        return Task.FromResult(EDocumentSendResult.Ok("SIM-IPTAL"));
    }
}
