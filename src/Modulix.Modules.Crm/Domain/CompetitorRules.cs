namespace Modulix.Modules.Crm.Domain;

/// <summary>
/// Rakip kaydı kuralları (Dynamics "Competitor"): ad normalleştirme. Tenant içinde aynı normalize ada ikinci rakip açılamaz
/// (<c>UNIQUE(TenantId, NormalizedName)</c>). Saf hesaptır; veritabanına dokunmaz, birim testle denetlenir.
/// <see cref="CompetitorBackfillSql"/> benzerini SQL'de yapar ve aynı sonucu vermelidir (CompetitorBackfillTests kilitler).
/// </summary>
public static class CompetitorRules
{
    public const int NameMaxLength = 200;

    /// <summary>
    /// Normalize ad: baştaki/sondaki boşluklar atılır, ardışık boşluklar tek boşluğa iner, kültürden bağımsız büyük harfe çevrilir
    /// (Türkçe kültür kuralı yok: "i", "ı", "İ" → "I"). Yalnızca boşluk (U+0020) birleştirilir. Boş ya da boşluktan ibaret ad için boş metin döner.
    /// </summary>
    public static string Normalize(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        // Türkçe "ı"/"İ" büyütmeden önce "I"ya indirilir (ToUpperInvariant "ı"yı büyütmez); SQL tarafı aynısını yapar.
        string folded = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace('ı', 'I').Replace('İ', 'I');
        return folded.ToUpperInvariant();
    }
}
