using System.Globalization;
using Modulix.Shared.Orders;

namespace Modulix.Web.Services;

/// <summary>Sipariş ekranlarının etiketleri; anahtarlar sunucudaki <c>OrderStatus</c>, <c>HandoverStatus</c> ve <c>FulfillmentStatus</c> ile aynıdır.</summary>
public static class OrderLabels
{
    /// <summary>Etkin dildeki metin: `orders.{grup}.{anahtar küçük harf}`; sözlükte yoksa Türkçe kaynak metin gösterilir (ADR-0034).</summary>
    public static string Of(string group, string key, string fallback) =>
        Texts.GetOr($"orders.{group}.{key.ToLowerInvariant()}", fallback);

    private static IReadOnlyList<(string Key, string Label)> Translate(string group, (string Key, string Label)[] source) =>
        [.. source.Select(x => (x.Key, Of(group, x.Key.StartsWith('-') ? "desc-" + x.Key[1..] : x.Key, x.Label)))];

    public static IReadOnlyList<(string Key, string Label)> Statuses => Translate("status", StatusesSource);

    private static readonly (string Key, string Label)[] StatusesSource =
    [
        ("Draft", "Taslak"), ("PendingApproval", "Onay bekliyor"), ("Approved", "Onaylandı"), ("Cancelled", "İptal edildi"), ("Closed", "Kapatıldı"),
    ];

    public static IReadOnlyList<(string Key, string Label)> Handovers => Translate("handover", HandoversSource);

    private static readonly (string Key, string Label)[] HandoversSource =
    [
        ("NotStarted", "Devir başlamadı"), ("Preparing", "Devir hazırlanıyor"), ("Ready", "Devre hazır"), ("Sent", "Operasyona gönderildi"),
        ("InfoRequested", "Bilgi bekleniyor"), ("Accepted", "Operasyon kabul etti"),
    ];

    public static IReadOnlyList<(string Key, string Label)> Fulfillments => Translate("fulfillment", FulfillmentsSource);

    private static readonly (string Key, string Label)[] FulfillmentsSource =
    [
        ("NotStarted", "Başlamadı"), ("Planned", "Planlandı"), ("Partial", "Kısmen gerçekleşti"), ("Completed", "Tamamlandı"),
    ];

    public static IReadOnlyList<(string Key, string Label)> LineKinds => Translate("line-kind", LineKindsSource);

    private static readonly (string Key, string Label)[] LineKindsSource =
        [("Product", "Ürün"), ("Service", "Hizmet"), ("Package", "Paket"), ("Free", "Serbest kalem"), ("Expense", "Masraf")];

    public static IReadOnlyList<(string Key, string Label)> AcceptanceMethods => Translate("acceptance", AcceptanceMethodsSource);

    private static readonly (string Key, string Label)[] AcceptanceMethodsSource =
        [("Portal", "Müşteri sayfasından"), ("Manual", "Satış kullanıcısı kaydetti"), ("Direct", "Doğrudan sipariş")];

    public static IReadOnlyList<(string Key, string Label)> Sorts => Translate("sort", SortsSource);

    private static readonly (string Key, string Label)[] SortsSource =
    [
        ("-createdAt", "En yeni"), ("createdAt", "En eski"), ("number", "Numara (artan)"), ("-number", "Numara (azalan)"),
        ("deliveryDate", "Teslim tarihi (yakın)"), ("-deliveryDate", "Teslim tarihi (uzak)"), ("title", "Başlık (A-Z)"),
    ];

    public static IReadOnlyList<(string Key, string Label)> JobStatuses => Translate("job-status", JobStatusesSource);

    private static readonly (string Key, string Label)[] JobStatusesSource =
    [
        ("AwaitingAssignment", "Atama bekliyor"), ("Planned", "Planlandı"), ("InProgress", "Devam ediyor"), ("Completed", "Tamamlandı"), ("Cancelled", "İptal edildi"),
    ];

    public static IReadOnlyList<(string Key, string Label)> JobKinds => Translate("job-kind", JobKindsSource);

    private static readonly (string Key, string Label)[] JobKindsSource =
        [("Delivery", "Teslimat"), ("Service", "Hizmet başlangıcı"), ("Mixed", "Karma"), ("Other", "Diğer")];

    public static IReadOnlyList<(string Key, string Label)> Priorities => Translate("priority", PrioritiesSource);

