using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>
/// Paylaşılan sözleşmelerdeki (Shared) <c>Label(...)</c> işlevlerinin (durum, öncelik, sonuç vb.) etkin dildeki karşılıkları
/// (ADR-0034). Sözleşmedeki Türkçe ad kaynak metindir; sözlükte <c>{grup}.{değer küçük harf}</c> yoksa o gösterilir.
/// Yeni değer eklenince üç sözlüğe de anahtar eklenir (<c>CrmTextTests</c> kapsamı denetler).
/// </summary>
public static class CrmText
{
    public const string LeadStatusGroup = "crm.lead-status";
    public const string LeadPriorityGroup = "crm.lead-priority";
    public const string ActivityOutcomeGroup = "crm.activity-outcome";
    public const string OpportunityStatusGroup = "crm.opportunity-status";
    public const string OpportunityBudgetStatusGroup = "crm.opportunity-budget";
    public const string OpportunityContactRoleGroup = "crm.opportunity-role";

    public static string Of(string group, string key, string fallback) =>
        Texts.GetOr($"{group}.{key.ToLowerInvariant()}", fallback);

    public const string LeadScoreFieldGroup = "crm.lead-score-field";
    public const string LeadScoreOperatorGroup = "crm.lead-score-operator";

    /// <summary>Puan kuralı alanının adı (kaynak metin <see cref="LeadScoreCatalog"/>'taki Türkçe ad; ADR-0034).</summary>
    public static string LeadScoreFieldName(string field) => Of(LeadScoreFieldGroup, field, LeadScoreCatalog.Find(field)?.Label ?? field);

    public static string LeadScoreOperatorName(string op) => Of(LeadScoreOperatorGroup, op, LeadScoreCatalog.OperatorLabel(op));

    /// <summary>Kuralın koşulu okunur metin olarak; <see cref="LeadScoreCatalog.ConditionText"/> ile aynı biçim, etkin dilde.</summary>
    public static string LeadScoreCondition(string field, string op, string? value)
    {
        var label = LeadScoreFieldName(field);
        var name = LeadScoreOperatorName(op);
        return !LeadScoreCatalog.NeedsValue(op)
            ? $"{label} {name}"
            : op == LeadScoreCatalog.AtLeast ? $"{label} {name} {value}" : $"{label} {name} \"{value}\"";
    }

    public static string LeadStatusName(string status) => Of(LeadStatusGroup, status, LeadStatus.Label(status));

    public static string LeadPriorityName(string priority) => Of(LeadPriorityGroup, priority, LeadPriority.Label(priority));

    public static string ActivityOutcomeName(string outcome) => Of(ActivityOutcomeGroup, outcome, ActivityOutcome.Label(outcome));

    public static string OpportunityStatusName(string status) => Of(OpportunityStatusGroup, status, OpportunityStatus.Label(status));

    public static string OpportunityBudgetStatusName(string status) => Of(OpportunityBudgetStatusGroup, status, OpportunityBudgetStatus.Label(status));

    public static string OpportunityContactRoleName(string role) => Of(OpportunityContactRoleGroup, role, OpportunityContactRoles.Label(role));
}
