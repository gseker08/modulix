using Modulix.Shared.Records;

namespace Modulix.Web.Services;

/// <summary>Lojistik kayıt kapsamının ekran yardımcıları (ADR-0078): "Benim" görünümünün sorgusu ve seferde gizli kalan sevkiyat sayısı.</summary>
public static class LogisticsOwnership
{
    /// <summary>"Benim …" görünümünün sekme anahtarı.</summary>
    public const string MineView = "mine";

    /// <summary>Kayıtlı görünümde ve sorguda "isteği yapan kullanıcı".</summary>
    public const string Me = "me";

    public static string Query(bool mine) => mine ? "&ownerId=" + Me : string.Empty;

    /// <summary>
    /// Seferin kapsamsız sayılan sevkiyat sayısı (denetimdeki yük; iptaller hariç) eksi kullanıcının gördükleri. Denetim henüz gelmediyse ya da
    /// fark yoksa 0.
    /// </summary>
    public static int HiddenShipments(int? total, IEnumerable<RecordResponse> visible) =>
        total is { } count ? Math.Max(0, count - visible.Count(s => s.Values["status"]?.GetValue<string>() != "cancelled")) : 0;
}