    private static readonly (string Key, string Label)[] PrioritiesSource =
        [("Low", "Düşük"), ("Normal", "Normal"), ("High", "Yüksek"), ("Urgent", "Acil")];

    public static IReadOnlyList<(string Key, string Label)> JobSorts => Translate("job-sort", JobSortsSource);

    private static readonly (string Key, string Label)[] JobSortsSource =
    [
        ("-createdAt", "En yeni"), ("plannedEnd", "Planlanan bitiş (yakın)"), ("-plannedEnd", "Planlanan bitiş (uzak)"), ("number", "Numara (artan)"), ("title", "Başlık (A-Z)"),
    ];

    public static string JobBadge(string status) => status switch
    {
        "Completed" => "won",
        "InProgress" => "onhold",
        "AwaitingAssignment" => "lost",
        "Cancelled" => "cancelled",
        _ => "open",
    };

    public static string JobAction(string key) => Of("job-action", key, key switch
    {
        "assign" => "Ata",
        "start" => "Başlat",
        "complete" => "Tamamla",
        "cancel" => "İptal et",
        _ => key,
    });

    public static string JobHistory(string kind) => Of("job-history", kind, kind switch
    {
        "Generated" => "Devir kabulünden üretildi",
        "CreatedManually" => "Elle açıldı",
        "Assigned" => "Atama yapıldı",
        "Started" => "Başlatıldı",
        "Completed" => "Tamamlandı",
        "Cancelled" => "İptal edildi",
        "DependencyAdded" => "Bağımlılık eklendi",
        "DependencyRemoved" => "Bağımlılık kaldırıldı",
        "UnassignedAlert" => "Atama bekleme takibi açıldı",
        "OverdueAlert" => "Gecikme takibi açıldı",
        _ => kind,
    });

    public static string Label(IReadOnlyList<(string Key, string Label)> list, string? key) =>
        list.FirstOrDefault(x => x.Key == key).Label ?? key ?? "—";

    public static string StatusBadge(string status) => status switch
    {
        "Approved" => "won",
        "PendingApproval" => "onhold",
        "Cancelled" => "cancelled",
        "Closed" => "lost",
        _ => "open",
    };

    public static string HandoverBadge(string status) => status switch
    {
        "Accepted" => "won",
        "Sent" or "Ready" => "onhold",
        "InfoRequested" => "lost",
        _ => "open",
    };

    public static string FulfillmentBadge(string status) => status switch
    {
        "Completed" => "won",
        "Partial" or "Planned" => "onhold",
        _ => "open",
    };

    public static IReadOnlyList<(string Key, string Label)> ChangeStatuses => Translate("change-status", ChangeStatusesSource);

    private static readonly (string Key, string Label)[] ChangeStatusesSource =
        [("Pending", "Karar bekliyor"), ("Approved", "Onaylandı ve uygulandı"), ("Rejected", "Reddedildi"), ("Withdrawn", "Geri çekildi")];

    public static string ChangeBadge(string status) => status switch
    {
        "Approved" => "won",
        "Pending" => "onhold",
        "Rejected" => "lost",
        _ => "cancelled",
    };

    public static IReadOnlyList<(string Key, string Label)> HeaderFields => Translate("header-field", HeaderFieldsSource);

    private static readonly (string Key, string Label)[] HeaderFieldsSource =
    [
        ("deliveryAddress", "Teslimat adresi"), ("location", "Lokasyon"), ("plannedStartDate", "Planlanan başlangıç"), ("plannedDeliveryDate", "Planlanan teslim"),
        ("paymentTerms", "Ödeme koşulları"), ("deliveryTerms", "Teslimat koşulları"), ("commercialTerms", "Ticari koşullar"),
        ("commitments", "Müşteriye verilen taahhütler"), ("operationsNotes", "Operasyon notları"),
    ];

    public static string Action(string key) => Of("action", key, key switch
    {
        "submit-for-approval" => "Onaya gönder",
        "withdraw-approval" => "Onayı geri çek",
        "approve" => "Onayla",
        "return-to-draft" => "Taslağa geri gönder",
        "cancel" => "Siparişi iptal et",
        "close" => "Siparişi kapat",
        "force-close" => "Zorla kapat",
        _ => key,
    });

    public static bool IsPrimary(string key) => key is "submit-for-approval" or "approve" or "close";

