namespace Modulix.Shared.Logistics;

/// <summary>Müşteri güzergâhının belirli gündeki satış tarifesi ve eşleşen taşıyıcı güzergâhlarına göre marjı.</summary>
public sealed record LaneMarginDto(
    Guid LaneId,
    DateOnly OnDate,
    LaneRateDto? CustomerRate,
    IReadOnlyList<LaneMarginRowDto> Rows,
    int TotalCandidates);

/// <summary>Güzergâh tarifesi (tutar, para birimi ve birim; geçerlilik aralığı kapalıdır, bitiş boşsa süresiz).</summary>
public sealed record LaneRateDto(
    Guid Id,
    DateOnly ValidFrom,
    DateOnly? ValidTo,
    decimal Amount,
    string Currency,
    string Unit);

/// <summary>Bir taşıyıcı güzergâhının maliyeti ve marjı; hesaplanamadıysa <paramref name="Reason"/> nedenini taşır (<see cref="LaneMarginReasons"/>).</summary>
public sealed record LaneMarginRowDto(
    Guid CarrierLaneId,
    Guid CarrierPartyId,
    string CarrierName,
    LaneRateDto? CarrierRate,
    decimal? Margin,
    decimal? MarginPercent,
    string? Reason);

/// <summary>Marjın hesaplanamama nedeni anahtarları.</summary>
public static class LaneMarginReasons
{
    public const string NoSale = "no-sale";
    public const string NoCost = "no-cost";
    public const string CurrencyMismatch = "currency-mismatch";
    public const string UnitMismatch = "unit-mismatch";
}

/// <summary>Tarife birimi anahtarları.</summary>
public static class LaneRateUnits
{
    public const string Trip = "trip";
    public const string Ton = "ton";
    public const string Pallet = "pallet";

    public static readonly IReadOnlyList<string> All = [Trip, Ton, Pallet];
}
