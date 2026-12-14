using Modulix.Shared.Email;

namespace Modulix.Web.Services;

/// <summary>E-posta yönetim ekranının (ADR-0067) etiketleri ve saf yardımcıları: gönderim durumu, görünüm anahtarları, yeniden deneme görünürlüğü.</summary>
public static class EmailAdminText
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";

    public const string ViewAll = "all";
    public const string ViewPending = "pending";
    public const string ViewFailed = "failed";

    /// <summary>Sunucunun tanıdığı görünüm anahtarları (<c>view</c> sorgu parametresi).</summary>
    public static IReadOnlyList<string> Views { get; } = [ViewAll, ViewPending, ViewFailed];

    public static string ViewLabel(string view) => Texts.GetOr("emailadmin.view." + view, view);

    /// <summary>Bilinmeyen görünüm anahtarı "Tümü"ne düşer.</summary>
    public static string NormalizeView(string? view) => view is not null && Views.Contains(view) ? view : ViewAll;

    public static string StatusLabel(string status) => Texts.GetOr("emailadmin.status." + status, status);

    /// <summary>Durum rozetinin tonu (mevcut <c>badge stage-*</c> sınıfları): Gönderildi başarı, Başarısız tehlike, diğeri nötr.</summary>
    public static string StatusBadge(string status) => status switch
    {
        Sent => "stage-won",
        Failed => "stage-lost",
        _ => "stage-open",
    };

    /// <summary>Yeniden deneme düğmesi yalnız sunucu "denenebilir" dediğinde ve yönetim izni varken görünür (sunucu da denetler).</summary>
    public static bool ShowRetry(bool canRetry, bool canManage) => canRetry && canManage;

    /// <summary>Kaynak sütunu: boşsa tire.</summary>
    public static string SourceLabel(string? reference) => string.IsNullOrWhiteSpace(reference) ? "—" : reference.Trim();

    /// <summary>Alıcı satırının üst metni: ad varsa ad, yoksa adres.</summary>
    public static string RecipientName(string? name, string address) => string.IsNullOrWhiteSpace(name) ? address : name.Trim();

    /// <summary>Başarısız kayıt sayısı sıfırdan büyükse özet kartı "Kayıtları göster" bağlantısını çıkarır.</summary>
    public static bool ShowFailedLink(int failed) => failed > 0;

    /// <summary>Boş ad/adres alanı sunucuya null gider (ayar temizlenir).</summary>
    public static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public const string SmtpStateOk = "Ok";
    public const string SmtpStateError = "Error";

    /// <summary>Kayıtlı ayarda sunucu adı varsa firma kendi sunucusunu kullanıyor sayılır (seçenek "kendi" olarak açılır).</summary>
    public static bool UsesOwnServer(SmtpSettingsDto? dto) => dto is not null && !string.IsNullOrWhiteSpace(dto.Host);

    /// <summary>Etkinleştir yalnız kayıt varken, etkin değilken ve sınama güncelken açıktır (sunucu da 409 verir).</summary>
    public static bool CanEnable(SmtpSettingsDto? dto) => UsesOwnServer(dto) && !dto!.Enabled && !dto.NeedsTest;

    /// <summary>Etkinse ya da kayıt varsa devre dışı bırakılabilir durum: yalnız etkin ayar.</summary>
    public static bool CanDisable(SmtpSettingsDto? dto) => dto is { Enabled: true };

    /// <summary>Durum anahtarı: ok, error, needstest, disabled, none.</summary>
    public static string SmtpStatusKey(SmtpSettingsDto? dto)
    {
        if (!UsesOwnServer(dto))
        {
            return "none";
        }

        if (dto!.State == SmtpStateError)
        {
            return "error";
        }

        if (dto.Enabled && dto.State == SmtpStateOk)
        {
            return "ok";
        }

        if (dto.NeedsTest)
        {
            return "needstest";
        }

        return dto.Enabled ? "ok" : "disabled";
    }

    public static string SmtpStatusLabel(SmtpSettingsDto? dto) => Texts.GetOr("emailadmin.smtp.status." + SmtpStatusKey(dto), SmtpStatusKey(dto));

    /// <summary>Durum rozetinin tonu: çalışıyor başarı, hata tehlike, diğeri nötr.</summary>
    public static string SmtpStatusBadge(SmtpSettingsDto? dto) => SmtpStatusKey(dto) switch
    {
        "ok" => "stage-won",
        "error" => "stage-lost",
        _ => "stage-open",
    };

    public const string MailboxDraft = "Draft";
    public const string MailboxActive = "Active";
    public const string MailboxDisabled = "Disabled";
    public const string MailboxError = "Error";

    /// <summary>Hedef listesi boşken (alıcı işi henüz yok) sunucuya gönderilen varsayılan hedef anahtarı.</summary>
    public const string DefaultMailboxTarget = "support.ticket";

    public static string MailboxStatusLabel(string state) => Texts.GetOr("emailadmin.mailbox.status." + state, state);

    /// <summary>Alıcı işinin son hata türü (sunucunun yazdığı sınıf) için kısa açıklama; bilinmeyen tür genel iletiye düşer.</summary>
    public static string MailboxErrorLabel(string kind) => Texts.GetOr("emailadmin.mailbox.error." + kind, Texts.Get("emailadmin.mailbox.error.Other"));

    /// <summary>Posta kutusu durum tonu: Etkin başarı, Hata tehlike, Taslak ve Devre dışı nötr.</summary>
    public static string MailboxStatusBadge(string state) => state switch
    {
        MailboxActive => "stage-won",
        MailboxError => "stage-lost",
        _ => "stage-open",
    };

    /// <summary>Etkinleştir yalnız etkin değilken ve kayıtlı bilgilerle güncel sınama varken açıktır (sunucu da 409 verir).</summary>
    public static bool CanEnableMailbox(InboundMailboxDto? dto) => dto is not null && dto.State != MailboxActive && !dto.NeedsTest;

    public static bool CanDisableMailbox(InboundMailboxDto? dto) => dto is not null && dto.State == MailboxActive;

    /// <summary>Hedef seçeneği yoksa seçici yerine bilgi gösterilir ve varsayılan hedef gönderilir; varsa seçili (ya da ilk) anahtar.</summary>
    public static string ResolveMailboxTarget(string? chosen, IReadOnlyList<InboundMailboxTargetDto> targets) =>
        targets.Count == 0 ? DefaultMailboxTarget : targets.Any(t => t.Key == chosen) ? chosen! : targets[0].Key;
}
