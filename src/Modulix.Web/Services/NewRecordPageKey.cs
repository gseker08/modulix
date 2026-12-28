namespace Modulix.Web.Services;

/// <summary>
/// Blazor aynı bileşeni kullanan iki adres arasında (ör. teklif kaydı → <c>crm/teklifler/yeni</c>) örneği yeniden kullanır; eski kaydın
/// durumu yeni forma taşınmasın diye yalnızca kayıttan "yeni"ye geçişte sayfa anahtarı artırılır. Kaydetme sonrası "yeni" → kayıt geçişi
/// anahtarı değiştirmez, ekrandaki ileti korunur.
/// </summary>
public sealed class NewRecordPageKey
{
    private const string NewSegment = "/yeni";

    private string previous = string.Empty;
    private int generation;

    public int For(string relativePath)
    {
        string path = relativePath.Split('?', '#')[0].TrimEnd('/');
        if (path != previous)
        {
            if (IsNewFromRecord(previous, path))
            {
                generation++;
            }

            previous = path;
        }

        return generation;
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
