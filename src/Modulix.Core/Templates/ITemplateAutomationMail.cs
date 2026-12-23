using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Templates;

/// <param name="Record">Kayıt, <b>alıcının</b> yetkisiyle okunmuştur: göremediği alan kayıtta yoktur ve şablonda boş kalır.</param>
/// <param name="Language">Kuralda seçilen dil; boşsa alıcının dili.</param>
/// <param name="ReferenceSeed">Tekrar göndermemek için aynı etkiyi tanımlayan metin (alıcı ayrıca eklenir).</param>
public sealed record TemplateAutomationMail(
    Guid TemplateId, RecordRef Target, NotificationRecipient Recipient, RecordData Record, string? Language, string ReferenceSeed, bool DryRun);

/// <summary>
/// Otomasyonun şablonla e-posta yolu (ADR-0066 dilim d2): oturum ve gönderen yoktur. Yalnızca <b>kuruluş</b> kapsamlı etkin şablon okunur; kişisel ve
/// ekip şablonu bu yolda hiç sorgulanmaz. Gönderen adı firma adı, gönderen e-postası boş, imza kuruluş imzasıdır.
/// </summary>
public interface ITemplateAutomationMail
{
    /// <summary>Yayın denetimi: şablon bu kayıt türünün kuralında kullanılamıyorsa iletisi, kullanılabiliyorsa null.</summary>
    Task<string?> CheckAsync(Guid templateId, string entityKey, CancellationToken cancellationToken);

    /// <summary>Şablonu kayıtla doldurup alıcıya kuyruğa yazar; aynı <see cref="TemplateAutomationMail.ReferenceSeed"/> ve alıcıya bir kez.</summary>
    Task<AutomationActionResult> SendAsync(TemplateAutomationMail mail, CancellationToken cancellationToken);
}
