namespace Modulix.Shared.Crm;

// Segmentasyon ayarı: fiyatı belirleyen firma alanı ve müşteri sınıfları (/api/crm/segmentation).

/// <summary>Fiyatı belirleyebilecek firma alanları.</summary>
public static class SegmentationFields
{
    public const string CustomerGroup = "CustomerGroup";
    public const string CustomerClass = "CustomerClass";
    public const string SalesChannel = "SalesChannel";
}

/// <summary>Müşteri sınıfının belirlenme yöntemi.</summary>
public static class SegmentationMethods
{
    public const string Manual = "Manual";
    public const string TurnoverShare = "TurnoverShare";
    public const string FixedAmount = "FixedAmount";
}

/// <summary>Otomatik yöntemde satışı olmayan firmaya ne yapılacağı.</summary>
public static class SegmentationUnclassified
{
    public const string None = "Unclassified";
    public const string Lowest = "Lowest";
}

/// <summary>Müşteri sınıfı. Yeni sınıfta anahtar boş gönderilir; anahtarı sunucu üretir.</summary>
/// <param name="SharePercent">Ciro payı yönteminde kümülatif üst sınır (%).</param>
/// <param name="MinAmount">Sabit tutar yönteminde alt tutar eşiği.</param>
public sealed record CustomerClassDto(
    string? Key, string Name, bool Active = true, decimal? SharePercent = null, decimal? MinAmount = null);

/// <param name="PublishedLists">Fiyat alanı → o alana bağlı yayımlı segment listesi sayısı.</param>
/// <param name="Currency">Firmanın para birimi (sabit tutar eşikleri bu birimdedir).</param>
/// <param name="LastRunAt">Son otomatik hesap; ayar kaydedilince boşalır.</param>
/// <param name="LastRunSkippedCount">Son hesapta kuru bulunamadığı için toplama girmeyen fırsat sayısı.</param>
public sealed record SegmentationSettingsDto(
    string PricingField, IReadOnlyList<CustomerClassDto> Classes, long? Version, IReadOnlyDictionary<string, int> PublishedLists,
    string ClassMethod = SegmentationMethods.Manual, int PeriodMonths = 12, string UnclassifiedMode = SegmentationUnclassified.None,
    string Currency = "TRY", DateTimeOffset? LastRunAt = null, int LastRunSkippedCount = 0);

/// <summary>Verilmeyen (null) yöntem, dönem ve satışı olmayan seçeneği saklandığı gibi kalır.</summary>
public sealed record SaveSegmentationRequest(
    string PricingField, IReadOnlyList<CustomerClassDto> Classes, long? Version = null, string? ClassMethod = null,
    int? PeriodMonths = null, string? UnclassifiedMode = null);

public sealed record SegmentationPreviewRequest(string PricingField);

public sealed record SegmentationPreviewDto(
    int InactiveLists, IReadOnlyList<string> InactiveValues, int NewFieldLists, int CompaniesWithoutValue);

public sealed record SegmentationOptionsDto(
    string PricingField, IReadOnlyList<CustomerClassDto> Classes, string ClassMethod = SegmentationMethods.Manual);
