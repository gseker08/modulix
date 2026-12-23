using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Email;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// Otomasyonun şablonla e-posta yolu (<see cref="ITemplateAutomationMail"/>, ADR-0066 dilim d2). Görünürlük sorgusu (<c>VisibleAsync</c>) kullanılmaz:
/// oturum yoktur ve yalnızca kuruluş kapsamlı şablon okunur.
/// </summary>
internal sealed partial class TemplateAdministration : ITemplateAutomationMail
{
    private const string AutomationReferencePrefix = "core.tmpl-auto:";

    /// <summary>Firma başına saatte en çok kural e-postası; aşılırsa adım bekler (yanlış kurulmuş kural kuyruğu doldurmasın).</summary>
    private const int AutomationEmailPerHour = 500;

    private static readonly TimeSpan AutomationLimitDelay = TimeSpan.FromMinutes(15);

    public async Task<string?> CheckAsync(Guid templateId, string entityKey, CancellationToken cancellationToken) =>
        (await FindOrganizationTemplateAsync(templateId, entityKey, cancellationToken)).Problem;

    public async Task<AutomationActionResult> SendAsync(TemplateAutomationMail mail, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        // Alıcı listesi süresi dolmamış destek üyeliğini de döndürür; kural e-postası yalnızca etkin üyeye gider.
        if (!await db.Memberships.AsNoTracking().AnyAsync(
            m => m.TenantId == tenant.TenantId && m.UserId == mail.Recipient.UserId && m.Status == MembershipStatus.Active, cancellationToken))
        {
            return new AutomationActionResult(AutomationActionStatus.Failed, "Alıcı bu firmanın etkin üyesi değil; e-posta gönderilmedi.");
        }

        (EmailTemplate? template, string? problem) = await FindOrganizationTemplateAsync(mail.TemplateId, mail.Target.EntityKey, cancellationToken);
        if (template is null)
        {
            return new AutomationActionResult(AutomationActionStatus.Failed, $"{problem} E-posta gönderilmedi.");
        }

        if (modules.FindAutomationEntity(mail.Target.EntityKey) is not { } entity
            || !await license.AllowsAsync(tenant.TenantId, entity.ModuleKey, write: true, cancellationToken))
        {
            return new AutomationActionResult(AutomationActionStatus.Skipped, "Kayıt türünün modülü kapalı ya da salt okunur; e-posta gönderilmedi.");
        }

        string name = mail.Recipient.DisplayName;
        string reference = AutomationReferencePrefix
            + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{mail.ReferenceSeed}|{mail.Recipient.UserId:N}")));
        // EmailMessages platform tablosudur (RLS dışı): tenant süzgeci açık yazılır.
        if (await db.EmailMessages.AsNoTracking().AnyAsync(e => e.TenantId == tenant.TenantId && e.Reference == reference, cancellationToken))
        {
            return new AutomationActionResult(AutomationActionStatus.Skipped, $"{name} kişisine bu kayıt için e-posta zaten gönderilmiş.");
        }

        List<EmailTemplateText> texts = await db.EmailTemplateTexts.AsNoTracking()
            .Where(t => t.TemplateId == template.Id && t.Subject != string.Empty && t.BodyHtml != string.Empty).ToListAsync(cancellationToken);
        string requested = mail.Language ?? (await languages.ForUserAsync(mail.Recipient.UserId, cancellationToken)).Language;
        string tenantDefault = await settings.GetValueAsync(CoreModule.SettingKeys.Language, cancellationToken);
        string? language = TemplateRules.ChooseLanguage(requested, tenantDefault, [.. texts.Select(t => t.Language)]);
        if (language is null || texts.SingleOrDefault(t => t.Language == language) is not { } text)
        {
            return new AutomationActionResult(AutomationActionStatus.Failed, "Şablonda konu ve gövde yok; e-posta gönderilmedi.");
        }

        if (mail.DryRun)
        {
            return new AutomationActionResult(AutomationActionStatus.Planned, $"{name} kişisine \"{template.Name}\" şablonuyla e-posta gidecek.");
        }

        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset since = now.AddHours(-1);
        int sent = await db.EmailMessages.AsNoTracking().CountAsync(
            e => e.TenantId == tenant.TenantId && e.Reference != null && e.Reference.StartsWith(AutomationReferencePrefix) && e.CreatedAt > since,
            cancellationToken);
        if (sent >= AutomationEmailPerHour)
        {
            return new AutomationActionResult(AutomationActionStatus.Waiting, "Saatlik kural e-postası sınırı doldu; daha sonra gönderilecek.")
            {
                ResumeAt = now + AutomationLimitDelay,
            };
        }

        string senderName = (await tenantInfo.GetAsync(cancellationToken))?.Name ?? string.Empty;
        TemplateFillResult filled = await filler.FillAsync(
            language, text.Subject, text.BodyHtml, FieldValues(template.EntityKey, mail.Record, language),
            new TemplateSender(Guid.Empty, senderName, string.Empty), cancellationToken,
            new SignatureOverride(await signatureProvider.GetOrganizationSignatureHtmlAsync(senderName, cancellationToken)));
        if (filled.Subject.Length == 0)
        {
            return new AutomationActionResult(AutomationActionStatus.Failed, "Doldurulan konu boş; e-posta gönderilmedi.");
        }

        List<Guid> attachmentIds = [.. (await LoadAttachmentsAsync(template.Id, cancellationToken)).Select(a => a.Id)];
        try
        {
            emailQueue.Enqueue(new EmailMessage(mail.Recipient.Email, Truncate(filled.Subject, QueuedEmail.SubjectMaxLength), filled.BodyHtml)
            {
                ToName = name,
                AttachmentIds = attachmentIds,
                TextBody = Core.Templates.HtmlText.FromHtml(filled.BodyHtml),
                Reference = reference,
                Language = filled.Language,
                AutoGenerated = true,
            });
        }
        catch (ArgumentException)
        {
            return new AutomationActionResult(AutomationActionStatus.Failed, $"{name} için e-posta adresi ya da içerik geçersiz; e-posta gönderilmedi.");
        }

        return new AutomationActionResult(AutomationActionStatus.Succeeded, $"{name} kişisine e-posta gönderildi.");
    }

    private async Task<(EmailTemplate? Template, string? Problem)> FindOrganizationTemplateAsync(Guid id, string entityKey, CancellationToken cancellationToken)
    {
        EmailTemplate? template = await db.EmailTemplates.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == id && t.Scope == TemplateScope.Organization, cancellationToken);
        if (template is null)
        {
            return (null, "Kuruluş şablonu bulunamadı.");
        }

        if (template.Status != TemplateStatus.Active)
        {
            return (null, "Şablon etkin değil.");
        }

        return template.EntityKey is null || template.EntityKey == entityKey
            ? (template, null)
            : (null, "Şablon bu kayıt türünde kullanılamaz.");
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
}
