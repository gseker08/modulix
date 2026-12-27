using Modulix.Shared.Hr;
using Modulix.Shared.Records;

namespace Modulix.Web.Services;

/// <summary>İK ekranlarının etiket ve rozet kuralları. Rozet tonları yalnızca mevcut tasarım sınıflarından seçilir.</summary>
public static class HrLabels
{
    /// <summary>Çalışan durumları; metin sözlükten (<c>hr.employee-status.&lt;değer küçük harf&gt;</c>), yoksa Türkçe kaynak (ADR-0034, İK dilim 19f).</summary>
    public static IReadOnlyList<(string Key, string Label)> Statuses => WarehouseLabels.Translate("hr.employee-status", HrAccess.Statuses);

    /// <summary>Çalışma şekilleri; metin sözlükten (<c>hr.employment-type.&lt;değer küçük harf&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> EmploymentTypes => WarehouseLabels.Translate("hr.employment-type", HrAccess.EmploymentTypes);

    public static string Status(string? key) => Statuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Çalışıyor başarı tonu, izinde dikkat tonu, ayrılan nötr ton.</summary>
    public static string StatusBadge(string? key) => key switch
    {
        "active" => "status-customer",
        "onLeave" => "stage-negotiation",
        _ => "status-inactive",
    };

    public static string EmploymentType(string? key) => EmploymentTypes.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Unvanı boş çalışan için gösterilen metin.</summary>
    public static string NoJobTitle => Texts.GetOr("hr.employee.no-title", "Unvan girilmedi");

    /// <summary>"yyyy-AA-gg" tarihini gg.AA.yyyy gösterir; boşsa "—".</summary>
    public static string Everyone => Texts.GetOr("hr.audience.everyone", "Herkes");

