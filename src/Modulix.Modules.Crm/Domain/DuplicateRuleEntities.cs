namespace Modulix.Modules.Crm.Domain;

/// <summary>Mükerrer kuralının kayıt türleri (ADR-0013 eki).</summary>
public static class DuplicateRuleTypes
{
    public const string Company = "company";
    public const string Contact = "contact";
    public const string Lead = "lead";

    public static IReadOnlyList<string> All { get; } = [Company, Contact, Lead];
}

/// <summary>Kural durumu: taslak düzenlenir, yayınlı kural salt okunurdur ve algılamada kullanılır.</summary>
public static class DuplicateRuleStatus
{
    public const string Draft = "Draft";
    public const string Published = "Published";

    public static IReadOnlyList<string> All { get; } = [Draft, Published];
}

/// <summary>Koşul eşleşme biçimi: tam eşleşme, ilk N / son N karakter, benzerlik.</summary>
public static class DuplicateRuleMode
{
    public const string Exact = "Exact";
    public const string FirstN = "FirstN";
    public const string LastN = "LastN";
    public const string Similar = "Similar";

    public static IReadOnlyList<string> All { get; } = [Exact, FirstN, LastN, Similar];

    public static bool UsesLength(string mode) => mode is FirstN or LastN;
}

/// <summary>
/// Yapılandırılabilir mükerrer algılama kuralı (ADR-0013 eki). Bir tür için 1-3 koşuldan oluşur; koşullar VE ile, kurallar VEYA ile birleşir.
/// Denetim uyarıdır, kaydı engellemez. Yayınlı kural salt okunurdur; tür başına en çok <see cref="MaxPublishedPerType"/> yayınlı kural olur.
/// Okuma <c>crm.duplicate-rules.read</c>, yazma <c>crm.duplicate-rules.manage</c> izniyledir; tüm tenant'a uygulanır (veri kapsamı yoktur).
/// </summary>
public sealed class DuplicateRule : CrmEntity
{
    public const int NameMaxLength = 120;
    public const int EntityTypeMaxLength = 20;
    public const int StatusMaxLength = 20;
    public const int MaxConditions = 3;
    public const int MaxPublishedPerType = 5;

    public string Name { get; internal set; } = string.Empty;

    public string EntityType { get; internal set; } = DuplicateRuleTypes.Company;

    /// <summary>Doğruysa değeri boş koşul kuraldan çıkar; yanlışsa boş değerli kural eşleşme üretmez.</summary>
    public bool IgnoreEmpty { get; internal set; } = true;

    public string Status { get; internal set; } = DuplicateRuleStatus.Draft;
}

/// <summary>Kuralın bir koşulu: alan + eşleşme biçimi (+ ilk/son N için uzunluk).</summary>
public sealed class DuplicateRuleCondition : CrmEntity
{
    public const int FieldMaxLength = 40;
    public const int ModeMaxLength = 20;
    public const int MinLength = 1;
    public const int MaxLength = 50;

    public Guid RuleId { get; internal set; }

    public string Field { get; internal set; } = string.Empty;

    public string Mode { get; internal set; } = DuplicateRuleMode.Exact;

    public int? Length { get; internal set; }

    public int Position { get; internal set; }
}
