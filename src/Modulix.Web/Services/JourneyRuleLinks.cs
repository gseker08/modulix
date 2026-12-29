using System.Text.Json;
using Modulix.Shared.Automation;
using Modulix.Shared.Marketing;

namespace Modulix.Web.Services;

/// <summary>Bir kuralın yolculuğa hangi sürümüyle bağlı olduğu.</summary>
public enum JourneyRuleBinding
{
    None,
    Published,
    DraftOnly,
}

/// <summary>"Yolculuk iletisi gönder" adımında seçilebilen kampanya içeriği: kimlik ve okunur ad.</summary>
public sealed record JourneyContentChoice(string Id, string Label);

/// <summary>
/// Yolculuğa bağlı kuralı bulma (ADR-0056): bağ, kural koşulundaki <c>marketing.journey-enrollment.journeyId</c> satırıyla kurulur (yolculuk kaydında kural
/// alanı yoktur). Bu sınıf saf ve yan etkisizdir; koşulun kendisini (iç içe gruplar dahil) tarar, böylece düzenleyicinin gösteremediği koşullar da bulunur.
/// </summary>
public static class JourneyRuleLinks
{
    public const string EntityKey = "marketing.journey-enrollment";

    public const string JourneyField = "marketing.journey-enrollment.journeyId";

    public const string EnteredEvent = "marketing.journey.entered";

    /// <summary>"Yolculuk iletisi gönder" aksiyonu; içerik parametresi kampanya içeriğinin kimliğidir.</summary>
    public const string SendAction = "marketing.journey.send";

    /// <summary>İçerik seçicisinde tek turda listelenen en çok içerik (liste sayfası sınırı).</summary>
    public const int MaxContentChoices = 100;

    /// <summary>
    /// İçerik seçicisinin öğeleri: "kampanya · sürüm · konu". Kampanyaya göre, kampanya içinde yeni sürüm önce sıralanır; kampanyası
    /// listede olmayan (okunamayan) içerik yalnızca sürümü ve konusuyla görünür.
    /// </summary>
    public static IReadOnlyList<JourneyContentChoice> ContentChoices(IEnumerable<CampaignContentDto> contents, IEnumerable<CampaignDto> campaigns)
    {
        Dictionary<Guid, string> names = campaigns.ToDictionary(c => c.Id, c => c.Name);
        return [.. contents
            .Select(c => (Content: c, Campaign: names.GetValueOrDefault(c.CampaignId)))
            .OrderBy(c => c.Campaign is null)
            .ThenBy(c => c.Campaign, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(c => c.Content.VersionNo)
            .Select(c => new JourneyContentChoice(c.Content.Id.ToString(), ContentLabel(c.Content, c.Campaign)))];
    }

    private static string ContentLabel(CampaignContentDto content, string? campaign)
    {
        string version = $"v{content.VersionNo}";
        string[] parts = [campaign ?? string.Empty, version, content.Subject?.Trim() ?? string.Empty];
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// <summary>Yolculuğun Kurallar sekmesi; bu yolculuk için kural kuran ekranlar buraya döner.</summary>
    public static string RulesPath(Guid journeyId) => $"pazarlama/yolculuklar/{journeyId}?sekme=kurallar";

    /// <summary>Yeni kuralın ön dolu tanımı: "yolculuğa girildi" tetikleyicisi ve bu yolculuğa bağlayan koşul.</summary>
    public static EditorDefinition NewDefinition(Guid journeyId) => new()
    {
        Trigger = new EditorTrigger { Type = EditorTrigger.DomainEvent, EventKey = EnteredEvent },
        Condition = new EditorCondition { Leaves = [new EditorLeaf { Field = JourneyField, Values = [journeyId.ToString()] }] },
    };

    /// <summary>Şablonu bu yolculuğa bağlı kullanma isteği; yolculuk adı biliniyorsa kural adının başına yazılır.</summary>
    public static UseAutomationTemplateRequest UseRequest(Guid journeyId, string? journeyName, string templateName)
    {
        var name = string.IsNullOrWhiteSpace(journeyName) ? templateName : $"{journeyName}: {templateName}";
        return new UseAutomationTemplateRequest(
            name.Length > MaxRuleNameLength ? name[..MaxRuleNameLength] : name,
            new AutomationTemplateBindingDto(JourneyField, journeyId.ToString()));
    }

    // Sunucudaki kural adı sınırıyla aynıdır.
    private const int MaxRuleNameLength = 200;

    /// <summary>Kural türü yolculuk kaydı mı? Yalnızca öyle kurallar yolculuğa bağlanabilir.</summary>
    public static bool IsJourneyRule(AutomationRuleSummaryDto rule) => rule.EntityKey == EntityKey;

    /// <summary>Tanımın koşulu bu yolculuğun kimliğini <c>journeyId</c> alanında anıyor mu?</summary>
    public static bool References(JsonElement definition, Guid journeyId)
    {
        if (definition.ValueKind != JsonValueKind.Object || !definition.TryGetProperty("condition", out var condition) || condition.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return Walk(condition, journeyId.ToString());
    }

    /// <summary>Yayınlanmış sürüm bağlıysa kural çalışır; yalnızca taslak bağlıysa yayınlanınca bağlanır.</summary>
    public static JourneyRuleBinding BindingOf(AutomationRuleDetailDto detail, Guid journeyId)
    {
        if (detail.Published is { } published && References(published.Definition, journeyId))
        {
            return JourneyRuleBinding.Published;
        }

        return detail.Draft is { } draft && References(draft.Definition, journeyId) ? JourneyRuleBinding.DraftOnly : JourneyRuleBinding.None;
    }

    private static bool Walk(JsonElement node, string journeyId)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (node.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "leaf")
        {
            return node.TryGetProperty("field", out var field) && field.ValueKind == JsonValueKind.String && field.GetString() == JourneyField
                && node.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array
                && values.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), journeyId, StringComparison.OrdinalIgnoreCase));
        }

        return node.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array && items.EnumerateArray().Any(i => Walk(i, journeyId));
    }
}
