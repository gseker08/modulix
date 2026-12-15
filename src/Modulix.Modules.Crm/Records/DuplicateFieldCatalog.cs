using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Mükerrer kuralında seçilebilen alanlar (ADR-0013 eki). Katalog sunucudadır: katalog dışı alan 400 ile reddedilir. Benzerlik (Similar)
/// yalnızca firma unvanında ve kişi ad/soyadında kabul edilir. Firma web sitesi, kayıt listesinde süzgeci olmadığı için kataloğa girmez.
/// </summary>
internal static class DuplicateFieldCatalog
{
    private static readonly Dictionary<string, string[]> Fields = new()
    {
        [DuplicateRuleTypes.Company] = ["name", "taxNumber", "email", "phone", "city"],
        [DuplicateRuleTypes.Contact] = ["firstName", "lastName", "email", "phone"],
        [DuplicateRuleTypes.Lead] = ["firstName", "lastName", "companyName", "email", "phone"],
    };

    /// <summary>Türün seçilebilir alanları.</summary>
    public static IReadOnlyList<string> For(string entityType) => Fields.TryGetValue(entityType, out string[]? list) ? list : [];

    /// <summary>Tüm türlerin alan anahtarları (alan seçimi doğrulaması için).</summary>
    public static IReadOnlyCollection<string> AllKeys { get; } = [.. Fields.Values.SelectMany(f => f).Distinct()];

    public static bool AllowsSimilar(string entityType, string field) => (entityType, field) is
        (DuplicateRuleTypes.Company, "name") or (DuplicateRuleTypes.Contact, "firstName" or "lastName") or (DuplicateRuleTypes.Lead, "firstName" or "lastName");

    /// <summary>Firma/kişi türünde e-posta ya da telefon (iletişim noktası süzgeciyle aranan alan).</summary>
    public static bool IsContactField(string entityType, string field) =>
        entityType != DuplicateRuleTypes.Lead && field is "email" or "phone";

    /// <summary>Kuralın koşul kümesini doğrular (koşul başına doğrulamaya ek): firma/kişide en çok bir e-posta/telefon koşulu.</summary>
    public static RecordFieldError? ValidateSet(string entityType, IEnumerable<string> fields) =>
        fields.Count(f => IsContactField(entityType, f)) > 1 ? new RecordFieldError("field", CrmMessages.DuplicateRules.ContactSingle) : null;

    /// <summary>Koşulu türe göre doğrular; hata varsa (alan adı, ileti) döner.</summary>
    public static RecordFieldError? Validate(string entityType, string field, string mode, int? length)
    {
        if (!For(entityType).Contains(field))
        {
            return new RecordFieldError("field", CrmMessages.DuplicateRules.FieldNotAllowed);
        }

        // Firma ve kişide e-posta/telefon kayıt Values'ında değil iletişim noktalarında aranır (contactValue süzgeci): yalnızca tam eşleşme.
        if (IsContactField(entityType, field) && mode != DuplicateRuleMode.Exact)
        {
            return new RecordFieldError("mode", CrmMessages.DuplicateRules.ContactExactOnly);
        }

        if (mode == DuplicateRuleMode.Similar && !AllowsSimilar(entityType, field))
        {
            return new RecordFieldError("mode", CrmMessages.DuplicateRules.SimilarNotAllowed);
        }

        if (DuplicateRuleMode.UsesLength(mode) && (length is null || length < DuplicateRuleCondition.MinLength || length > DuplicateRuleCondition.MaxLength))
        {
            return new RecordFieldError("length", ServerMessages.Validation.IntegerRange(DuplicateRuleCondition.MinLength, DuplicateRuleCondition.MaxLength));
        }

        return null;
    }
}
