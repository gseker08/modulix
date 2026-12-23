using Modulix.Shared.Announcements;

namespace Modulix.Web.Services;

/// <summary>Sistem duyurusu ekranlarının (platform, firma, üst bant; ADR-0073) etiketleri ve saf yardımcıları.</summary>
public static class SystemAnnouncementText
{
    public const string ContentTab = "content";
    public const string TargetTab = "target";

    // Platform ekibi saatleri Türkiye saatiyle girer ve görür; aktif firmanın saat diliminden bağımsızdır.
    private static readonly TimeZoneInfo Turkey = TimeZoneInfo.TryFindSystemTimeZoneById("Europe/Istanbul", out TimeZoneInfo? zone)
        ? zone
        : TimeZoneInfo.CreateCustomTimeZone("TR", TimeSpan.FromHours(3), "TR", "TR");

    public static DateTimeOffset FromTurkey(DateTime local)
    {
        DateTime unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, Turkey.GetUtcOffset(unspecified));
    }

    public static DateTime ToTurkey(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Turkey).DateTime;

    public static string TurkeyTime(DateTimeOffset? time) => time is { } value
        ? ToTurkey(value).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : "—";

    public static string Kind(SystemAnnouncementKindDto kind) => kind switch
    {
        SystemAnnouncementKindDto.Release => Texts.GetOr("system-announcement.kind.release", "Sürüm"),
        SystemAnnouncementKindDto.Maintenance => Texts.GetOr("system-announcement.kind.maintenance", "Bakım"),
        SystemAnnouncementKindDto.Outage => Texts.GetOr("system-announcement.kind.outage", "Kesinti"),
        _ => Texts.GetOr("system-announcement.kind.info", "Bilgi"),
    };

    public static string KindBadge(SystemAnnouncementKindDto kind) => kind switch
    {
        SystemAnnouncementKindDto.Release => "stage-won",
        SystemAnnouncementKindDto.Maintenance => "stage-negotiation",
        SystemAnnouncementKindDto.Outage => "stage-lost",
        _ => "stage-open",
    };

    public static string BannerTone(SystemAnnouncementKindDto kind) => kind switch
    {
        SystemAnnouncementKindDto.Release => "alert-success",
        SystemAnnouncementKindDto.Maintenance => "alert-warning",
        SystemAnnouncementKindDto.Outage => "alert-danger",
        _ => "alert-info",
    };

    /// <summary>Üst bantta kısaltılmadan gösterilen en uzun metin ve en çok satır; aşan metin aç/kapa ile okunur.</summary>
    public const int BannerMaxLength = 200;

    public const int BannerMaxLines = 2;

    public static bool IsLongBody(string body)
    {
        string text = body.TrimEnd();
        return text.Length > BannerMaxLength || text.Count(c => c == '\n') >= BannerMaxLines;
    }

    /// <summary>Uzun metnin ilk satırları ve karakterleri, sonuna "…" eklenmiş hâli; kısa metin olduğu gibi döner.</summary>
    public static string ShortBody(string body)
    {
        if (!IsLongBody(body))
        {
            return body;
        }

        string text = string.Join('\n', body.TrimEnd().Split('\n').Take(BannerMaxLines)).TrimEnd();
        if (text.Length > BannerMaxLength)
        {
            // Mümkünse sözcük ortasından bölünmez; vekil çift (emoji) hiçbir durumda ikiye ayrılmaz.
            int cut = text.LastIndexOfAny([' ', '\n'], BannerMaxLength);
            if (cut < BannerMaxLength / 2)
            {
                cut = char.IsHighSurrogate(text[BannerMaxLength - 1]) ? BannerMaxLength - 1 : BannerMaxLength;
            }

            text = text[..cut].TrimEnd();
        }

        return text + "…";
    }

    public static string Status(SystemAnnouncementStatusDto status) => status switch
    {
        SystemAnnouncementStatusDto.Published => Texts.GetOr("system-announcement.status.published", "Yayında"),
        SystemAnnouncementStatusDto.Withdrawn => Texts.GetOr("system-announcement.status.withdrawn", "Geri çekildi"),
        _ => Texts.GetOr("system-announcement.status.draft", "Taslak"),
    };

    public static string StatusBadge(SystemAnnouncementStatusDto status) => status switch
    {
        SystemAnnouncementStatusDto.Published => "stage-won",
        SystemAnnouncementStatusDto.Withdrawn => "stage-lost",
        _ => "tag",
    };

    /// <summary>Son kayıt gidince boş kalan sayfadan bir öncekine dönülür.</summary>
    public static bool ShouldStepBack(int page, int itemCount) => page > 1 && itemCount == 0;

    /// <summary>Alan hatalarının sekmesi: içerik sekmesinde tür, başlık ve metin; kalanı hedef ve zamanlama sekmesinde.</summary>
    public static string TabOf(string field) => field is "kind" or "title" or "body" ? ContentTab : TargetTab;

    public static int ErrorsIn(string tab, IReadOnlyDictionary<string, string[]>? errors) =>
        errors?.Keys.Count(k => TabOf(k) == tab) ?? 0;

    /// <summary>Hedefin okunur adı; <paramref name="tenantNames"/> verilirse seçili firmaların ilk beşi adıyla yazılır.</summary>
    public static string Target(PlatformSystemAnnouncementDto item, string? moduleName, IReadOnlyList<string>? tenantNames = null)
    {
        if (item.TargetKind == SystemAnnouncementTargetKindDto.All)
        {
            return Texts.Get("system-announcement.target.all");
        }

        if (item.TargetKind == SystemAnnouncementTargetKindDto.Module)
        {
            return Texts.Get("system-announcement.target.moduleOf", moduleName ?? item.ModuleKey);
        }

        string count = Texts.Get("system-announcement.target.count", item.TargetTenantIds.Count);
        if (tenantNames is not { Count: > 0 })
        {
            return count;
        }

        string names = string.Join(", ", tenantNames.Take(5));
        return tenantNames.Count > 5 ? $"{count} ({names}, …)" : $"{count} ({names})";
    }

    /// <summary>Yayın onayı: kime gideceği, geri alınamayan sonuçlar ve seçiliyse e-posta uyarısı.</summary>
    public static string PublishQuestion(PlatformSystemAnnouncementDto item, string target)
    {
        string question = Texts.Get("system-announcement.confirm.publish", item.Title, target);
        return item.SendEmail ? $"{question} {Texts.Get("system-announcement.confirm.publishEmail")}" : question;
    }
}

