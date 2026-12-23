using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Templates;

namespace Modulix.Infrastructure.Templates;

/// <summary>
/// Modüllerin şablonla gönderim denetimi (<see cref="IEmailComposer"/>, ADR-0066 dilim d2). Görünürlük yönetim ekranıyla aynı sorgudur; kullanıcının
/// düzenlediği metin yeniden doldurulmaz, yalnızca denetlenip temizlenir.
/// </summary>
internal sealed partial class TemplateAdministration : IEmailComposer
{
    public async Task<RecordResult<ComposedEmail>> ComposeAsync(ComposedEmailInput input, CancellationToken cancellationToken)
    {
        TenantContext tenant = RequireTenant();
        if (!await access.HasPermissionAsync(CoreModule.Permissions.ReadTemplates, cancellationToken))
        {
            return RecordResult<ComposedEmail>.Fail(RecordErrorCode.PermissionDenied, TemplateMessages.UsePermissionRequired);
        }

        if (await (await VisibleAsync(tenant, cancellationToken)).SingleOrDefaultAsync(t => t.Id == input.TemplateId, cancellationToken) is not { } template)
        {
            return RecordResult<ComposedEmail>.Fail(RecordErrorCode.NotFound, TemplateMessages.NotFound);
        }

        if (template.Status != TemplateStatus.Active)
        {
            return Rejected("templateId", TemplateMessages.NotActive);
        }

        if (template.EntityKey is not null && template.EntityKey != input.EntityKey)
        {
            return Rejected("templateId", TemplateMessages.EntityMismatch);
        }

        string language = input.Language ?? TemplateRules.FallbackLanguage;
        if (!TemplateRules.IsKnownLanguage(language))
        {
            return Rejected("language", TemplateMessages.LanguageInvalid(language));
        }

        string subject = input.Subject?.Trim() ?? string.Empty;
        if (subject.Length == 0 || subject.Length > EmailTemplateText.SubjectMaxLength || subject.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
        {
            return Rejected("subject", TemplateMessages.ComposeSubjectInvalid(EmailTemplateText.SubjectMaxLength));
        }

        string raw = input.BodyHtml ?? string.Empty;
        string body = raw.Length > TemplateRules.BodyMaxLength ? string.Empty : HtmlSanitizer.Sanitize(raw);
        string text = HtmlText.FromHtml(body);
        if (text.Length == 0 && !body.Contains("<img", StringComparison.Ordinal))
        {
            return Rejected("bodyHtml", TemplateMessages.ComposeBodyInvalid(TemplateRules.BodyMaxLength));
        }

        if (TemplateRules.Placeholders(subject).Count > 0 || TemplateRules.Placeholders(body).Count > 0 || TemplateRules.Placeholders(text).Count > 0)
        {
            return Rejected("bodyHtml", TemplateMessages.ComposeUnfilled);
        }

        // Ekler yalnızca bu (görünür) şablonunkiler arasından seçilir: null = hepsi, boş liste = hiçbiri.
        List<Guid> available = [.. (await LoadAttachmentsAsync(template.Id, cancellationToken)).Select(a => a.Id)];
        List<Guid> selected = input.AttachmentIds is null ? available : [.. input.AttachmentIds.Distinct()];
        if (selected.Except(available).Any())
        {
            return Rejected("attachmentIds", TemplateMessages.AttachmentSelectionInvalid);
        }

        return RecordResult<ComposedEmail>.Ok(new ComposedEmail(subject, body, text, language) { AttachmentIds = selected });
    }

    private static RecordResult<ComposedEmail> Rejected(string field, ServerMessage message) =>
        RecordResult<ComposedEmail>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}
