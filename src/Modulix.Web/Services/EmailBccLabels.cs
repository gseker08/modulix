using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>E-posta eşitleme (BCC) panelinin istemci mantığı: adres durumunu gösterilecek duruma çevirir.</summary>
public static class EmailBccLabels
{
    /// <summary>Panel durumu: "disabled" (ayar kapalı), "no-mailbox" (kutu tanımsız), "none" (adres yok), "active" (adres var).</summary>
    public static string State(EmailBccAddressStatusDto status) =>
        !status.Enabled ? "disabled"
        : !status.MailboxConfigured ? "no-mailbox"
        : status.HasAddress ? "active"
        : "none";

    /// <summary>Zaman çizelgesindeki BCC iletisinin kayıt türü.</summary>
    public const string EntityKey = "crm.email-bcc-message";

    /// <summary>Gönderen doğrulama sonucunun adı; "Passed" dışındaki her değer "Doğrulanmadı" sayılır.</summary>
    public static string AuthName(string? authState) =>
        Texts.Get(authState == "Passed" ? "crm.email-bcc.auth.passed" : "crm.email-bcc.auth.unverified");

    /// <summary>Doğrulama hapının ton sınıfı (mevcut başarı ve uyarı tonları).</summary>
    public static string AuthBadge(string? authState) => authState == "Passed" ? "stage-won" : "stage-onhold";

    /// <summary>Eşleşmeyen iletinin konusu; boşsa "(konu yok)".</summary>
    public static string Subject(string? subject) =>
        string.IsNullOrWhiteSpace(subject) ? Texts.Get("crm.email-bcc.unmatched.no-subject") : subject;
}
