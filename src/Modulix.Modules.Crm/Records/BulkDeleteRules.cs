using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Toplu silinebilen bir kayıt türü: kayıt türü anahtarı, silme izni, yaş süzgeci ve izin verilen ölçüt anahtarları.</summary>
internal sealed record BulkDeleteType(
    string EntityType, string EntityKey, string DeletePermission, string AgeKey, string AgeStoreKey,
    IReadOnlyDictionary<string, Func<string, string?>> Filters);

/// <summary>
/// Doğrulanmış ölçüt. <see cref="Filters"/> kanonik (anahtara göre sıralı, değerleri normalleştirilmiş) kullanıcı süzgeçleridir; <see cref="Criteria"/> bunların
/// "anahtar=değer;" metnidir (işe yazılan); <see cref="Hash"/> tür, ölçüt ve yaşın SHA-256 özetidir (zamandan bağımsızdır, önizleme ile oluşturma
/// aynı ölçütü gördüğünü bununla doğrular).
/// </summary>
internal sealed record BulkDeletePlan(
    BulkDeleteType Type, IReadOnlyDictionary<string, string> Filters, string Criteria, int? AgeMonths, string Hash);

/// <summary>
/// Toplu silme ölçütü kuralları: tür tablosu, "anahtar=değer;" ayrıştırma ve serileştirme, süzgeç beyaz listesi, boş ölçüt reddi, en çok 10 süzgeç,
/// göreli yaş (N aydan eski → mutlak <c>createdBefore</c>) ve ölçüt özeti. Saf kuraldır; kayıt okumaz.
/// Dönüştürülmüş müşteri adayı silinmez: sorgu durum süzgeciyle ayrılır (<see cref="DeletableFilterSets"/>) ve sayılırken ayrıca bildirilir
/// (<see cref="ConvertedFilters"/>).
/// </summary>
internal static class BulkDeleteRules
{
    public const int MaxFilters = 10;
    public const int MaxAgeMonths = 120;

    /// <summary>Atlama nedeni kodları (çalışma kaydında saklanır).</summary>
    public static class Reasons
    {
        public const string PermissionDenied = "permission-denied";
        public const string NotFound = "not-found";
        public const string Converted = "converted";
        public const string HasDependents = "has-dependents";
        public const string Conflict = "conflict";
        public const string Error = "error";
    }

    /// <summary>İş ya da çalışmanın durma nedeni kodları.</summary>
    public static class StopReasons
    {
        public const string User = "user";
        public const string CriteriaGrew = "criteria-grew";
        public const string Error = "error";
        public const string Cancelled = "cancelled";
        public const string Stale = "stale";

        // Zamanlanmış çalışmada sahip yetkisi ya da yetki kaybı nedeniyle durma (kararlı kodlar; e-posta metinleri bu kodlardan seçilir).
        public const string OwnerNotActiveMember = "owner-not-active-member";
        public const string TenantNotOperational = "tenant-not-operational";
        public const string ModuleNotWritable = "module-not-writable";
        public const string PermissionLost = "permission-lost";
        public const string InvalidCriteria = "invalid-criteria";

        /// <summary>Sahip yetkisiyle çalıştırmanın durma nedeninin iş durma kodu.</summary>
        public static string Of(OwnerRunStopReason reason) => reason switch
        {
            OwnerRunStopReason.TenantNotOperational => TenantNotOperational,
            OwnerRunStopReason.ModuleNotWritable => ModuleNotWritable,
            _ => OwnerNotActiveMember,
        };
    }

    /// <summary>Zamanlı işin ilk çalışması oluşturmadan en az bu kadar dakika sonra olmalı (durdurulabilsin).</summary>
    public const int MinFirstRunMinutes = 5;

    /// <summary>Zamanlı işin ilk çalışması en çok bu kadar gün sonra olabilir.</summary>
    public const int MaxFirstRunDays = 366;

    private static DateTime EndOfMonth(DateTime value) => new(value.Year, value.Month, DateTime.DaysInMonth(value.Year, value.Month), value.Hour, value.Minute, value.Second, value.Kind);

