namespace Modulix.Shared.Accounting;

/// <summary>Para birimi için değerleme kuru (1 birim = kaç TRY).</summary>
public sealed record FxRateInput(string Currency, decimal? Rate);

/// <summary>Kur değerlemesi isteği (önizleme ve onay). <paramref name="CompanyId"/> verilmezse aktif şirket.</summary>
public sealed record FxRevaluationRequest(Guid? CompanyId, DateOnly? Date, IReadOnlyList<FxRateInput>? Rates);

/// <summary>Değerleme iptali gerekçesi.</summary>
public sealed record CancelFxRevaluationRequest(string? Reason);

/// <summary>Açık kalemi olan para birimi: hesapta kullanılan kur (yoksa null) ve kayıtlı kurun tarihi.</summary>
public sealed record FxRateDto(string Currency, decimal? Rate, decimal? QuoteRate, DateOnly? QuoteDate);

/// <summary>Cari, taraf (<c>receivable</c> ya da <c>payable</c>) ve para birimi bazında açık tutar, defter değeri, değerlenmiş tutar ve fark.</summary>
public sealed record FxRevaluationRowDto(
    string Side, Guid AccountId, string? AccountName, string Currency, decimal OpenAmount, decimal BookValue, decimal? ValuedAmount, decimal? Difference);

/// <summary>Değerlemeye girmeyen kalem. <paramref name="Reason"/>: <c>no-journal</c>, <c>no-rate</c>, <c>advance</c> ya da <c>return-surplus</c>.</summary>
public sealed record FxExcludedDto(string Reason, string? DocumentNumber, string? AccountName, string Currency, decimal Amount);

/// <summary>Aynı tarihin etkin değerlemesi ve ilk fişi.</summary>
public sealed record FxRevaluationRunDto(Guid RunId, Guid EntryId);

public sealed record FxRevaluationPreviewDto(
    Guid CompanyId, DateOnly Date, IReadOnlyList<FxRateDto> Rates, IReadOnlyList<FxRevaluationRowDto> Rows, IReadOnlyList<FxExcludedDto> Excluded,
    IReadOnlyList<string> MissingAccounts, FxRevaluationRunDto? ActiveRun, decimal TotalGain, decimal TotalLoss, bool HasDifference);

/// <summary>Yazılan (ya da iptal edilen) değerleme: değerleme fişleri ve ertesi günkü ters fişleri.</summary>
public sealed record FxRevaluationResultDto(Guid RunId, IReadOnlyList<Guid> EntryIds, IReadOnlyList<Guid> ReversalEntryIds);