    public static bool IsDanger(string key) => key is "cancel" or "force-close";

    public static string History(string kind) => Of("history", kind, kind switch
    {
        "CreatedFromQuote" => "Kabul edilmiş tekliften oluşturuldu",
        "CreatedDirect" => "Doğrudan sipariş oluşturuldu",
        "DirectUpdated" => "Sipariş ve kalemleri güncellendi",
        "SubmittedForApproval" => "Onaya gönderildi",
        "ApprovalWithdrawn" => "Onay geri çekildi",
        "Approved" => "Onaylandı",
        "ReturnedToDraft" => "Onaydan taslağa geri gönderildi",
        "Cancelled" => "İptal edildi",
        "Closed" => "Kapatıldı",
        "ForceClosed" => "Kalan yükümlülükle zorla kapatıldı",
        "ChangeRequested" => "Değişiklik talebi açıldı",
        "ChangeApplied" => "Değişiklik talebi onaylandı ve uygulandı",
        "ChangeRejected" => "Değişiklik talebi reddedildi",
        "ChangeWithdrawn" => "Değişiklik talebi geri çekildi",
        "HandoverChanged" => "Satış devri durumu değişti",
        "DeliveryPlanned" => "Teslimat planlandı",
        "Delivered" => "Teslimat kaydedildi",
        "DeliveryFailed" => "Teslimat başarısız",
        "DeliveryRescheduled" => "Teslimat yeniden planlandı",
        "DeliveryCancelled" => "Teslimat iptal edildi",
        "EvidenceAdded" => "Teslim kanıtı eklendi",
        "ServicePlanned" => "Hizmet başlangıcı planlandı",
        "ServiceStarted" => "Hizmet başladı",
        "ServiceConfirmed" => "Müşteri başlangıcı onayladı",
        "ServiceCompleted" => "Hizmet tamamlandı",
        "FulfillmentChanged" => "Gerçekleşme durumu değişti",
        "ShipmentNotice" => "Sevkiyat teslim bildirimi",
        "StockIssueNotice" => "Depo çıkışı bildirimi",
        _ => kind,
    });

    /// <summary>Sevkiyat teslim bildiriminin okunur metni: sonuç, teslim alan, hasar, eksik ve neden.</summary>
    public static string ShipmentNotice(ShipmentNoticeDto notice)
    {
        List<string> parts =
        [
            notice.Outcome switch
            {
                "partial" => Of("notice", "partial", "Sevkiyat kısmen teslim edildi"),
                "failed" => Of("notice", "failed", "Sevkiyat teslim edilemedi"),
                _ => Of("notice", "delivered", "Sevkiyat teslim edildi"),
            },
        ];
        if (!string.IsNullOrEmpty(notice.ReceivedBy)) { parts.Add(Texts.Get("orders.notice.receiver", notice.ReceivedBy)); }
        if (notice.Damaged) { parts.Add(Texts.Get("orders.notice.damaged")); }
        if (notice.Shortage) { parts.Add(Texts.Get("orders.notice.shortage")); }
        if (!string.IsNullOrEmpty(notice.FailureReason)) { parts.Add(Texts.Get("orders.notice.reason", notice.FailureReason)); }
        return string.Join(" · ", parts);
    }

    /// <summary>Depo çıkışı satırının okunur metni: kalem, miktar, birim ve teslimat numarası.</summary>
    public static string StockIssue(StockIssueNoticeDto issue) => Texts.Get(
        issue.Reversed ? "orders.notice.stock-reversed" : "orders.notice.stock-issued",
        $"{issue.StockItemCode} {issue.StockItemName}".Trim(), Quantity(issue.Quantity, issue.UnitName), issue.DeliveryNumber);

    /// <summary>Tutar; izin yoksa (null) gizli olduğu söylenir. Para birimleri karıştırılmaz: her tutar kendi para biriminde gösterilir.</summary>
    public static string Money(decimal? amount, string currency) =>
        amount is { } value ? $"{value.ToString("N2", Regional.Numbers)} {currency}" : Texts.Get("orders.hidden");

    public static string Quantity(decimal value, string? unit) => $"{value.ToString("#,##0.############################", Regional.Numbers)} {unit}".TrimEnd();

    public static string Date(DateOnly? date) => date is { } d ? d.ToString(Regional.DatePattern, CultureInfo.InvariantCulture) : "—";
}