    /// <summary>
    /// Yinelenen işin bir sonraki yuvası: <paramref name="planned"/> yuvasından başlayıp yineleme adımıyla <paramref name="now"/>'dan sonraki ilk an
    /// (kaçırılan yuvalar tek çalışmayla geçilir, geriye dönük çalışma yok). Adım tenant saat diliminde yerel saatle atılır (gün saati korunur; saat
    /// geçişinde olmayan saat ileri kayar). Aylıkta ayın 29-31'i olmayan aylarda ayın son günü kullanılır. <paramref name="planned"/> gelecekteyse
    /// (elle çalıştırma) yuva korunur. Yineleme yoksa null.
    /// </summary>
    public static DateTimeOffset? NextOccurrence(string recurrence, DateTimeOffset planned, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (recurrence is not (BulkDeleteRecurrence.Daily or BulkDeleteRecurrence.Weekly or BulkDeleteRecurrence.Monthly))
        {
            return null;
        }

        if (planned > now)
        {
            return planned;
        }

        DateTime local = TimeZoneInfo.ConvertTime(planned, zone).DateTime;
        // Ayın son gününde planlanan aylık iş "ayın son günü" çıpasını korur (31 → 28 → 31); aksi halde kısa ay yuvayı kalıcı olarak 28'e çekerdi.
        bool endOfMonth = recurrence == BulkDeleteRecurrence.Monthly && local.Day == DateTime.DaysInMonth(local.Year, local.Month);
        for (int step = 1; step <= 20000; step++)
        {
            DateTime candidateLocal = recurrence switch
            {
                BulkDeleteRecurrence.Daily => local.AddDays(step),
                BulkDeleteRecurrence.Weekly => local.AddDays(7 * step),
                _ when endOfMonth => EndOfMonth(local.AddMonths(step)),
                _ => local.AddMonths(step),
            };
            DateTimeOffset candidate = ToInstant(candidateLocal, zone);
            if (candidate > now)
            {
                return candidate;
            }
        }

        return now.AddDays(1);
    }

    private static DateTimeOffset ToInstant(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    private static readonly Func<string, string?> Bool = v => bool.TryParse(v, out bool flag) ? (flag ? "true" : "false") : null;

    private static readonly Func<string, string?> Id = v => Guid.TryParse(v, out Guid id) && id != Guid.Empty ? id.ToString("D") : null;

    private static readonly Func<string, string?> Time = v =>
        DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time)
            ? time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : null;

    private static readonly Func<string, string?> Key = v => ChoiceValueKeys.IsValid(v) ? v : null;

    private static readonly Func<string, string?> Code = v => CodeListFilter.Code(v);

    private static Func<string, string?> OneOf(IReadOnlyCollection<string> allowed) => v => allowed.Contains(v) ? v : null;

    private static readonly BulkDeleteType[] Types =
    [
        // Aktivite: silme izni kayıt deposunun yazma iznidir (ayrı silme izni yok; ActivityRecordStore.PermissionFor(Delete)).
        new(BulkDeleteEntityTypes.Activity, CrmModule.Entities.Activity, CrmModule.Permissions.ActivitiesWrite, "createdBefore", "createdBefore",
            new Dictionary<string, Func<string, string?>>
            {
                ["status"] = OneOf(ActivityStatus.All),
                ["type"] = Key,
                ["priority"] = OneOf(ActivityPriority.All),
                ["open"] = Bool,
                ["overdue"] = Time,
                ["createdBefore"] = Time,
                ["dueBefore"] = Time,
                ["ownerId"] = Id,
                ["quickCampaignId"] = Id,
            }),
        // Müşteri adayı: oluşturulma anı süzgeci mağazada "receivedBefore" (ilk geliş anı) adıyla vardır.
        new(BulkDeleteEntityTypes.Lead, CrmModule.Entities.Lead, CrmModule.Permissions.LeadsDelete, "createdBefore", "receivedBefore",
            new Dictionary<string, Func<string, string?>>
            {
                ["status"] = OneOf(LeadStatus.All),
                ["source"] = Key,
                ["priority"] = OneOf(LeadPriority.All),
                ["industry"] = Code,
                ["ownerId"] = Id,
                ["unassigned"] = Bool,
                ["createdBefore"] = Time,
            }),
    ];

    public static BulkDeleteType? Find(string? entityType) =>
        Types.FirstOrDefault(t => string.Equals(t.EntityType, entityType?.Trim(), StringComparison.Ordinal));

    /// <summary>"anahtar=değer;" metnini ayrıştırır; biçim hatalıysa false.</summary>
    public static bool TryParse(string? criteria, out List<KeyValuePair<string, string>> pairs)
    {
        pairs = [];
        foreach (string segment in (criteria ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int at = segment.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0 || at == segment.Length - 1)
            {
                return false;
            }

            pairs.Add(new KeyValuePair<string, string>(segment[..at].Trim(), segment[(at + 1)..].Trim()));
        }

        return true;
    }

    /// <summary>Kanonik metin: anahtara göre sıralı "anahtar=değer;".</summary>
    public static string Serialize(IEnumerable<KeyValuePair<string, string>> filters) =>
        string.Concat(filters.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value};"));

