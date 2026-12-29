namespace Modulix.Shared.Crm;

// Segmentasyon ayarı: fiyatı belirleyen firma alanı ve müşteri sınıfları (/api/crm/segmentation).

/// <summary>Fiyatı belirleyebilecek firma alanları.</summary>
public static class SegmentationFields
{
    public const string CustomerGroup = "CustomerGroup";
    public const string CustomerClass = "CustomerClass";
    public const string SalesChannel = "SalesChannel";
}

/// <summary>Müşteri sınıfı. Yeni sınıfta anahtar boş gönderilir; anahtarı sunucu üretir.</summary>
public sealed record CustomerClassDto(string? Key, string Name, bool Active = true);

/// <param name="PublishedLists">Fiyat alanı → o alana bağlı yayımlı segment listesi sayısı.</param>
public sealed record SegmentationSettingsDto(
    string PricingField, IReadOnlyList<CustomerClassDto> Classes, long? Version, IReadOnlyDictionary<string, int> PublishedLists);

public sealed record SaveSegmentationRequest(string PricingField, IReadOnlyList<CustomerClassDto> Classes, long? Version = null);

public sealed record SegmentationPreviewRequest(string PricingField);

public sealed record SegmentationPreviewDto(
    int InactiveLists, IReadOnlyList<string> InactiveValues, int NewFieldLists, int CompaniesWithoutValue);

public sealed record SegmentationOptionsDto(string PricingField, IReadOnlyList<CustomerClassDto> Classes);
