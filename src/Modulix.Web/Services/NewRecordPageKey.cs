namespace Modulix.Web.Services;

/// <summary>
/// Blazor aynı bileşeni kullanan iki adres arasında (ör. teklif kaydı → <c>crm/teklifler/yeni</c>) örneği yeniden kullanır; eski kaydın
/// durumu yeni forma taşınmasın diye kayıttan "yeni"ye geçişte sayfa anahtarı artırılır. "yeni"den gelinen aynı kayda dönüşte (tarayıcıda
/// Geri) de artırılır; yeni formun doğrulama hatası, iletisi ve sekmesi eski kayda taşınmaz. Kaydetme sonrası "yeni" → yeni oluşan kayıt
/// geçişi anahtarı değiştirmez, ekrandaki ileti korunur.
/// </summary>
public sealed class NewRecordPageKey
{
    private const string NewSegment = "/yeni";

    private string previous = string.Empty;
    private int generation;
    private string? origin;

    public int For(string relativePath)
    {
        string path = relativePath.Split('?', '#')[0].TrimEnd('/');
        if (path != previous)
        {
            bool newFromRecord = IsNewFromRecord(previous, path);
            if (newFromRecord || path == origin || IsOtherRecord(previous, path))
            {
                generation++;
            }

            // Yalnızca "yeni" sayfasındayken geldiği kayıt hatırlanır.
            origin = newFromRecord ? previous : null;

            previous = path;
        }

        return generation;
    }

    /// <summary>Aynı listenin bir kaydından başka kaydına geçiş (ör. kampanya kopyası açılınca).</summary>
    private static bool IsOtherRecord(string from, string to)
    {
        int slash = to.LastIndexOf('/') + 1;
        return slash > 0 && from.Length > slash && from.AsSpan(0, slash).SequenceEqual(to.AsSpan(0, slash))
            && Guid.TryParse(from[slash..], out _) && Guid.TryParse(to[slash..], out _);
    }

    private static bool IsNewFromRecord(string from, string to)
    {
        if (!to.EndsWith(NewSegment, StringComparison.Ordinal))
        {
            return false;
        }

        // "crm/teklifler/yeni" → "crm/teklifler/"
        string list = to[..^(NewSegment.Length - 1)];
        return from.StartsWith(list, StringComparison.Ordinal) && Guid.TryParse(from[list.Length..], out _);
    }
}
