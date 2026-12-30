namespace Modulix.Modules.Marketing.Domain;

/// <summary>Kampanya durumunun neye izin verdiği (tek yer). Açık durumlar arasında geçiş serbesttir; arşiv ayrı eylemdir.</summary>
public static class CampaignStatusRules
{
    /// <summary>Eski "Draft" değeri Proposed sayılır.</summary>
    public static string Normalize(string status) => status == CampaignStatuses.LegacyDraft ? CampaignStatuses.Proposed : status;

    /// <summary>Durum eylemiyle seçilebilen durumlar (arşiv dışındakiler).</summary>
    public static IReadOnlyList<string> Open { get; } = [.. CampaignStatuses.All.Where(s => s != CampaignStatuses.Archived)];

    public static bool IsOpen(string status) => Open.Contains(Normalize(status));

    /// <summary>Kayıt ve planlama düzenlemesi yalnız arşivde kilitlidir.</summary>
    public static bool IsLocked(string status) => status == CampaignStatuses.Archived;

    /// <summary>Çalıştırmayı onaya gönderme, onaylama, başlatma, sürdürme ve parti işleme. Şablon kampanya hiç çalıştırılmaz.</summary>
    public static bool CanRun(string status, bool isTemplate) => !isTemplate && status is not (CampaignStatuses.Cancelled or CampaignStatuses.Completed or CampaignStatuses.Suspended or CampaignStatuses.Archived);

    /// <summary>Hedef kitle dondurma.</summary>
    public static bool CanFreeze(string status, bool isTemplate) => !isTemplate && status is not (CampaignStatuses.Cancelled or CampaignStatuses.Completed or CampaignStatuses.Archived);

    /// <summary>Etkinliğin CRM aktivitelerine dağıtımı.</summary>
    public static bool CanDistribute(string status, bool isTemplate) => CanRun(status, isTemplate);
}