    /// <summary>
    /// Ölçütü doğrular ve kanonik hale getirir. Hata varsa plan null döner ve alan hataları dolar (kararlı ileti anahtarlarıyla).
    /// </summary>
    public static (BulkDeletePlan? Plan, List<RecordFieldError> Errors) Plan(string? entityType, string? criteria, int? ageMonths)
    {
        List<RecordFieldError> errors = [];
        BulkDeleteType? type = Find(entityType);
        if (type is null)
        {
            errors.Add(new RecordFieldError("entityType", CrmMessages.BulkDeletes.InvalidType));
            return (null, errors);
        }

        if ((criteria?.Length ?? 0) > BulkDeleteJob.CriteriaMaxLength)
        {
            errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.CriteriaTooLong(BulkDeleteJob.CriteriaMaxLength)));
            return (null, errors);
        }

        if (!TryParse(criteria, out List<KeyValuePair<string, string>> pairs))
        {
            errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.MalformedCriteria));
            return (null, errors);
        }

        if (ageMonths is { } months && (months < 1 || months > MaxAgeMonths))
        {
            errors.Add(new RecordFieldError("ageMonths", CrmMessages.BulkDeletes.InvalidAge(MaxAgeMonths)));
        }

        if (pairs.Count == 0 && ageMonths is null)
        {
            errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.CriteriaEmpty));
            return (null, errors);
        }

        if (pairs.Count + (ageMonths is null ? 0 : 1) > MaxFilters)
        {
            errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.TooManyFilters(MaxFilters)));
            return (null, errors);
        }

        Dictionary<string, string> filters = [];
        foreach ((string key, string value) in pairs)
        {
            if (!type.Filters.TryGetValue(key, out Func<string, string?>? normalize))
            {
                errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.UnknownFilter(key)));
            }
            else if (filters.ContainsKey(key))
            {
                errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.DuplicateFilter(key)));
            }
            else if (normalize(value) is not { } normalized)
            {
                errors.Add(new RecordFieldError("criteria", CrmMessages.BulkDeletes.InvalidFilterValue(key)));
            }
            else
            {
                filters[key] = normalized;
            }
        }

        if (ageMonths is not null && filters.ContainsKey(type.AgeKey))
        {
            errors.Add(new RecordFieldError("ageMonths", CrmMessages.BulkDeletes.AgeConflict(type.AgeKey)));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        string canonical = Serialize(filters);
        return (new BulkDeletePlan(type, filters, canonical, ageMonths, Hash(type.EntityType, canonical, ageMonths)), errors);
    }

    /// <summary>İşte saklı ölçütten planı yeniden kurar (her çalışmada yeniden doğrulanır); geçersizse null.</summary>
    public static BulkDeletePlan? PlanOf(string entityType, string criteria, int? ageMonths) =>
        Plan(entityType, criteria, ageMonths).Plan;

    public static string Hash(string entityType, string canonicalCriteria, int? ageMonths) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{entityType}|{canonicalCriteria}|{ageMonths?.ToString(CultureInfo.InvariantCulture)}")));

    /// <summary>"N aydan eski": tenant saat diliminde bugünün başlangıcından N ay öncesi (bu andan önce oluşturulanlar).</summary>
    public static DateTimeOffset AgeThreshold(TenantDay day, int months) => day.StartOfDay(day.Today.AddMonths(-months));

    /// <summary>Mağaza süzgeçleri: kullanıcı süzgeçleri ve (varsa) yaştan hesaplanan eşik.</summary>
    public static Dictionary<string, string> StoreFilters(BulkDeletePlan plan, DateTimeOffset? ageThreshold)
    {
        Dictionary<string, string> filters = [];
        foreach ((string key, string value) in plan.Filters)
        {
            filters[key == plan.Type.AgeKey ? plan.Type.AgeStoreKey : key] = value;
        }

        if (plan.AgeMonths is not null && ageThreshold is { } threshold)
        {
            filters[plan.Type.AgeStoreKey] = threshold.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        return filters;
    }

    /// <summary>
    /// Silinebilir kayıtların sorgu kümeleri. Müşteri adayında dönüştürülmüş olanlar durum süzgeciyle dışarıda bırakılır (her durum ayrı sorgu); durum
    /// süzgeci "Converted" ise silinebilir küme yoktur. Etkinlikte tek sorgudur.
    /// </summary>
    public static IReadOnlyList<Dictionary<string, string>> DeletableFilterSets(BulkDeletePlan plan, DateTimeOffset? ageThreshold)
    {
        Dictionary<string, string> baseFilters = StoreFilters(plan, ageThreshold);
        if (plan.Type.EntityType != BulkDeleteEntityTypes.Lead)
        {
            return [baseFilters];
        }

        if (baseFilters.TryGetValue("status", out string? status))
        {
            return status == LeadStatus.Converted ? [] : [baseFilters];
        }

        return
        [
            .. LeadStatus.All.Where(s => s != LeadStatus.Converted).Select(s => new Dictionary<string, string>(baseFilters) { ["status"] = s }),
        ];
    }

    /// <summary>Atlanacak dönüştürülmüş müşteri adaylarının sorgusu; ölçüt başka bir durum istiyorsa ya da tür müşteri adayı değilse null.</summary>
    public static Dictionary<string, string>? ConvertedFilters(BulkDeletePlan plan, DateTimeOffset? ageThreshold)
    {
        if (plan.Type.EntityType != BulkDeleteEntityTypes.Lead)
        {
            return null;
        }

        Dictionary<string, string> filters = StoreFilters(plan, ageThreshold);
        if (filters.TryGetValue("status", out string? status) && status != LeadStatus.Converted)
        {
            return null;
        }

        filters["status"] = LeadStatus.Converted;
        return filters;
    }
}
