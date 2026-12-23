using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Contracts.Records;

/// <summary>
/// Belge şablonunda kullanılabilen kalem alanı (<c>{{satir.ad}}</c>). <paramref name="Label"/> kaynak dildeki (Türkçe) addır,
/// <paramref name="TextKey"/> sözlük anahtarıdır.
/// </summary>
public sealed record RecordLineField(string Name, string Label, string TextKey);

/// <summary>
/// Kaydın kalemleri: her kalemde alan adı → biçimlenmiş düz metin (satır sonu "\n"). <paramref name="Note"/> kalem tablosunun ardına
/// yazılacak açıklamadır; gerekmiyorsa null.
/// </summary>
public sealed record RecordLineSet(IReadOnlyList<IReadOnlyDictionary<string, string>> Lines, string? Note);

/// <summary>
/// Kayıt türünün kalemlerini belge şablonu için verir (ADR-0066 dilim d4).
/// Yetki denetlemez: çağıran kaydı önce kullanıcının yetkisiyle okumuş OLMALIDIR. Aktif tenant'ta arar; kayıt yoksa null döner.
/// Maliyet ya da iç bilgi döndürmez.
/// </summary>
public interface IRecordLineItems
{
    string EntityKey { get; }

    /// <summary>Şablonda kullanılabilen kalem alanları. Adı <c>sira</c> olan alan sıra numarasıdır: örnek belgede etiket yerine 1, 2 basılır.</summary>
    IReadOnlyList<RecordLineField> Fields { get; }

    Task<RecordLineSet?> ReadAsync(RecordRef record, LocalizedTexts texts, CancellationToken cancellationToken);
}