    /// <summary>Kayıttaki kimlik listesi alanı (ör. hedef departmanlar); boşsa boş liste.</summary>
    public static IReadOnlyList<Guid> Ids(RecordResponse record, string field) =>
        record.Values[field] is System.Text.Json.Nodes.JsonArray array
            ? [.. array.Select(n => Guid.TryParse(n?.ToString(), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)]
            : [];

    /// <summary>Kimlik listesinin JSON'u (kayıt yazarken).</summary>
    public static System.Text.Json.Nodes.JsonArray IdArray(IEnumerable<Guid> ids) =>
        [.. ids.Select(id => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(id.ToString()))];

    /// <summary>
    /// Duyuru/anket hedefi: Core departmanının ağaç yolu (bölüm 22), Core'a eşlenmemiş eski kayıtta eski İK departmanının adı, hedef yoksa "Herkes".
    /// </summary>
    public static string Audience(RecordResponse record, CrmLookups lookups) =>
        WarehouseLabels.Text(record, "audienceName") is { Length: > 0 } unit ? unit
        : WarehouseLabels.Text(record, "audienceDepartmentKey") is { Length: > 0 } legacy ? lookups.Label(HrAccess.DepartmentList, legacy)
        : Everyone;

    /// <summary>
    /// Blog yazısının durum etiketi ve rozeti (ADR-0042 bölüm 27; ADR-0034 aşama 4, İK dilim 19a): metin sözlükten (<c>hr.blog-status.&lt;değer&gt;</c>),
    /// sözlük yoksa Türkçe kaynak (<see cref="HrAccess.BlogStatus"/>).
    /// </summary>
    public static (string Label, string Badge) BlogStatus(string? status)
    {
        var (label, badge) = HrAccess.BlogStatus(status);
        return (Texts.GetOr($"hr.blog-status.{(status is null or "" ? "draft" : status.ToLowerInvariant())}", label), badge);
    }

    /// <summary>Yayın durumu metni ve rozeti (albüm, duyuru): yayında başarı tonu, taslak nötr ton.</summary>
    public static (string Label, string Badge) Published(bool published) =>
        published ? (Texts.GetOr("hr.content.published", "Yayında"), "status-customer") : (Texts.GetOr("hr.content.draft", "Taslak"), "status-inactive");

    public static string Date(string? iso) => FleetLabels.Day(iso) is { } day ? FleetLabels.Date(day) : "—";

    /// <summary>Çalışanın adı soyadı (kişi kaydından gelen hesaplanan alan).</summary>
    public static string Name(RecordResponse employee) => WarehouseLabels.Text(employee, "fullName") is { Length: > 0 } name ? name : "—";

    /// <summary>Avatar baş harfleri (ad ve soyadın ilk harfleri).</summary>
    public static string Initials(RecordResponse employee)
    {
        var first = WarehouseLabels.Text(employee, "firstName");
        var last = WarehouseLabels.Text(employee, "lastName");
        return string.Concat(first is { Length: > 0 } f ? f[..1] : string.Empty, last is { Length: > 0 } l ? l[..1] : string.Empty).ToUpper(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
    }

    /// <summary>Rehber satırının avatar baş harfleri: ilk ve son sözcüğün ilk harfi.</summary>
    public static string Initials(string fullName)
    {
        var words = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(words.Length > 0 ? words[0][..1] : string.Empty, words.Length > 1 ? words[^1][..1] : string.Empty)
            .ToUpper(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
    }

    /// <summary>
    /// Çalışan adlarını rehber ucundan kimlikle çözer (ADR-0082): çalışan kartı kayıt kapsamındadır, ad herkese rehberden gelir.
    /// </summary>
    public static async Task ResolveEmployeeNamesAsync(ApiClient api, IEnumerable<Guid> ids, IDictionary<Guid, string> names)
    {
        var missing = ids.Distinct().Where(id => !names.ContainsKey(id)).ToList();
        foreach (var chunk in missing.Chunk(100))
        {
            var result = await api.GetAsync<HrDirectoryPageDto>($"{DirectoryUrl}?pageSize=100&{string.Join('&', chunk.Select(id => $"ids={id}"))}");
            foreach (var item in result.Value?.Items ?? [])
            {
                names[item.Id] = item.FullName;
            }
        }
    }

    public const string DirectoryUrl = "/api/hr/directory";

    public const string OrgChartUrl = "/api/hr/org-chart";

    /// <summary>İzin talebi durumları; metin sözlükten (<c>hr.leave-status.&lt;değer&gt;</c>), yoksa Türkçe kaynak (ADR-0034, İK dilim 19d).</summary>
    public static IReadOnlyList<(string Key, string Label)> LeaveStatuses => WarehouseLabels.Translate("hr.leave-status", HrAccess.LeaveStatuses);

    public static string LeaveStatus(string? key) => LeaveStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Bekleyen dikkat tonu, onaylanan başarı tonu, reddedilen kayıp tonu, iptal nötr ton.</summary>
    public static string LeaveStatusBadge(string? key) => key switch
    {
        "pending" => "stage-negotiation",
        "approved" => "status-customer",
        "rejected" => "stage-lost",
        _ => "status-inactive",
    };

    /// <summary>Gün sayısı: "3 gün", "0,5 gün".</summary>
    public static string Days(decimal? days) =>
        days is { } d ? string.Format(System.Globalization.CultureInfo.InvariantCulture, Texts.GetOr("hr.leave.days", "{0} gün"), d.ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"))) : "—";

    public static decimal? Decimal(RecordResponse record, string field) => record.Values[field]?.GetValue<decimal>();

    /// <summary>İzin aralığı: "12.11.2026 – 14.11.2026" (tek günde tek tarih, yarım günde "(yarım gün)").</summary>
    public static string Range(RecordResponse request)
    {
        var start = Date(WarehouseLabels.Text(request, "startDate"));
        var end = Date(WarehouseLabels.Text(request, "endDate"));
        var half = WarehouseLabels.Flag(request, "halfDay") ? " (" + Texts.GetOr("hr.leave.half-day", "yarım gün") + ")" : string.Empty;
        return (start == end ? start : $"{start} – {end}") + half;
    }

    /// <summary>Masraf beyanı durumları; metin sözlükten (<c>hr.expense-status.&lt;değer&gt;</c>), yoksa Türkçe kaynak (ADR-0034, İK dilim 19e).</summary>
    public static IReadOnlyList<(string Key, string Label)> ExpenseStatuses => WarehouseLabels.Translate("hr.expense-status", HrAccess.ExpenseStatuses);

    public static string ExpenseStatus(string? key) => ExpenseStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Taslak nötr, onay bekleyen dikkat, onaylanan marka, ödenen başarı, reddedilen kayıp, iptal nötr ton.</summary>
    public static string ExpenseStatusBadge(string? key) => key switch
    {
        "submitted" => "stage-negotiation",
        "approved" => "stage-qualified",
        "paid" => "status-customer",
        "rejected" => "stage-lost",
        _ => "status-inactive",
    };

    /// <summary>Tutar ve para birimi: "1.250,50 TRY".</summary>
    public static string Money(decimal? amount, string? currency) =>
        amount is { } value ? $"{value.ToString("#,##0.00", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"))} {currency}".Trim() : "—";

    /// <summary>Demirbaş durumları; metin sözlükten (<c>hr.asset-status.&lt;değer küçük harf&gt;</c>), yoksa Türkçe kaynak (ADR-0034, İK dilim 19g).</summary>
    public static IReadOnlyList<(string Key, string Label)> AssetStatuses => WarehouseLabels.Translate("hr.asset-status", HrAccess.AssetStatuses);

    public static string AssetStatus(string? key) => AssetStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Depoda başarı, zimmetli marka, bakımda dikkat, kayıp kayıp tonu, hurda nötr.</summary>
    public static string AssetStatusBadge(string? key) => key switch
    {
        "inStock" => "status-customer",
        "assigned" => "stage-qualified",
        "maintenance" => "stage-negotiation",
        "lost" => "stage-lost",
        _ => "status-inactive",
    };

    /// <summary>Zimmet durumları; metin sözlükten (<c>hr.assignment-status.&lt;değer&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> AssignmentStatuses => WarehouseLabels.Translate("hr.assignment-status", HrAccess.AssignmentStatuses);

    public static string AssignmentStatus(string? key) => AssignmentStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string AssignmentStatusBadge(string? key) => key switch
    {
        "active" => "stage-qualified",
        "returned" => "status-customer",
        "lost" => "stage-lost",
        _ => "status-inactive",
    };

    /// <summary>Süreç türleri; metin sözlükten (<c>hr.checklist-kind.&lt;değer&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> ChecklistKinds => WarehouseLabels.Translate("hr.checklist-kind", HrAccess.ChecklistKinds);

    public static string ChecklistKind(string? key) => ChecklistKinds.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Süreç durumları; metin sözlükten (<c>hr.checklist-status.&lt;değer&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> ChecklistStatuses => WarehouseLabels.Translate("hr.checklist-status", HrAccess.ChecklistStatuses);

    public static string ChecklistStatus(string? key) => ChecklistStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string ChecklistStatusBadge(string? key) => key switch
    {
        "open" => "stage-qualified",
        "completed" => "status-customer",
        _ => "status-inactive",
    };

    /// <summary>Görev durumları; metin sözlükten (<c>hr.task-status.&lt;değer&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> TaskStatuses => WarehouseLabels.Translate("hr.task-status", HrAccess.TaskStatuses);

    public static string TaskStatus(string? key) => TaskStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string TaskStatusBadge(string? key) => key switch
    {
        "open" => "stage-negotiation",
        "done" => "status-customer",
        _ => "status-inactive",
    };

    /// <summary>Görev sorumluları; metin sözlükten (<c>hr.responsible.&lt;değer&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> Responsibles => WarehouseLabels.Translate("hr.responsible", HrAccess.ChecklistResponsibles);

    public static string Responsible(string? key) => Responsibles.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Görev türleri; metin sözlükten (<c>hr.task-type.&lt;değer küçük harf&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> TaskTypes => WarehouseLabels.Translate("hr.task-type", HrAccess.ChecklistTaskTypes);

    public static string TaskType(string? key) => TaskTypes.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Anket durumları; metin sözlükten (<c>hr.survey-status.&lt;değer&gt;</c>), yoksa Türkçe kaynak (ADR-0034, İK dilim 19c).</summary>
    public static IReadOnlyList<(string Key, string Label)> SurveyStatuses => WarehouseLabels.Translate("hr.survey-status", HrAccess.SurveyStatuses);

    /// <summary>Soru türleri; metin sözlükten (<c>hr.question-type.&lt;değer küçük harf&gt;</c>), yoksa Türkçe kaynak.</summary>
    public static IReadOnlyList<(string Key, string Label)> QuestionTypes => WarehouseLabels.Translate("hr.question-type", HrAccess.QuestionTypes);

    public static string SurveyStatus(string? key) => SurveyStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string SurveyStatusBadge(string? key) => key switch
    {
        "open" => "stage-qualified",
        "draft" => "stage-negotiation",
        _ => "status-inactive",
    };

    public static string QuestionType(string? key) => QuestionTypes.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;
}
