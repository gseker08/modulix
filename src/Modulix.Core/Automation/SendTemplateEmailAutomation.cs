using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Modules;
using Modulix.Core.Templates;

namespace Modulix.Core.Automation;

/// <summary>
/// "Şablonla e-posta gönder" (ADR-0066 dilim d2; ADR-0027 Core aksiyonu): kuruluş şablonunu kayıtla doldurup firmanın etkin bir üyesine e-posta yollar.
/// Alıcı seçilmezse kaydın sorumlusudur; firma dışı adrese gönderim yoktur. Kayıt alıcının yetkisiyle okunur.
/// </summary>
public static class SendTemplateEmailAutomation
{
    public const string SendAction = "core.email-template.send";

    public const string TemplateParameter = "templateId";

    public const string RecipientParameter = "recipientId";

    public const string LanguageParameter = "language";

    public static IReadOnlyList<AutomationActionRegistration> Actions { get; } =
    [
        AutomationActionRegistration.For<SendTemplateEmailAction>(new AutomationActionDefinition(
            SendAction,
            "Şablonla e-posta gönder",
            "Kuruluş e-posta şablonunu kayıtla doldurup firmanın bir üyesine gönderir. Kişi kaydı kendi yetkisiyle göremiyorsa gönderilmez. "
            + "Aynı kayıt için aynı kişiye bir kez gönderir; kuralın yeni sürümü yayımlanırsa bir kez daha gönderebilir.",
            [
                new AutomationParameter(TemplateParameter, "Şablon", AutomationFieldType.Text)
                {
                    AllowFieldBinding = false,
                    Description = "Etkin kuruluş şablonu; kayıt türü kuralınkiyle aynı ya da genel olmalı.",
                },
                new AutomationParameter(RecipientParameter, "Kime", AutomationFieldType.Lookup, Required: false)
                {
                    LookupKey = NotifyAutomation.RecipientLookup,
                    Description = "Firmanın etkin üyesi. Boş bırakılırsa kaydın sorumlusuna gider.",
                },
                new AutomationParameter(LanguageParameter, "Dil", AutomationFieldType.Choice, Required: false)
                {
                    AllowFieldBinding = false,
                    Options = [new("tr", "Türkçe"), new("en", "English"), new("az", "Azərbaycanca")],
                    Description = "Boş bırakılırsa alıcının dili kullanılır.",
                },
            ],
            [CoreModule.Permissions.ReadTemplates],
            [],
            AutomationSideEffect.Write,
            SupportsDryRun: true)),
    ];

    internal static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}

internal sealed class SendTemplateEmailAction(
    INotificationRecipients recipients, IRecordPipeline pipeline, ModuleCatalog modules, ITemplateAutomationMail mail) : IAutomationAction
{
    public async Task<AutomationActionResult> ExecuteAsync(AutomationActionRequest request, AutomationCallContext context, CancellationToken cancellationToken)
    {
        if (request.Target is not { } target)
        {
            return Failed("Hedef kayıt yok.");
        }

        if (!Guid.TryParse(SendTemplateEmailAutomation.Text(request.Parameters[SendTemplateEmailAutomation.TemplateParameter]), out Guid templateId))
        {
            return Failed("Şablon seçilmemiş; e-posta gönderilmedi.");
        }

        Guid userId;
        if (SendTemplateEmailAutomation.Text(request.Parameters[SendTemplateEmailAutomation.RecipientParameter]) is { } chosen)
        {
            if (!Guid.TryParse(chosen, out userId))
            {
                return Failed("Alıcı bu firmanın etkin üyesi değil; e-posta gönderilmedi.");
            }
        }
        else if (await OwnerOfAsync(target, cancellationToken) is { } owner)
        {
            userId = owner;
        }
        else
        {
            return new AutomationActionResult(AutomationActionStatus.Skipped, "Kaydın sorumlusu yok; e-posta gönderilmedi.");
        }

        if (await recipients.FindAsync(userId, cancellationToken) is not { } recipient)
        {
            return Failed("Alıcı bu firmanın etkin üyesi değil; e-posta gönderilmedi.");
        }

        if (await recipients.ReadRecordAsync(recipient, target, cancellationToken) is not { } record)
        {
            return new AutomationActionResult(AutomationActionStatus.Skipped, $"{recipient.DisplayName} bu kaydı göremiyor; e-posta gönderilmedi.");
        }

        // Motorun idempotency anahtarı her tetiklemede yenidir: "bir kez" yayın sürümü, adım ve kayıtla tanımlanır.
        string seed = context.RuleVersionId is { } version && request.StepId is { } step
            ? $"{version:N}|{step}|{target.EntityKey}|{target.Id:N}"
            : request.IdempotencyKey;
        return await mail.SendAsync(
            new TemplateAutomationMail(
                templateId, target, recipient, record,
                SendTemplateEmailAutomation.Text(request.Parameters[SendTemplateEmailAutomation.LanguageParameter]), seed, request.DryRun),
            cancellationToken);
    }

    private async Task<Guid?> OwnerOfAsync(RecordRef target, CancellationToken cancellationToken)
    {
        if (modules.FindAutomationEntity(target.EntityKey)?.Entity.OwnerField is not { } field)
        {
            return null;
        }

        RecordResult<RecordData> record = await pipeline.GetAsync(target, cancellationToken);
        return record.IsSuccess && Guid.TryParse(record.Value!.Values[field]?.ToString(), out Guid owner) && owner != Guid.Empty ? owner : null;
    }

    private static AutomationActionResult Failed(string summary) => new(AutomationActionStatus.Failed, summary);
}

/// <summary>Yayında şablonu denetler; alıcı boşsa kayıt türünün sorumlu alanı olmalıdır. Sonradan silinen ya da taslağa dönen şablon çalışmada başarısız olur.</summary>
internal sealed class SendTemplateEmailCheck(ITemplateAutomationMail mail, ModuleCatalog modules) : IAutomationStepCheck
{
    public string ActionKey => SendTemplateEmailAutomation.SendAction;

    public async Task<IReadOnlyList<AutomationIssue>> CheckAsync(string entityKey, AutomationActionStep step, string path, CancellationToken cancellationToken)
    {
        List<AutomationIssue> issues = [];
        if (step.Parameters?[SendTemplateEmailAutomation.RecipientParameter] is null && modules.FindAutomationEntity(entityKey)?.Entity.OwnerField is null)
        {
            issues.Add(new AutomationIssue(
                $"{path}.parameters.{SendTemplateEmailAutomation.RecipientParameter}", "'Kime': bu kayıt türünde sorumlu alanı yok; alıcı seçin."));
        }

        // Boş şablonu şema denetimi zaten bildirir.
        if (SendTemplateEmailAutomation.Text(step.Parameters?[SendTemplateEmailAutomation.TemplateParameter]) is not { } value)
        {
            return issues;
        }

        string? problem = Guid.TryParse(value, out Guid templateId)
            ? await mail.CheckAsync(templateId, entityKey, cancellationToken)
            : "Şablon bulunamadı.";
        if (problem is not null)
        {
            issues.Add(new AutomationIssue($"{path}.parameters.{SendTemplateEmailAutomation.TemplateParameter}", $"'Şablon': {problem}"));
        }

        return issues;
    }
}