/// <summary>Listede yalnız son isteğin yanıtını uygulamak için sıra sayacı (arama, sayfa, sekme, sıralama).</summary>
public sealed class LatestRequest
{
    private int last;

    public int Next() => ++last;

    public bool IsLatest(int ticket) => ticket == last;
}

/// <summary>
/// Platform formunun durumu. Tarihler Türkiye saatidir. Yayınlanmış duyuruda kilitli alanlar (hedef, kimler görsün, başlangıç, e-posta)
/// kayıttaki değerleriyle geri gönderilir; başlangıç gönderilmez (sunucu korur).
/// </summary>
public sealed class SystemAnnouncementForm
{
    public SystemAnnouncementKindDto Kind { get; set; } = SystemAnnouncementKindDto.Info;

    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public SystemAnnouncementTargetKindDto TargetKind { get; set; } = SystemAnnouncementTargetKindDto.All;

    public string ModuleKey { get; set; } = string.Empty;

    public HashSet<Guid> TenantIds { get; set; } = [];

    public SystemAnnouncementAudienceDto Audience { get; set; } = SystemAnnouncementAudienceDto.AllUsers;

    public DateTime? StartsAt { get; set; }

    public DateTime? EndsAt { get; set; }

    public bool ShowBanner { get; set; } = true;

    public bool IsDismissible { get; set; } = true;

    public bool SendEmail { get; set; }

    public static SystemAnnouncementForm From(PlatformSystemAnnouncementDto item) => new()
    {
        Kind = item.Kind,
        Title = item.Title,
        Body = item.Body,
        TargetKind = item.TargetKind,
        ModuleKey = item.ModuleKey ?? string.Empty,
        TenantIds = [.. item.TargetTenantIds],
        Audience = item.Audience,
        StartsAt = item.StartsAt is { } start ? SystemAnnouncementText.ToTurkey(start) : null,
        EndsAt = item.EndsAt is { } end ? SystemAnnouncementText.ToTurkey(end) : null,
        ShowBanner = item.ShowBanner,
        IsDismissible = item.IsDismissible,
        SendEmail = item.SendEmail,
    };

    public SaveSystemAnnouncementRequest ToRequest(bool published, int? version) => new(
        Title,
        Body,
        Kind,
        TargetKind,
        TargetKind == SystemAnnouncementTargetKindDto.Module && ModuleKey.Length > 0 ? ModuleKey : null,
        TargetKind == SystemAnnouncementTargetKindDto.Selected ? [.. TenantIds] : [],
        Audience,
        !published && StartsAt is { } start ? SystemAnnouncementText.FromTurkey(start) : null,
        EndsAt is { } end ? SystemAnnouncementText.FromTurkey(end) : null,
        ShowBanner,
        IsDismissible,
        SendEmail,
        version);
}
