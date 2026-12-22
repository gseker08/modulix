using System.Globalization;
using Modulix.Shared.Localization;
using Modulix.Shared.Usage;

namespace Modulix.Web.Services;

/// <summary>Kullanım ve plan ekranının etiketleri ve saf yardımcıları.</summary>
public static class UsageText
{
    public const string StorageKey = "storage";
    public const string SeatsKey = "seats";

    public static string MetricLabel(string key) => Texts.GetOr("usage.metric." + key, key);

    /// <summary>Gösterge değeri: depolama boyut olarak, diğerleri adet.</summary>
    public static string Value(string key, long value) =>
        key == StorageKey ? Size(value) : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Sınır hücresi: sınır varsa değeri; koltukta sınır yoksa "Sınırsız", diğer göstergelerde tire.</summary>
    public static string Limit(string key, long? limit) =>
        limit is { } value ? Value(key, value) : key == SeatsKey ? Texts.GetOr("usage.limit.unlimited", "Sınırsız") : "—";

    /// <summary>Çubuğun doluluk yüzdesi (0-100). Sınır 0 ise çubuk doludur.</summary>
    public static int Percent(long value, long limit) =>
        limit <= 0 ? 100 : (int)Math.Clamp(value * 100 / limit, 0, 100);

    public static string LevelLabel(UsageLevelDto level) => level switch
    {
        UsageLevelDto.Reached => Texts.GetOr("usage.level.reached", "Sınıra ulaşıldı"),
        UsageLevelDto.Near => Texts.GetOr("usage.level.near", "Sınıra yakın"),
        _ => Texts.GetOr("usage.level.normal", "Uygun"),
    };

    public static string LevelBadge(UsageLevelDto level) => level switch
    {
        UsageLevelDto.Reached => "stage-lost",
        UsageLevelDto.Near => "stage-negotiation",
        _ => "stage-won",
    };

    public static string StatusLabel(UsageModuleStatusDto status, int? daysLeft) => status switch
    {
        UsageModuleStatusDto.ReadOnly => Texts.GetOr("usage.module.readOnly", "Salt okunur"),
        UsageModuleStatusDto.Grace => Texts.GetOr("usage.module.grace", "Ek sürede"),
        UsageModuleStatusDto.Expiring => PluralFormat.Format(Texts.GetOr("usage.module.daysLeft", "{0} gün kaldı"), [daysLeft]),
        _ => Texts.GetOr("usage.module.active", "Etkin"),
    };

    public static string StatusBadge(UsageModuleStatusDto status) => status switch
    {
        UsageModuleStatusDto.ReadOnly => "stage-lost",
        UsageModuleStatusDto.Grace or UsageModuleStatusDto.Expiring => "stage-negotiation",
        _ => "stage-won",
    };

    public static string SourceLabel(UsageModuleSourceDto source) => source switch
    {
        UsageModuleSourceDto.Plan => Texts.GetOr("usage.source.plan", "Plan"),
        UsageModuleSourceDto.Trial => Texts.GetOr("usage.source.trial", "Deneme"),
        _ => Texts.GetOr("usage.source.additional", "Ek lisans"),
    };

    /// <summary>Kayıt sayısı; kullanıcı göremiyorsa tire.</summary>
    public static string Count(int? count) => count?.ToString(CultureInfo.InvariantCulture) ?? "—";

    /// <summary>Boyut: "820 B", "14 KB", "2,4 MB", "1,2 GB".</summary>
    public static string Size(long bytes) => bytes < 1024L * 1024 * 1024
        ? CredentialLabels.Size(bytes)
        : $"{(bytes / (1024d * 1024 * 1024)).ToString("0.0", CultureInfo.GetCultureInfo("tr-TR"))} GB";
}
