using System.Text.Json.Nodes;

namespace Modulix.Shared.Crm;

// Teklif yönetimi (ADR-0019).
// Status: Draft | Presented | Accepted | Rejected | Expired | Cancelled | Superseded (ticari durum).
// ApprovalStatus: NotRequired | Pending | Approved | Rejected | ChangesRequested (iç onay). DeliveryStatus: NotSent | Pending | Processing | Succeeded | Failed.
// Toplamlar yalnızca sunucudan gelir; istek gövdesindeki tutarlar yok sayılır. Maliyet (UnitCost) yalnızca teklif maliyeti izni olana döner.

public sealed record QuoteDto(
    Guid Id,
    long Version,
    string QuoteNumber,
    Guid FamilyId,
    int RevisionNo,
    string Title,
    string? Description,
    Guid CompanyId,
    Guid? ContactId,
    Guid? OpportunityId,
    Guid? PriceListId,
    Guid? OwnerId,
    string Status,
    string ApprovalStatus,
    string DeliveryStatus,
    string? StatusReason,
    DateOnly IssueDate,
    DateTimeOffset? ValidUntil,
    string Currency,
    string? ReportingCurrency,
    decimal? ExchangeRate,
    DateOnly? ExchangeRateDate,
    bool PriceIncludesTax,
    string DocumentDiscountKind,
    decimal DocumentDiscountValue,
    string? PaymentTerms,
    string? DeliveryTerms,
    string? CommercialTerms,
    string? InternalNotes,
    decimal ListTotal,
    decimal DiscountTotal,
    decimal NetTotal,
    decimal TaxTotal,
    decimal GrossTotal,
    decimal OptionalNet,
    string? RecurringSummary,
    DateTimeOffset? CalculatedAt,
    DateTimeOffset? PresentedAt,
    DateTimeOffset? DecidedAt,
    string? CustomerNameSnapshot,
    List<QuoteScopeItemDto>? ServiceScopeSnapshot = null,
    JsonObject? Custom = null,
    List<QuoteDiscountPolicyDto>? DiscountPolicies = null,
    decimal PolicyDiscountTotal = 0m,
    bool PolicyCapApplied = false,
    decimal PolicyAmountShortfall = 0m);

/// <summary>Teklife kopyalanmış indirim politikası (yüzde ya da tutar). Onay eşiği ve azami toplam yüzdesi yanıtta yer almaz.</summary>
public sealed record QuoteDiscountPolicyDto(
    Guid PolicyId, string Name, decimal? Percent, decimal? Amount, string? Currency, int Priority, bool Stackable,
    string? CustomerGroup = null, bool AutoApplied = false);

/// <summary>Teklifte seçilebilecek (etkin ve bugün geçerli) indirim politikası.</summary>
public sealed record QuoteDiscountPolicyOptionDto(
    Guid Id, string Name, decimal? Percent, decimal? Amount, string? Currency, int Priority, bool Stackable, string? CustomerGroup = null);

/// <summary>Teklifin sunum anında sabitlenen hizmet kapsamı öğesi: faaliyet kodu ve o andaki adı (ADR-0029 Dilim F3).</summary>
public sealed record QuoteScopeItemDto(string Code, string Name);

public sealed record SaveQuoteRequest(
    string Title,
    Guid CompanyId,
    string? Description = null,
    Guid? ContactId = null,
    Guid? OpportunityId = null,
    Guid? PriceListId = null,
    Guid? OwnerId = null,
    DateOnly? IssueDate = null,
    DateTimeOffset? ValidUntil = null,
    string Currency = "TRY",
    string? ReportingCurrency = null,
    decimal? ExchangeRate = null,
    DateOnly? ExchangeRateDate = null,
    bool PriceIncludesTax = false,
    string DocumentDiscountKind = "None",
    decimal DocumentDiscountValue = 0m,
    string? PaymentTerms = null,
    string? DeliveryTerms = null,
    string? CommercialTerms = null,
    string? InternalNotes = null,
    long? Version = null,
    JsonObject? Custom = null,
    IReadOnlyList<Guid>? DiscountPolicyIds = null);

