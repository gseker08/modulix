using Modulix.Shared.Localization;

namespace Modulix.Web.Services;

/// <summary>Hızlı kampanya ekranlarının etiketleri (tür, hedef türü, durum, sorumlu kipi, neden kodu) ve hedef kartı bağlantısı.</summary>
public static class QuickCampaignLabels
{
    public static readonly string[] ActivityTypes = ["call", "task", "meeting", "email"];

    public static string ActivityType(string type) => Texts.Get($"crm.quickCampaigns.type.{type}");

    public static string TargetType(string type) => Texts.Get($"crm.quickCampaigns.target.{type}");

    public static string OwnerMode(string mode) => Texts.Get($"crm.quickCampaigns.owner.{mode}");

    public static string Status(string status) => Texts.Get($"crm.quickCampaigns.status.{status}");

    public static string TargetStatus(string status) => Texts.Get($"crm.quickCampaigns.targetStatus.{status}");

    /// <summary>Neden kodunu (not-found, activity-failed) Türkçe metne çevirir; bilinmeyen kod olduğu gibi gösterilir.</summary>
    public static string Reason(string? reason) => reason switch
    {
        null or "" => "—",
        "not-found" => Texts.Get("crm.quickCampaigns.reason.notFound"),
        "activity-failed" => Texts.Get("crm.quickCampaigns.reason.activityFailed"),
        _ => reason,
    };

    public static string StatusBadge(string status) => status switch
    {
        "Completed" or "Created" => "status-customer",
        "Partial" or "Skipped" => "status-prospect",
        _ => "status-inactive",
    };

    /// <summary>Hedef türüne göre kayıt kartının yolu (kodda teknik ad kalır).</summary>
    public static string TargetUrl(string targetType, Guid id) => targetType switch
    {
        "company" => $"crm/firmalar/{id}",
        "contact" => $"crm/kisiler/{id}",
        _ => $"crm/leadler/{id}",
    };
}
