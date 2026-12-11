using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Email;

/// <summary>Firma e-posta yönetimi kural iletileri (ADR-0034 §6). Anahtarlar <c>email.server.*</c>.</summary>
public static class EmailAdminMessages
{
    public static ServerMessage NotFound => ServerMessage.Of("email.server.not-found", "E-posta bulunamadı.");

    public static ServerMessage FromNameInvalid(int maxLength) =>
        ServerMessage.Of("email.server.from-name-invalid", "Gönderen adı en çok {0} karakter olabilir ve satır sonu ya da kontrol karakteri içeremez.", maxLength);

    public static ServerMessage ReplyToInvalid(int maxLength) =>
        ServerMessage.Of("email.server.reply-to-invalid", "Yanıt adresi tek bir geçerli e-posta adresi olmalıdır (en çok {0} karakter; ad ya da ikinci adres içeremez).", maxLength);

    public static ServerMessage Conflict =>
        ServerMessage.Of("email.server.conflict", "E-posta ayarları başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");

    public static ServerMessage RetryNotFailed =>
        ServerMessage.Of("email.server.retry-not-failed", "Yalnızca gönderimi başarısız olan e-posta yeniden gönderilebilir.");

    public static ServerMessage RetryLimit(int limit) =>
        ServerMessage.Of("email.server.retry-limit", "Bu e-posta için elle yeniden gönderme hakkı doldu (en çok {0}).", limit);

    public static ServerMessage ActiveMemberRequired =>
        ServerMessage.Of("email.server.active-member-required", "Destek erişimi ya da salt okunur oturumla e-posta ayarı değiştirilemez ve e-posta yeniden gönderilemez.");

    public static ServerMessage ErrorRejected =>
        ServerMessage.Of("email.server.error.rejected", "Alıcı sunucusu iletiyi reddetti");

    public static ServerMessage ErrorTemporary =>
        ServerMessage.Of("email.server.error.temporary", "Geçici gönderim hatası; sunucuya ulaşılamadı ya da yanıt alınamadı");
}