public sealed record QuoteLineDto(
    Guid Id,
    long Version,
    Guid QuoteId,
    Guid StableKey,
    int Position,
    string? GroupName,
    string Kind,
    Guid? ProductId,
    string? ProductCode,
    string Name,
    string? Description,
    decimal Quantity,
    Guid? UnitId,
    string? UnitName,
    decimal UnitPrice,
    string DiscountKind,
    decimal DiscountValue,
    decimal TaxRatePercent,
    string? TaxCode,
    string Role,
    bool IsSelected,
    Guid? ParentStableKey,
    string? RecurringPeriod,
    decimal? UnitCost,
    bool Included,
    decimal ListAmount,
    decimal LineDiscount,
    decimal DocumentDiscountShare,
    decimal Net,
    decimal Tax,
    decimal Gross,
    JsonObject? Custom = null,
    Guid? SourceRuleId = null,
    string? SurchargePresentation = null,
    Guid? SourceComponentId = null,
    string? PropertySummary = null,
    bool? PriceOverridden = null,
    Guid? VolumeDiscountListId = null,
    string? VolumeDiscountListName = null,
    decimal VolumeDiscountPercent = 0m,
    decimal VolumeDiscountUnitAmount = 0m,
    decimal VolumeDiscount = 0m,
    decimal PolicyDiscount = 0m);

/// <summary>UnitPrice boşsa ürün satırında fiyat listeden sunucuca hesaplanır; dolu ve listeden farklıysa elle fiyat izni gerekir.</summary>
public sealed record SaveQuoteLineRequest(
    Guid? QuoteId = null,
    string? Name = null,
    string Kind = "Product",
    Guid? ProductId = null,
    decimal Quantity = 1m,
    decimal? UnitPrice = null,
    Guid? UnitId = null,
    string DiscountKind = "None",
    decimal DiscountValue = 0m,
    decimal TaxRatePercent = 0m,
    string? TaxCode = null,
    string Role = "Standard",
    bool IsSelected = false,
    Guid? ParentStableKey = null,
    string? RecurringPeriod = null,
    string? Description = null,
    string? GroupName = null,
    int Position = 0,
    decimal? UnitCost = null,
    long? Version = null,
    JsonObject? Custom = null,
    IReadOnlyList<QuoteLinePropertyInputDto>? Properties = null);

/// <summary>Teklif satırına yazılan ürün ailesi özellik değeri (anahtar + değer; değer metin olarak taşınır, tür sunucuda doğrulanır).</summary>
public sealed record QuoteLinePropertyInputDto(string Key, string? Value);

/// <summary>Satırda saklanan özellik değeri; ad, tür ve seçenek etiketi yazıldığı andaki anlık kopyadır.</summary>
public sealed record QuoteLinePropertyValueDto(
    Guid QuoteLineId, string PropertyKey, string PropertyName, string DataType, string? Value, string? OptionLabel);

/// <summary>Ürünün ailesinden gelen, satırda sorulacak etkin özellik (aktif ve gizli olmayan).</summary>
public sealed record QuoteLinePropertyDefinitionDto(
    string Key, string Name, string DataType, string? DefaultValue, bool IsRequired, decimal? MinValue, decimal? MaxValue, int? MaxLength,
    int SortOrder, IReadOnlyList<QuoteLinePropertyOptionDto> Options);

public sealed record QuoteLinePropertyOptionDto(string Key, string Label);

/// <summary>Durum geçişi isteği; <see cref="Version"/> eşzamanlılık için zorunludur, <see cref="Reason"/> reddetme/iptal/değişiklik isteğinde zorunludur.</summary>
public sealed record QuoteTransitionRequest(long Version, string? Reason = null);

public sealed record ReviseQuoteRequest(string Reason);

/// <summary>Fırsatın esas teklifini seçer (boş = kaldır); <see cref="Version"/> fırsatın sürümüdür.</summary>
public sealed record SetPrimaryQuoteRequest(long Version, Guid? QuoteId);

public sealed record QuoteHistoryDto(Guid Id, string Kind, DateTimeOffset At, Guid? ActorId, string? FromStatus, string? ToStatus, string? Reason);

/// <summary>Kullanıcının görebildiği eylem; Allowed=false ise Message nedenini açıklar.</summary>
public sealed record QuoteActionStateDto(string Action, bool Allowed, string? Code, string? Message);
