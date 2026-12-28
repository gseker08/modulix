namespace Modulix.Shared.Crm;

// Fırsat yönetimi sözleşmeleri (ADR-0017). Durum ve kapanış değişiklikleri genel PUT ile değil eylem uç noktalarıyla yapılır
// (/api/crm/opportunities/{id}/stage|win|lose|cancel|hold|resume|reopen); her eylem kaydın sürümünü ister.

/// <summary>Fırsat yaşam döngüsü durumu. Aşama kategorisiyle ilişkisi: Kazanıldı ↔ "won", Kaybedildi ↔ "lost"; diğerleri "open" aşamada durur.</summary>
public static class OpportunityStatus
{
    public const string Open = "Open";
    public const string OnHold = "OnHold";
    public const string Won = "Won";
    public const string Lost = "Lost";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Open, OnHold, Won, Lost, Cancelled];

    public static bool IsClosed(string status) => status is Won or Lost or Cancelled;

    public static string Label(string status) => status switch
    {
        Open => "Açık",
        OnHold => "Beklemede",
        Won => "Kazanıldı",
        Lost => "Kaybedildi",
        Cancelled => "İptal edildi",
        _ => status,
    };
}

/// <summary>Müşteri bütçesinin durumu: bilinmeyen bütçe ile bütçenin olmaması aynı şey değildir.</summary>
public static class OpportunityBudgetStatus
{
    public const string Unknown = "Unknown";
    public const string Unconfirmed = "Unconfirmed";
    public const string Confirmed = "Confirmed";
    public const string None = "None";

    public static IReadOnlyList<string> All { get; } = [Unknown, Unconfirmed, Confirmed, None];

    public static string Label(string status) => status switch
    {
        Unknown => "Bilinmiyor",
        Unconfirmed => "Doğrulanmadı",
        Confirmed => "Doğrulandı",
        None => "Bütçe yok",
        _ => status,
    };
}

/// <summary>Fırsat–kişi ilişkisindeki roller.</summary>
public static class OpportunityContactRoles
{
    public static IReadOnlyList<string> All { get; } =
        ["DecisionMaker", "BudgetOwner", "TechnicalEvaluator", "Purchaser", "EndUser", "Champion", "Other"];

    public static string Label(string role) => role switch
    {
        "DecisionMaker" => "Karar verici",
        "BudgetOwner" => "Bütçe sahibi",
        "TechnicalEvaluator" => "Teknik değerlendirici",
        "Purchaser" => "Satın almacı",
        "EndUser" => "Son kullanıcı",
        "Champion" => "İç destekçi",
        "Other" => "Diğer",
        _ => role,
    };
}

public sealed record OpportunityContactDto(
    Guid Id, long Version, Guid OpportunityId, Guid ContactId, string? ContactName, IReadOnlyList<string> Roles, bool IsPrimary, string? Note);

public sealed record SaveOpportunityContactRequest(
    Guid OpportunityId, Guid ContactId, IReadOnlyList<string>? Roles = null, bool IsPrimary = false, string? Note = null, long? Version = null);

/// <summary>
/// Fırsattaki rakip satırı. <paramref name="CompetitorId"/> rakip ana kaydına bağdır (boş olabilir: eski satırlar ve yalnız adla eklenenler);
/// güçlü/zayıf yön fırsata özgüdür.
/// </summary>
public sealed record OpportunityCompetitorDto(
    Guid Id, long Version, Guid OpportunityId, string Name, string? Strengths, string? Weaknesses, decimal? AlternativeAmount,
    string? AlternativeCurrency, string? Notes, Guid? CompetitorId = null);

/// <summary>
/// Rakip satırı kaydı. <paramref name="CompetitorId"/> verilirse rakip etkin olmalı ve <paramref name="Name"/> ana kayıttan kopyalanır (boş bırakılabilir);
/// verilmezse <paramref name="Name"/> zorunludur ve ad etkin bir rakiple eşleşirse sunucu bağlar.
/// </summary>
public sealed record SaveOpportunityCompetitorRequest(
    Guid OpportunityId, string? Name = null, string? Strengths = null, string? Weaknesses = null, decimal? AlternativeAmount = null,
    string? AlternativeCurrency = null, string? Notes = null, long? Version = null, Guid? CompetitorId = null);

/// <summary>
/// Fırsat ürün satırı. Fiyat, indirim ve satır tutarı hassas alandır: tutar izni olmayan kullanıcıda boş döner.
/// <paramref name="LineTotal"/> yalnızca sunucuda hesaplanır. <paramref name="PriceOverridden"/> birim fiyatın elle verildiğini gösterir
/// (null: bilinmiyor); hacim indirimi alanlarını yalnızca sunucu yazar.
/// </summary>
public sealed record OpportunityLineDto(
    Guid Id, long Version, Guid OpportunityId, int Position, Guid? ProductId, string? ProductCode, string Name, Guid? UnitId, string? UnitName,
    decimal Quantity, decimal? UnitPrice, string? DiscountKind, decimal? DiscountValue, decimal? LineTotal, string? Description,
    bool? PriceOverridden = null, Guid? VolumeDiscountListId = null, string? VolumeDiscountListName = null, decimal? VolumeDiscountPercent = null,
    decimal? VolumeDiscountUnitAmount = null, decimal? VolumeDiscount = null);

