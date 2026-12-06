using System.Text.RegularExpressions;

namespace Modulix.Modules.Logistics.Domain;

/// <summary>
/// Güzergâh şehir adı normalleştirmesi (saf, veritabanından bağımsız). Gösterilen ad kırpılır ve ardışık boşluklar teke indirilir;
/// karşılaştırma anahtarı ayrıca Türkçe küçük harfe çevrilir (<c>I→ı</c>, <c>İ→i</c>). Aksan katlama yapılmaz ("Şanlıurfa" ≠ "Sanliurfa").
/// Kültür bağımsızdır: sunucu kültürü sonucu değiştirmez.
/// </summary>
public static partial class LaneNormalizer
{
    /// <summary>Kırpar ve ardışık boşlukları (sekme, satır sonu dahil) tek boşluğa indirir; boş girdi için boş metin verir.</summary>
    public static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : WhitespaceRun().Replace(value.Trim(), " ");

    /// <summary>Karşılaştırma anahtarı: <see cref="Normalize"/> + Türkçe küçük harf.</summary>
    public static string Key(string? value) =>
        Normalize(value).Replace('I', 'ı').Replace('İ', 'i').ToLowerInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
