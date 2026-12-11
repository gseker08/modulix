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

    public static ServerMessage SmtpHostInvalid =>
        ServerMessage.Of("email.server.smtp.host-invalid", "Sunucu adı geçerli ve tam nitelikli bir alan adı ya da genel bir IP adresi olmalıdır (şema, yol, boşluk, yerel ad ve özel ağ adresi kabul edilmez).");

    public static ServerMessage SmtpPortInvalid(string ports) =>
        ServerMessage.Of("email.server.smtp.port-invalid", "Bağlantı noktası {0} değerlerinden biri olmalıdır.", ports);

    public static ServerMessage SmtpSecurityInvalid =>
        ServerMessage.Of("email.server.smtp.security-invalid", "Bağlantı güvenliği STARTTLS ya da SSL olmalıdır.");

    public static ServerMessage SmtpFromInvalid(int maxLength) =>
        ServerMessage.Of("email.server.smtp.from-invalid", "Gönderen adresi tek bir geçerli e-posta adresi olmalıdır (en çok {0} karakter; ad ya da ikinci adres içeremez).", maxLength);

    public static ServerMessage SmtpFromPlatformDomain =>
        ServerMessage.Of("email.server.smtp.from-platform-domain", "Gönderen adresi platformun kendi alan adını kullanamaz; kendi alan adınızdan bir adres girin.");

    public static ServerMessage SmtpUserNameInvalid(int maxLength) =>
        ServerMessage.Of("email.server.smtp.username-invalid", "Kullanıcı adı en çok {0} karakter olabilir ve kontrol karakteri içeremez.", maxLength);

    public static ServerMessage SmtpPasswordInvalid(int maxLength) =>
        ServerMessage.Of("email.server.smtp.password-invalid", "Parola en çok {0} karakter olabilir ve kontrol karakteri içeremez.", maxLength);

    public static ServerMessage SmtpTestRequired =>
        ServerMessage.Of("email.server.smtp.test-required", "Kayıtlı bilgilerle başarılı bir sınama yapılmadan kendi sunucunuz etkinleştirilemez; önce kaydedin ve sınayın.");

    public static ServerMessage SmtpTestNoAddress =>
        ServerMessage.Of("email.server.smtp.test-no-address", "Sınama e-postası hesabınızın adresine gönderilir; hesabınızda e-posta adresi yok.");

    public static ServerMessage SmtpTestRateLimited(int perMinute, int perHour) =>
        ServerMessage.Of("email.server.smtp.test-rate-limited", "Çok fazla sınama yapıldı (dakikada en çok {0}, saatte en çok {1}); biraz bekleyip tekrar deneyin.", perMinute, perHour);

    public static ServerMessage SmtpTestErrorResolve =>
        ServerMessage.Of("email.server.smtp.test-error.resolve", "Sunucu adı çözülemedi; adı kontrol edin.");

    public static ServerMessage SmtpTestErrorConnect =>
        ServerMessage.Of("email.server.smtp.test-error.connect", "Sunucuya bağlanılamadı ya da sunucu zamanında yanıt vermedi; sunucu adını ve bağlantı noktasını kontrol edin.");

    public static ServerMessage SmtpTestErrorTls =>
        ServerMessage.Of("email.server.smtp.test-error.tls", "Güvenli bağlantı kurulamadı; şifreleme türünü ve sunucunun sertifikasını kontrol edin.");

    public static ServerMessage SmtpTestErrorAuthentication =>
        ServerMessage.Of("email.server.smtp.test-error.authentication", "Sunucu kullanıcı adını ya da parolayı kabul etmedi.");

    public static ServerMessage SmtpTestErrorRejected =>
        ServerMessage.Of("email.server.smtp.test-error.rejected", "Sunucu iletiyi ya da gönderen adresini reddetti.");

    public static ServerMessage SmtpTestErrorOther =>
        ServerMessage.Of("email.server.smtp.test-error.other", "Sunucuyla iletişim sırasında beklenmeyen bir hata oluştu.");

    public static ServerMessage SmtpNotConfigured =>
        ServerMessage.Of("email.server.smtp.not-configured", "Önce sunucu bilgilerini kaydedin.");

    public static ServerMessage SmtpTestSubject =>
        ServerMessage.Of("email.server.smtp.test-subject", "Modulix e-posta sunucusu sınaması");

    public static ServerMessage SmtpTestBody =>
        ServerMessage.Of("email.server.smtp.test-body", "Bu ileti, firmanızın kendi e-posta sunucusu ayarlarını sınamak için gönderildi. Bu iletiyi aldıysanız bağlantı çalışıyor.");

    public static ServerMessage MailboxNotFound =>
        ServerMessage.Of("email.server.mailbox.not-found", "Posta kutusu bulunamadı.");

    public static ServerMessage MailboxNameInvalid(int maxLength) =>
        ServerMessage.Of("email.server.mailbox.name-invalid", "Posta kutusu adı boş olamaz, en çok {0} karakter olabilir ve kontrol karakteri içeremez.", maxLength);

    public static ServerMessage MailboxAddressInvalid(int maxLength) =>
        ServerMessage.Of("email.server.mailbox.address-invalid", "Posta kutusu adresi tek bir geçerli e-posta adresi olmalıdır (en çok {0} karakter; ad ya da ikinci adres içeremez).", maxLength);

    public static ServerMessage MailboxPasswordRequired =>
        ServerMessage.Of("email.server.mailbox.password-required", "Yeni posta kutusu için parola girin.");

    public static ServerMessage MailboxTargetInvalid(int maxLength) =>
        ServerMessage.Of("email.server.mailbox.target-invalid", "Hedef boş olamaz ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage MailboxTargetOptionsInvalid(int maxLength) =>
        ServerMessage.Of("email.server.mailbox.target-options-invalid", "Hedef seçenekleri en çok {0} karakterlik geçerli bir JSON olmalıdır.", maxLength);

    public static ServerMessage MailboxResponsibleInvalid =>
        ServerMessage.Of("email.server.mailbox.responsible-invalid", "Sorumlu, bu firmanın etkin bir üyesi olmalıdır (destek erişimi sorumlu olamaz).");

    public static ServerMessage MailboxLimit(int limit) =>
        ServerMessage.Of("email.server.mailbox.limit", "Bir firma en çok {0} posta kutusu tanımlayabilir.", limit);

    public static ServerMessage MailboxDuplicate =>
        ServerMessage.Of("email.server.mailbox.duplicate", "Bu adres ve sunucu için posta kutusu zaten tanımlı.");

    public static ServerMessage MailboxTestRequired =>
        ServerMessage.Of("email.server.mailbox.test-required", "Kayıtlı bilgilerle başarılı bir sınama yapılmadan posta kutusu etkinleştirilemez; önce kaydedin ve sınayın.");

    public static ServerMessage MailboxConflict =>
        ServerMessage.Of("email.server.mailbox.conflict", "Posta kutusu başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
}
