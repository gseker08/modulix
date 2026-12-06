using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>e-belge sunucu iletileri (ADR-0034 §6); anahtarlar <c>accounting.server.e-document.*</c>, Türkçe metin <c>tr.json</c> ile aynıdır.</summary>
internal static class EDocumentMessages
{
    public static ServerMessage ReadOnly =>
        ServerMessage.Of("accounting.server.e-document.read-only", "e-Belge elle oluşturulamaz, düzenlenemez ve silinemez; fatura kartındaki e-Belge sekmesinden gönderin.");

    public static ServerMessage InvoiceNotFound =>
        ServerMessage.Of("accounting.server.e-document.invoice-not-found", "Satış faturası bulunamadı.");

    public static ServerMessage NotSalesInvoice =>
        ServerMessage.Of("accounting.server.e-document.not-sales-invoice", "Yalnızca satış faturası e-belge olarak gönderilebilir.");

    public static ServerMessage NotIssued =>
        ServerMessage.Of("accounting.server.e-document.not-issued", "Yalnızca kesilmiş fatura e-belge olarak gönderilebilir.");

    public static ServerMessage ReceiverNameMissing =>
        ServerMessage.Of("accounting.server.e-document.receiver-name-missing", "Faturada alıcının ünvanı yok.");

    public static ServerMessage ReceiverTaxNumberInvalid =>
        ServerMessage.Of("accounting.server.e-document.receiver-tax-number-invalid", "Faturada alıcının vergi numarası yok ya da geçersiz (VKN 10, TCKN 11 hane olmalı).");

    public static ServerMessage ExchangeRateMissing =>
        ServerMessage.Of("accounting.server.e-document.exchange-rate-missing", "Dövizli faturada kur yok; e-belge gönderilemez.");

    public static ServerMessage ZeroTaxLine(int line) =>
        ServerMessage.Of("accounting.server.e-document.zero-tax-line", "{0}. kalemin KDV oranı %0; istisna kodu desteği gelene kadar bu fatura e-belge olarak gönderilemez.", line);

    public static ServerMessage ProfileMissing =>
        ServerMessage.Of("accounting.server.e-document.profile-missing", "Bu şirketin e-belge ayarı yok; önce e-Belge ayarlarını doldurun.");

    public static ServerMessage ProviderUnknown =>
        ServerMessage.Of("accounting.server.e-document.provider-unknown", "Seçili e-belge sağlayıcısı bulunamadı.");

    public static ServerMessage ProviderUnavailable =>
        ServerMessage.Of("accounting.server.e-document.provider-unavailable", "e-Belge sağlayıcısına ulaşılamadı; daha sonra yeniden deneyin.");

    public static ServerMessage ActiveExists =>
        ServerMessage.Of("accounting.server.e-document.active-exists", "Bu faturanın etkin bir e-belgesi var; yenisi oluşturulamaz.");

    public static ServerMessage SequenceExhausted =>
        ServerMessage.Of("accounting.server.e-document.sequence-exhausted", "Bu ön ekin yıllık belge numarası sırası doldu; ayarlardan yeni ön ek seçin.");

    public static ServerMessage InvalidTransition =>
        ServerMessage.Of("accounting.server.e-document.invalid-transition", "e-Belgenin durumu bu işleme uygun değil.");

    public static ServerMessage RetryOnlyFailed =>
        ServerMessage.Of("accounting.server.e-document.retry-only-failed", "Yalnızca hata durumundaki e-belge yeniden denenebilir.");

    public static ServerMessage EInvoiceNotCancellable =>
        ServerMessage.Of("accounting.server.e-document.e-invoice-not-cancellable", "Gönderilmiş e-Fatura iptal edilemez; alıcının reddetmesi ya da iade faturası gerekir.");

    public static ServerMessage SendingInProgress =>
        ServerMessage.Of("accounting.server.e-document.sending-in-progress", "Gönderim sürüyor; sonucu belli olunca yeniden deneyin.");

    public static ServerMessage ExistsAtProvider =>
        ServerMessage.Of("accounting.server.e-document.exists-at-provider", "Belge sağlayıcıya ulaşmış görünüyor; geri çekilemez. Durumu güncellemek için yeniden deneyin.");

    public static ServerMessage CancelRefused(string reason) =>
        ServerMessage.Of("accounting.server.e-document.cancel-refused", "Sağlayıcı iptali kabul etmedi: {0}", reason);

    public static ServerMessage ReasonRequired(int min, int max) =>
        ServerMessage.Of("accounting.server.e-document.reason-required", "İptal gerekçesi {0}-{1} karakter olmalı.", min, max);

    public static ServerMessage InvoiceHasEDocument =>
        ServerMessage.Of("accounting.server.e-document.invoice-has-e-document", "Faturanın etkin bir e-belgesi var; önce e-belgeyi iptal edin ya da geri çekin.");

    public static ServerMessage ProfileExists =>
        ServerMessage.Of("accounting.server.e-document.profile-exists", "Bu şirketin e-belge ayarı zaten var.");

    public static ServerMessage ProfileInUse =>
        ServerMessage.Of("accounting.server.e-document.profile-in-use", "Bu şirketten e-belge gönderilmiş; ayar silinemez.");

    public static ServerMessage TaxNumberFormat =>
        ServerMessage.Of("accounting.server.e-document.tax-number-format", "Vergi numarası 10 (VKN) ya da 11 (TCKN) haneli ve yalnızca rakam olmalı.");

    public static ServerMessage PrefixFormat =>
        ServerMessage.Of("accounting.server.e-document.prefix-format", "Ön ek 3 karakter olmalı; yalnızca büyük harf (A-Z) ve rakam içerebilir.");

    public static ServerMessage PrefixSame =>
        ServerMessage.Of("accounting.server.e-document.prefix-same", "e-Arşiv ön eki e-Fatura ön ekinden farklı olmalı.");

    public static ServerMessage AliasRequired =>
        ServerMessage.Of("accounting.server.e-document.alias-required", "e-Fatura mükellefi şirkette gönderici etiketi zorunludur.");

    public static ServerMessage ResultUnknown(int attempts) =>
        ServerMessage.Of("accounting.server.e-document.result-unknown", "Gönderimin sonucu {0} denemede öğrenilemedi. Yeniden deneyin; belge sağlayıcıya ulaşmışsa çoğaltılmaz.", attempts);
}
