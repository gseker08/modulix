namespace Modulix.Shared.Accounting;

/// <summary>e-belge gönderim isteği (dilim 7): kesilmiş satış faturası ve (e-Fatura için) senaryo; senaryo verilmezse şirket ayarındaki varsayılan.</summary>
public sealed record SendEDocumentRequest(Guid InvoiceId, string? Scenario = null);

/// <summary>
/// Gönderim önizlemesi (yazmaz): alıcının mükellef sorgusuna göre düzenlenecek belge türü, senaryo ve sağlayıcı. <c>Problems</c> doluysa
/// fatura bu haliyle gönderilemez.
/// </summary>
public sealed record EDocumentPreviewDto(
    Guid InvoiceId, string? Kind, string? Scenario, string? ReceiverName, string? ReceiverTaxNumber, string? ReceiverAlias, string? Provider,
    string? ProviderDisplayName, bool IsSimulation, IReadOnlyList<string> Problems);

/// <summary>e-belge üzerinde eylem (yeniden dene): kaydın sürümü eşzamanlı değişikliği yakalar.</summary>
public sealed record EDocumentActionRequest(long Version);

/// <summary>e-belge iptali ya da geri çekme: gerekçe zorunludur.</summary>
public sealed record CancelEDocumentRequest(long Version, string? Reason);

/// <summary>Seçilebilir e-belge sağlayıcısı (ayar ekranı).</summary>
public sealed record EDocumentProviderDto(string Name, string DisplayName, bool IsSimulation);
