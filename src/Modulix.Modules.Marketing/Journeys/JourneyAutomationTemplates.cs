using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Automation;

namespace Modulix.Modules.Marketing.Journeys;

/// <summary>
/// Yolculuğun başlangıç kuralı şablonları (ADR-0027 Dilim 3b, ADR-0056). Tetikleyici "yolculuğa girildi" iş olayıdır; kuralı belirli bir yolculuğa
/// bağlayan <c>journeyId</c> koşulu şablonda yoktur, şablon kullanılırken eklenir. İçerik kimlikleri firmaya özgüdür ve taslakta doldurulur.
/// </summary>
public static class JourneyAutomationTemplates
{
    public const string Welcome = "marketing.journey-welcome";

    public const string Nurture = "marketing.journey-nurture";

    /// <summary>Core'un "Bekle" aksiyonu (<c>FlowAutomation.WaitAction</c>); modül Core'a başvuramadığı için anahtar burada yazılır.</summary>
    private const string WaitAction = "core.flow.wait";

    private const string ResponseField = $"{MarketingModule.Entities.JourneyEnrollment}.lastResponseKind";

    public static IReadOnlyList<AutomationTemplateDefinition> All { get; } =
    [
        new(
            Welcome,
            "Karşılama iletisi",
            "Yolculuğa giren kişiye bir ileti gönderir ve yolculuk kaydını tamamlar. İletinin içeriğini taslakta siz seçersiniz.",
            MarketingModule.Entities.JourneyEnrollment,
            new AutomationDefinition(
                new DomainEventTrigger(MarketingModule.Events.JourneyEntered),
                null,
                [Send("adim1"), Complete("adim2")]))
        {
            ToComplete = [new("adim1", "contentId")],
        },
        new(
            Nurture,
            "İki iletili besleme",
            "İlk iletiyi gönderir, 3 gün bekler, yanıt vermeyen kişiye ikinci iletiyi gönderir ve yolculuk kaydını tamamlar. İçerikleri taslakta siz seçersiniz.",
            MarketingModule.Entities.JourneyEnrollment,
            new AutomationDefinition(
                new DomainEventTrigger(MarketingModule.Events.JourneyEntered),
                null,
                [
                    Send("adim1"),
                    new AutomationActionStep("adim2", WaitAction, new JsonObject { ["days"] = 3 }),
                    Send("adim3") with { When = new ConditionLeaf(ResponseField, AutomationOperator.IsEmpty, []) },
                    Complete("adim4"),
                ]))
        {
            ToComplete = [new("adim1", "contentId"), new("adim3", "contentId")],
        },
    ];

    private static AutomationActionStep Send(string id) => new(id, JourneyAutomation.SendAction, []);

    private static AutomationActionStep Complete(string id) => new(id, JourneyAutomation.CompleteAction, []);
}