/// <summary>
/// Fırsat ürün satırı kaydı. Katalog ürünü seçilirse ürün kodu ve ad üründen kopyalanır; serbest satırda <paramref name="Name"/> zorunludur.
/// Tutar izni olmayan kullanıcı <paramref name="UnitPrice"/>, <paramref name="DiscountKind"/> ve <paramref name="DiscountValue"/> gönderemez:
/// birim fiyat sunucuda fırsatın fiyat listesinden çözülür.
/// </summary>
public sealed record SaveOpportunityLineRequest(
    Guid OpportunityId, string? Name = null, Guid? ProductId = null, Guid? UnitId = null, string? UnitName = null, decimal Quantity = 1m,
    decimal? UnitPrice = null, string? DiscountKind = null, decimal? DiscountValue = null, string? Description = null, int? Position = null,
    long? Version = null);

// ---- Eylemler

public sealed record ChangeOpportunityStageRequest(long Version, string Stage, string? Note = null);

public sealed record WinOpportunityRequestDto(
    long Version, DateOnly? ActualCloseDate = null, decimal? WonAmount = null, string? WonCurrency = null, string? Reason = null,
    string? HandoverNote = null, string? Stage = null);

public sealed record LoseOpportunityRequestDto(
    long Version, string Reason, string? Note = null, Guid? WinningCompetitorId = null, DateOnly? RecontactDate = null, bool CreateFollowUp = false);

public sealed record CancelOpportunityRequest(long Version, string Reason);

public sealed record HoldOpportunityRequest(long Version, string Reason, DateOnly ReviewDate);

public sealed record ResumeOpportunityRequest(long Version, string? Note = null);

public sealed record ReopenOpportunityRequestDto(long Version, string Reason, string Stage, DateOnly ExpectedCloseDate, int? Probability = null);

/// <summary>Eylem sonucu. <see cref="OpenActivities"/>: kapanıştan sonra fırsata bağlı açık aktivite sayısı (silinmez, açık kalır).</summary>
public sealed record OpportunityActionResultDto(
    OpportunityDto Opportunity, int OpenActivities, Guid? FollowUpActivityId, string? FollowUpWarning);

public sealed record OpportunityHistoryDto(
    Guid Id, string Kind, DateTimeOffset At, Guid? ChangedBy, int Cycle, string? FromStage, string? ToStage, string? FromStatus,
    string? ToStatus, DateOnly? FromCloseDate, DateOnly? ToCloseDate, string? Reason, string? Details);

/// <summary><see cref="StageRequirements"/>: aşama anahtarı → o aşamaya geçerken dolu olması gereken kayıt alanları.</summary>
public sealed record OpportunitySettingsDto(int StaleDays, IReadOnlyDictionary<string, IReadOnlyList<string>>? StageRequirements = null);

// ---- Rapor

/// <summary>Para birimi bazında toplam. Farklı para birimleri toplanmaz; kur dönüşümü yoktur.</summary>
public sealed record OpportunityCurrencyTotal(string Currency, int Count, decimal? Amount, decimal? Weighted, int UnknownAmountCount, int NoProbabilityCount);

public sealed record StageSummary(string Stage, int Count, IReadOnlyList<OpportunityCurrencyTotal> Totals, double? AverageDaysInStage);

public sealed record OwnerSummary(Guid? OwnerId, int OpenCount, int WonCount, int LostCount, IReadOnlyList<OpportunityCurrencyTotal> OpenTotals);

public sealed record MonthForecast(string Month, IReadOnlyList<OpportunityCurrencyTotal> Totals);

public sealed record ReasonCount(string Key, int Count);

public sealed record CompetitorLoss(Guid CompetitorId, string? Name, int Count);

public sealed record PostponedOpportunity(Guid Id, string Title, int ChangeCount, DateOnly? ExpectedCloseDate);

public sealed record AttentionItem(Guid Id, string OpportunityNumber, string Title, Guid? OwnerId, DateOnly? Date);

/// <summary>
/// Fırsat raporu. Tüm değerler çağıranın izin ve veri kapsamındaki fırsatlardan hesaplanır (kayıt boru hattı); tutar izni yoksa
/// tutar alanları null döner. Rapor bir istekte en fazla 5000 fırsat okur (<see cref="Truncated"/>). Tanımlar <see cref="Definitions"/>'tadır.
/// </summary>
public sealed record OpportunityReportDto(
    DateOnly From,
    DateOnly To,
    bool Truncated,
    bool AmountsVisible,
    int OpenCount,
    int OnHoldCount,
    IReadOnlyList<OpportunityCurrencyTotal> OpenTotals,
    IReadOnlyList<StageSummary> ByStage,
    IReadOnlyList<OwnerSummary> ByOwner,
    IReadOnlyList<MonthForecast> Forecast,
    int WonCount,
    int LostCount,
    int CancelledCount,
    double? WinRate,
    IReadOnlyList<OpportunityCurrencyTotal> WonTotals,
    double? AverageCycleDays,
    IReadOnlyList<ReasonCount> LossReasons,
    IReadOnlyList<CompetitorLoss> CompetitorLosses,
    IReadOnlyList<AttentionItem> Overdue,
    IReadOnlyList<AttentionItem> NoNextAction,
    IReadOnlyList<AttentionItem> Inactive,
    IReadOnlyList<PostponedOpportunity> Postponed,
    IReadOnlyList<string> Definitions);
