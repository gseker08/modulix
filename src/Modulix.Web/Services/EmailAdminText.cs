namespace Modulix.Web.Services;

/// <summary>E-posta yönetim ekranının (ADR-0067) etiketleri ve saf yardımcıları: gönderim durumu, görünüm anahtarları, yeniden deneme görünürlüğü.</summary>
public static class EmailAdminText
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";

    public const string ViewAll = "all";
    public const string ViewPending = "pending";
    public const string ViewFailed = "failed";

    /// <summary>Sunucunun tanıdığı görünüm anahtarları (<c>view</c> sorgu parametresi).</summary>
    public static IReadOnlyList<string> Views { get; } = [ViewAll, ViewPending, ViewFailed];

    public static string ViewLabel(string view) => Texts.GetOr("emailadmin.view." + view, view);

    /// <summary>Bilinmeyen görünüm anahtarı "Tümü"ne düşer.</summary>
    public static string NormalizeView(string? view) => view is not null && Views.Contains(view) ? view : ViewAll;

    public static string StatusLabel(string status) => Texts.GetOr("emailadmin.status." + status, status);

    /// <summary>Durum rozetinin tonu (mevcut <c>badge stage-*</c> sınıfları): Gönderildi başarı, Başarısız tehlike, diğeri nötr.</summary>
    public static string StatusBadge(string status) => status switch
    {
        Sent => "stage-won",
        Failed => "stage-lost",
        _ => "stage-open",
    };

    /// <summary>Yeniden deneme düğmesi yalnız sunucu "denenebilir" dediğinde ve yönetim izni varken görünür (sunucu da denetler).</summary>
    public static bool ShowRetry(bool canRetry, bool canManage) => canRetry && canManage;

    /// <summary>Kaynak sütunu: boşsa tire.</summary>
    public static string SourceLabel(string? reference) => string.IsNullOrWhiteSpace(reference) ? "—" : reference.Trim();

    /// <summary>Alıcı satırının üst metni: ad varsa ad, yoksa adres.</summary>
    public static string RecipientName(string? name, string address) => string.IsNullOrWhiteSpace(name) ? address : name.Trim();

    /// <summary>Başarısız kayıt sayısı sıfırdan büyükse özet kartı "Kayıtları göster" bağlantısını çıkarır.</summary>
    public static bool ShowFailedLink(int failed) => failed > 0;

    /// <summary>Boş ad/adres alanı sunucuya null gider (ayar temizlenir).</summary>
    public static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
