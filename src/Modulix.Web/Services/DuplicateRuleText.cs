using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>
/// Mükerrer kuralları ekranının (Yönetim > Veri yönetimi) etiketleri ve saf yardımcıları. Alan kataloğu ve eşleşme kısıtları sunucudaki
/// <c>DuplicateFieldCatalog</c> ile aynıdır (Web, CRM projesine başvuramaz; ayna sabit tutulur, sunucu yine 422 döner).
/// </summary>
public static class DuplicateRuleText
{
    public const string Company = "company";
    public const string Contact = "contact";
    public const string Lead = "lead";

    public const string Draft = "Draft";
    public const string Published = "Published";

    public const string Exact = "Exact";
    public const string FirstN = "FirstN";
    public const string LastN = "LastN";
    public const string Similar = "Similar";

    /// <summary>Kural başına en çok koşul sayısı.</summary>
    public const int MaxConditions = 3;

    /// <summary>Tür başına en çok yayınlı kural (sunucu da denetler).</summary>
    public const int MaxPublished = 5;

    public const int DefaultLength = 4;
    public const int MinLength = 1;
    public const int MaxLength = 50;

    public static IReadOnlyList<string> Types { get; } = [Company, Contact, Lead];

    public static IReadOnlyList<string> Modes { get; } = [Exact, FirstN, LastN, Similar];

    private static readonly Dictionary<string, string[]> Fields = new()
    {
        [Company] = ["name", "taxNumber", "email", "phone", "city"],
        [Contact] = ["firstName", "lastName", "email", "phone"],
        [Lead] = ["firstName", "lastName", "companyName", "email", "phone"],
    };

    public static string TypeLabel(string type) => Texts.GetOr("dedup.type." + type, type);

    public static string FieldLabel(string field) => Texts.GetOr("dedup.field." + field, field);

    public static string ModeLabel(string mode) => Texts.GetOr("dedup.mode." + mode, mode);

    /// <summary>Ayar seçeneği etiketi (true/false: Evet/Hayır).</summary>
    public static string OptionLabel(string value) => value == "true" ? Texts.Get("common.yes") : value == "false" ? Texts.Get("common.no") : value;

    public static string StatusLabel(string status) => Texts.GetOr("dedup.status." + status, status);

    /// <summary>Durum rozeti tonu (mevcut <c>badge stage-*</c> sınıfları): yayında başarı, taslak nötr.</summary>
    public static string StatusBadge(string status) => status == Published ? "stage-won" : "stage-open";

    /// <summary>Türün seçilebilir alanları; bilinmeyen tür boş döner.</summary>
    public static IReadOnlyList<string> FieldsFor(string type) => Fields.TryGetValue(type, out string[]? list) ? list : [];

    /// <summary>Firma/kişide e-posta ve telefon iletişim noktalarında aranır; yalnız tam eşleşme.</summary>
    public static bool IsContactField(string type, string field) => type != Lead && field is "email" or "phone";

    /// <summary>Benzer eşleşme yalnız firma unvanında ve kişi/müşteri adayı ad-soyadında.</summary>
    public static bool AllowsSimilar(string type, string field) =>
        (type, field) is (Company, "name") or (Contact, "firstName" or "lastName") or (Lead, "firstName" or "lastName");

    /// <summary>Alan için seçilebilen eşleşme türleri.</summary>
    public static IReadOnlyList<string> ModesFor(string type, string field)
    {
        if (IsContactField(type, field))
        {
            return [Exact];
        }

        return AllowsSimilar(type, field) ? Modes : [Exact, FirstN, LastN];
    }

    public static bool UsesLength(string mode) => mode is FirstN or LastN;

    /// <summary>Alan değişince geçersiz kalan eşleşme tam eşleşmeye döner.</summary>
    public static string NormalizeMode(string type, string field, string mode) => ModesFor(type, field).Contains(mode) ? mode : Exact;

    /// <summary>Başka koşulun seçmediği, bu satır için seçilebilir alanlar (firma/kişide e-posta ile telefondan yalnız biri).</summary>
    public static IReadOnlyList<string> AvailableFields(string type, IReadOnlyList<string> otherFields, string current)
    {
        bool contactTaken = otherFields.Any(f => IsContactField(type, f));
        return [.. FieldsFor(type).Where(f => f == current || (!otherFields.Contains(f) && !(contactTaken && IsContactField(type, f))))];
    }

    /// <summary>Yeni koşul eklenebilir mi: sınır dolmadı ve eklenecek alan kaldı.</summary>
    public static bool CanAddCondition(string type, IReadOnlyList<string> fields) =>
        fields.Count < MaxConditions && AvailableFields(type, fields, "").Count > 0;

    /// <summary>Yeni satır için ilk uygun alan (yoksa null).</summary>
    public static string? NextField(string type, IReadOnlyList<string> fields) => AvailableFields(type, fields, "").FirstOrDefault();

    /// <summary>Koşul özeti: "Ad ilk 4 + Şehir".</summary>
    public static string Summary(IEnumerable<DuplicateRuleConditionDto> conditions) =>
        string.Join(" + ", conditions.OrderBy(c => c.Position).Select(c => ConditionText(c.Field, c.Mode, c.Length)));

    public static string ConditionText(string field, string mode, int? length) => mode switch
    {
        FirstN => Texts.Get("dedup.summary.first", FieldLabel(field), length),
        LastN => Texts.Get("dedup.summary.last", FieldLabel(field), length),
        Similar => Texts.Get("dedup.summary.similar", FieldLabel(field)),
        _ => FieldLabel(field),
    };

    /// <summary>Yayındaki kural salt okunur: düzenle ve sil yalnız taslakta ve yönetim izniyle.</summary>
    public static bool CanEdit(string status, bool canManage) => canManage && status != Published;

    /// <summary>Yayınla/yayından kaldır düğmesi yalnız yönetim izniyle görünür (sunucu da denetler).</summary>
    public static bool CanToggle(bool canManage) => canManage;

    /// <summary>Koşul satırını doğrular; hata varsa sözlük anahtarı, yoksa null.</summary>
    public static string? ValidateCondition(string type, string field, string mode, int? length)
    {
        if (!FieldsFor(type).Contains(field))
        {
            return "dedup.error.field";
        }

        if (!ModesFor(type, field).Contains(mode))
        {
            return IsContactField(type, field) ? "dedup.error.contactExact" : "dedup.error.similar";
        }

        return UsesLength(mode) && (length is null || length < MinLength || length > MaxLength) ? "dedup.error.length" : null;
    }

    /// <summary>Koşul kümesini doğrular: en az bir, en çok üç koşul; firma/kişide en çok bir e-posta/telefon; alan tekrarı yok.</summary>
    public static string? ValidateSet(string type, IReadOnlyList<string> fields)
    {
        if (fields.Count == 0)
        {
            return "dedup.error.none";
        }

        if (fields.Count > MaxConditions)
        {
            return "dedup.error.max";
        }

        return fields.Count(f => IsContactField(type, f)) > 1 ? "dedup.error.contactSingle" : null;
    }
}
