using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>
/// Mükerrer taraması sekmesinin (Yönetim > Veri yönetimi) etiketleri ve saf yardımcıları: durum/güç rozetleri, kısmi sonuç nedenleri,
/// kayıt ve birleştirme bağlantıları, izin kuralları. Türler ve tür etiketleri <see cref="DuplicateRuleText"/> ile ortaktır.
/// </summary>
public static class DuplicateScanText
{
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Partial = "Partial";
    public const string Failed = "Failed";

    public const string Exact = "Exact";
    public const string Possible = "Possible";

    /// <summary>Sayfa başına grup sayısı.</summary>
    public const int GroupPageSize = 10;

    public static string StatusLabel(string status) => Texts.GetOr("dedup.scan.status." + status, status);

    /// <summary>Durum rozeti tonu (mevcut <c>badge stage-*</c> sınıfları).</summary>
    public static string StatusBadge(string status) => status switch
    {
        Completed => "stage-won",
        Partial => "stage-proposal",
        Failed => "stage-lost",
        _ => "stage-negotiation",
    };

    public static string StrengthLabel(string strength) => Texts.GetOr("dedup.scan.strength." + strength, strength);

    /// <summary>Kesin eşleşme kırmızı, olası eşleşme sarı tonludur.</summary>
    public static string StrengthBadge(string strength) => strength == Exact ? "stage-lost" : "stage-negotiation";

    public static string ReasonLabel(string reason) => Texts.GetOr("dedup.scan.reason." + reason, reason);

    /// <summary>Kısmi sonuç nedenlerinin okunur özeti (virgülle ayrılmış); neden yoksa boş.</summary>
    public static string ReasonsText(IReadOnlyList<string> reasons) => string.Join("; ", reasons.Select(ReasonLabel));

    /// <summary>Taramanın sonuç grupları gösterilebilir mi (çalışan ya da başarısız taramada grup yoktur).</summary>
    public static bool HasGroups(string status) => status is Completed or Partial;

    /// <summary>Kayıt sayfasının bağlantısı (göreli); bilinmeyen tür için <c>null</c>.</summary>
    public static string? RecordHref(string type, Guid id) => type switch
    {
        DuplicateRuleText.Company => $"crm/firmalar/{id}",
        DuplicateRuleText.Contact => $"crm/kisiler/{id}",
        DuplicateRuleText.Lead => $"crm/leadler/{id}",
        _ => null,
    };

    /// <summary>
    /// Birleştirme bağlantısı: ilk üye hedef, ikinci üye kaynaktır (mevcut birleştirme sihirbazı, önizleme orada yapılır). Müşteri adayı için birleştirme
    /// yoktur; grupta iki üye yoksa da <c>null</c> döner.
    /// </summary>
    public static string? MergeHref(string type, IReadOnlyList<DuplicateScanMemberDto> members)
    {
        if (members.Count < 2)
        {
            return null;
        }

        return type switch
        {
            DuplicateRuleText.Company => $"crm/firmalar/{members[0].Id}/birlestir?kaynak={members[1].Id}",
            DuplicateRuleText.Contact => $"crm/kisiler/{members[0].Id}/birlestir?kaynak={members[1].Id}",
            _ => null,
        };
    }

    /// <summary>Birleştirme izni (tür başına); müşteri adayında yoktur.</summary>
    public static string? MergePermission(string type) => type switch
    {
        DuplicateRuleText.Company => CrmAccess.CompaniesMerge,
        DuplicateRuleText.Contact => CrmAccess.ContactsMerge,
        _ => null,
    };

    /// <summary>Başlatma ucu yalnızca yayınlı kural varken çağrılır (sunucu yine 422 döner).</summary>
    public static bool CanStart(bool canRun, bool hasPublishedRule, bool busy) => canRun && hasPublishedRule && !busy;

    /// <summary>İndirme izni yalnızca <c>crm.duplicate-scans.read</c> sahibindedir (sunucu da öyle denetler).</summary>
    public static bool CanExport(bool canRead) => canRead;

    /// <summary>Ekran en az bir izinle açılır: çalıştırma ya da okuma.</summary>
    public static bool CanView(bool canRun, bool canRead) => canRun || canRead;

    /// <summary>
    /// Veri yönetimi sayfasını (ve menü öğesini) açan izinler: kural okuma, tarama ve toplu silme çalıştırma/okuma
    /// (tarama ve silme izni yalnız kendi sekmesini açar).
    /// </summary>
    public static IReadOnlyList<string> PageAccess { get; } =
    [
        CrmAccess.DuplicateRulesRead, CrmAccess.DuplicateScansRun, CrmAccess.DuplicateScansRead, CrmAccess.BulkDeletesRun, CrmAccess.BulkDeletesRead,
    ];
}
