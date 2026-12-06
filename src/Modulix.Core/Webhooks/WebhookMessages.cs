using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Webhooks;

/// <summary>
/// Giden webhook yönetiminin kural iletileri (ADR-0034 §6, dilim 30). Anahtarlar <c>webhooks.server.*</c>; Türkçe metin
/// <c>tr.json</c>'daki kalıpla aynıdır (birim testle denetlenir) ve HTTP sınırında isteğin diline çevrilir. Teslim kaydına yazılan
/// adres hatası veri olduğundan Türkçe kaynak metin kalır.
/// </summary>
public static class WebhookMessages
{
    public static ServerMessage TooManyEndpoints(int max) =>
        ServerMessage.Of("webhooks.server.too-many-endpoints", "Firma başına en çok {0} webhook tanımlanabilir.", max);

    public static ServerMessage Disabled =>
        ServerMessage.Of("webhooks.server.disabled", "Webhook kapalı; yeniden göndermek için önce etkinleştirin.");

    public static ServerMessage NotRetryable =>
        ServerMessage.Of("webhooks.server.not-retryable", "Yalnızca başarısız ya da iptal edilmiş teslim yeniden gönderilebilir.");

    public static ServerMessage NameInvalid(int maxLength) =>
        ServerMessage.Of("webhooks.server.name-invalid", "Ad zorunludur ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage EventRequired => ServerMessage.Of("webhooks.server.event-required", "En az bir olay seçilmeli.");

    public static ServerMessage EventUnknown(string eventType) =>
        ServerMessage.Of("webhooks.server.event-unknown", "Bilinmeyen ya da firmada açık olmayan olay: {0}.", eventType);

    public static ServerMessage TooManyEvents => ServerMessage.Of("webhooks.server.too-many-events", "Çok fazla olay seçildi.");

    public static ServerMessage FieldUnknown(string eventType, string field) =>
        ServerMessage.Of("webhooks.server.field-unknown", "{0} olayında böyle bir alan yok: {1}.", eventType, field);

    public static ServerMessage FieldRequired(string eventType) =>
        ServerMessage.Of("webhooks.server.field-required", "{0} olayı için en az bir alan seçilmeli.", eventType);

    public static ServerMessage FieldSelectionTooLong => ServerMessage.Of("webhooks.server.field-selection-too-long", "Alan seçimi çok uzun.");

    public static ServerMessage Conflict =>
        ServerMessage.Of("webhooks.server.conflict", "Webhook başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");

    public static ServerMessage DeleteVersionRequired =>
        ServerMessage.Of("webhooks.server.delete-version-required", "Silmek için sürüm (version) gerekli.");

    public static ServerMessage RotateVersionRequired =>
        ServerMessage.Of("webhooks.server.rotate-version-required", "Sırrı yenilemek için sürüm (version) gerekli.");

    public static ServerMessage UrlRequired => ServerMessage.Of("webhooks.server.url.required", "Adres zorunludur.");

    public static ServerMessage UrlTooLong(int maxLength) =>
        ServerMessage.Of("webhooks.server.url.too-long", "Adres en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage UrlInvalid => ServerMessage.Of("webhooks.server.url.invalid", "Adres geçerli bir URL olmalı.");

    public static ServerMessage UrlNotHttps => ServerMessage.Of("webhooks.server.url.not-https", "Adres https:// ile başlamalı.");

    public static ServerMessage UrlUserInfo => ServerMessage.Of("webhooks.server.url.user-info", "Adreste kullanıcı adı ya da şifre olamaz.");

    public static ServerMessage UrlFragment => ServerMessage.Of("webhooks.server.url.fragment", "Adreste # ile başlayan bölüm olamaz.");

    public static ServerMessage UrlPort => ServerMessage.Of("webhooks.server.url.port", "Port 443 ya da 1024 ve üstü olmalı.");

    public static ServerMessage UrlLocalHost => ServerMessage.Of("webhooks.server.url.local-host", "Yerel ağ adresine gönderim yapılamaz.");

    public static ServerMessage UrlPrivateAddress =>
        ServerMessage.Of("webhooks.server.url.private-address", "Yerel ya da özel ağ adresine gönderim yapılamaz.");

    public static ServerMessage UrlNotQualified => ServerMessage.Of("webhooks.server.url.not-qualified", "Adres tam bir alan adı içermeli.");
}
