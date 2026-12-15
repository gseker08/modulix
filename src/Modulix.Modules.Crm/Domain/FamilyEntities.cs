namespace Modulix.Modules.Crm.Domain;

// Ürün ailesi (ürün kategorisi ağacı) özellikleri: aile düğümüne tanımlanır, torun ailelere kalıtılır. Kayıt boru hattından geçer; tenant tablosu (RLS'li).

/// <summary>Aile özelliği sabitleri: veri türleri ve uzunluk sınırları.</summary>
public static class FamilyPropertyRules
{
    public const string Choice = "Choice";
    public const string Text = "Text";
    public const string Integer = "Integer";
    public const string Decimal = "Decimal";
    public const string YesNo = "YesNo";

    public static readonly IReadOnlyList<string> DataTypes = [Choice, Text, Integer, Decimal, YesNo];

    public const int KeyMaxLength = 60;
    public const int NameMaxLength = 100;
    public const int OptionLabelMaxLength = 100;
    public const int DataTypeMaxLength = 10;
    public const int DefaultValueMaxLength = 2000;

    /// <summary>Metin özelliğinde en çok uzunluk verilmediyse kullanılan değer.</summary>
    public const int DefaultMaxLength = 200;

    /// <summary>Metin özelliği için izin verilen en büyük uzunluk.</summary>
    public const int MaxLengthLimit = 2000;

    /// <summary>Ondalık değerlerin ondalık basamak sayısı.</summary>
    public const int DecimalScale = 4;

    public static readonly IReadOnlyList<string> All = DataTypes;
}

/// <summary>
/// Aile özelliği: <see cref="FamilyId"/> ailesine tanımlanır ve altındaki bütün ailelere kalıtılır. <see cref="Key"/> sunucuda addan üretilir
/// ve değişmez (<see cref="DataType"/> de değişmez). Pasif özellik yeni kayıtlarda sorulmaz.
/// </summary>
public sealed class ProductFamilyProperty : CrmEntity
{
    public Guid FamilyId { get; internal set; }

    public ProductCategory? Family { get; internal set; }

    public string Key { get; internal set; } = string.Empty;

    public string Name { get; internal set; } = string.Empty;

    public string DataType { get; internal set; } = FamilyPropertyRules.Text;

    public string? DefaultValue { get; internal set; }

    public bool IsRequired { get; internal set; }

    public bool IsHidden { get; internal set; }

    public decimal? MinValue { get; internal set; }

    public decimal? MaxValue { get; internal set; }

    public int? MaxLength { get; internal set; }

    public int SortOrder { get; internal set; }

    public bool IsActive { get; internal set; } = true;
}

/// <summary>Seçim (Choice) türündeki özelliğin seçeneği. <see cref="Key"/> özellik içinde tektir.</summary>
public sealed class ProductFamilyPropertyOption : CrmEntity
{
    public Guid PropertyId { get; internal set; }

    public ProductFamilyProperty? Property { get; internal set; }

    public string Key { get; internal set; } = string.Empty;

    public string Label { get; internal set; } = string.Empty;

    public int SortOrder { get; internal set; }

    public bool IsActive { get; internal set; } = true;
}

/// <summary>
/// Alt ailenin atadan gelen özellik için varsayılan/zorunlu/gizli değerini ezmesi. Boş (null) alan "atadan geleni kullan" demektir.
/// </summary>
public sealed class ProductFamilyPropertyOverride : CrmEntity
{
    public Guid FamilyId { get; internal set; }

    public ProductCategory? Family { get; internal set; }

    public Guid PropertyId { get; internal set; }

    public ProductFamilyProperty? Property { get; internal set; }

    public string? DefaultValue { get; internal set; }

    public bool? IsRequired { get; internal set; }

    public bool? IsHidden { get; internal set; }
}
