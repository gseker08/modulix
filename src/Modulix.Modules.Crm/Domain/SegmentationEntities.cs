namespace Modulix.Modules.Crm.Domain;

// Segmentasyon politikası: fiyatı belirleyen firma alanı ve tenant'ın tanımladığı müşteri sınıfları.

/// <summary>Segmentasyon sabitleri. Alan adları saklanan teknik değerlerdir; değiştirmeyin.</summary>
public static class SegmentationRules
{
    public const string FieldCustomerGroup = "CustomerGroup";
    public const string FieldCustomerClass = "CustomerClass";
    public const string FieldSalesChannel = "SalesChannel";

    public const string MethodManual = "Manual";
    public const string MethodTurnoverShare = "TurnoverShare";
    public const string MethodFixedAmount = "FixedAmount";
    public const string UnclassifiedNone = "Unclassified";
    public const string UnclassifiedLowest = "Lowest";
    public const int DefaultPeriodMonths = 12;
    public const int MaxPeriodMonths = 120;

    public const int MinClasses = 2;
    public const int MaxClasses = 10;

    /// <summary>Pasifler dahil saklanabilecek toplam sınıf sayısı.</summary>
    public const int MaxStoredClasses = 50;

    public const int ClassNameMaxLength = 60;

    public static IReadOnlyList<string> PricingFields { get; } = [FieldCustomerGroup, FieldCustomerClass, FieldSalesChannel];

    public static IReadOnlyList<string> ClassMethods { get; } = [MethodManual, MethodTurnoverShare, MethodFixedAmount];

    public static IReadOnlyList<string> UnclassifiedModes { get; } = [UnclassifiedNone, UnclassifiedLowest];
}

/// <summary>Tenant'ın müşteri sınıfı. Anahtarı sunucu üretir ve değişmez; kullanılan sınıf silinmez, pasife alınır.</summary>
/// <param name="SharePercent">Ciro payı yönteminde kümülatif ciro payının üst sınırı (%).</param>
/// <param name="MinAmount">Sabit tutar yönteminde sınıfa girmek için gereken en az ciro (firmanın para biriminde).</param>
public sealed record CustomerClassDefinition(string Key, string Name, bool Active, decimal? SharePercent = null, decimal? MinAmount = null);

/// <summary>
/// Segmentasyon politikası; tenant başına en çok bir satır. Satır yoksa varsayılan geçerlidir: fiyat alanı müşteri grubu, yöntem elle,
/// sınıf yok. Yöntem, dönem, satışı olmayan ve son hesap sütunları otomatik sınıflandırma içindir.
/// </summary>
public sealed class SegmentationPolicy : CrmEntity
{
    public string PricingField { get; internal set; } = SegmentationRules.FieldCustomerGroup;

    public string ClassMethod { get; internal set; } = SegmentationRules.MethodManual;

    public int PeriodMonths { get; internal set; } = SegmentationRules.DefaultPeriodMonths;

    public string UnclassifiedMode { get; internal set; } = SegmentationRules.UnclassifiedNone;

    /// <summary><see cref="CustomerClassDefinition"/> dizisi (JSON), sınıf sırasıyla.</summary>
    public string ClassesJson { get; internal set; } = "[]";

    public DateTimeOffset? LastRunAt { get; internal set; }

    public int LastRunSkippedCount { get; internal set; }
}
