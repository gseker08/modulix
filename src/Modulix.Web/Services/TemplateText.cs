using Modulix.Shared.Templates;

namespace Modulix.Web.Services;

/// <summary>Gönderim penceresinin sonucu; şablon seçilmediyse yalnız alıcı doludur.</summary>
public sealed record QuoteSendChoice(string RecipientEmail, Guid? TemplateId = null, string? Language = null, string? Subject = null, string? BodyHtml = null,
    IReadOnlyList<Guid>? AttachmentIds = null);

/// <summary>Şablon ekranlarının etiketleri ve istemci tarafı liste mantığı (ADR-0066): liste uç noktası hepsini döndürür, süzme ve sıralama burada yapılır.</summary>
public static class TemplateText
{
    public const string Organization = "Organization";
    public const string Team = "Team";
    public const string Personal = "Personal";
    public const string Draft = "Draft";
    public const string Active = "Active";

    /// <summary>Desteklenen şablon dilleri (sunucudaki kümeyle aynı).</summary>
    public static IReadOnlyList<string> Languages { get; } = ["tr", "en", "az"];

    public static IReadOnlyList<string> Statuses { get; } = [Draft, Active];

    public static string ScopeLabel(string scope) => Texts.GetOr("templates.scope." + scope, scope);

    public static string StatusLabel(string status) => Texts.GetOr("templates.status." + status, status);

    public static string LanguageLabel(string language) => Texts.GetOr("templates.content.lang." + language, language);

    /// <summary>Kuruluş ve ekip kapsamı yalnız şablon yönetimi iznine bağlıdır; kişisel şablonu okuma izni olan herkes yazar.</summary>
    public static IReadOnlyList<string> ScopeOptions(bool canManage) => canManage ? [Organization, Team, Personal] : [Personal];

    /// <summary>Kuruluş/ekip şablonunu yönetim izni olmayan, kayıtlı şablonda yalnız okur; sunucu da reddeder.</summary>
    public static bool IsReadOnly(bool isExisting, string scope, bool canManage) => isExisting && scope != Personal && !canManage;

    /// <summary>Düzenleyicinin kapsam listesi: salt okunurda yalnız mevcut kapsam; aksi hâlde izne göre seçenekler (mevcut kapsam listede yoksa eklenir).</summary>
    public static IReadOnlyList<string> ScopeChoices(string scope, bool canManage, bool readOnly)
    {
        if (readOnly)
        {
            return [scope];
        }

        IReadOnlyList<string> options = ScopeOptions(canManage);
        return options.Contains(scope) ? options : [.. options, scope];
    }

    /// <summary>Silme: kişisel şablonu okuma izni olan, kuruluş/ekip şablonunu yönetim izni olan siler.</summary>
    public static bool CanDelete(string scope, bool canManage, bool canRead) => scope == Personal ? canRead : canManage;

    /// <summary>Devreden kişi kişisel şablonu artık göremez; devir ayrıca onaylanır.</summary>
    public static bool NeedsHandoverConfirm(string scope) => scope == Personal;

    /// <summary>Kopyalama okuma iznine bağlıdır (yönetim izni yoksa kopya kişisel olur).</summary>
    public static bool CanCopy(bool canRead) => canRead;

    /// <summary>Kopyanın kapsamı: yönetim izni yoksa kişisel.</summary>
    public static string CopyScope(string scope, bool canManage) => canManage ? scope : Personal;

    /// <summary>Gönderimde seçilebilen şablonlar: etkin; genel ya da verilen kayıt türünde (tür verilmezse yalnız genel).</summary>
    public static IReadOnlyList<TemplateDto> ForUse(IEnumerable<TemplateDto> templates, string? entityKey) =>
        [.. templates.Where(t => t.Status == Active && (string.IsNullOrEmpty(t.EntityKey) || t.EntityKey == entityKey))];

    /// <summary>Otomasyon eyleminde seçilebilenler: etkin, kuruluş kapsamlı, genel ya da kuralın kayıt türüne bağlı şablonlar.</summary>
    public static IReadOnlyList<TemplateDto> ForAutomation(IEnumerable<TemplateDto> templates, string? entityKey) =>
        [.. ForUse(templates, entityKey).Where(t => t.Scope == Organization)];

    /// <summary>Seçilebilen imzalar: açıksa kendi imzalarım (varsayılan başta), ardından kuruluş imzası.</summary>
    public static IReadOnlyList<SignatureDto> SignatureChoices(IEnumerable<SignatureDto> mine, SignatureDto? organization, bool userSignaturesEnabled)
    {
        List<SignatureDto> choices = userSignaturesEnabled ? [.. mine.OrderByDescending(s => s.IsDefault)] : [];
        if (organization is not null)
        {
            choices.Add(organization);
        }

        return choices;
    }

    /// <summary>Sunucunun kendiliğinden kullanacağı imza: kendi varsayılanım, yoksa kuruluş imzası, yoksa imzasız (null).</summary>
    public static Guid? DefaultSignature(IReadOnlyList<SignatureDto> choices) =>
        (choices.FirstOrDefault(s => s.Kind == "User" && s.IsDefault) ?? choices.FirstOrDefault(s => s.Kind == Organization))?.Id;

    public static string SignatureLabel(SignatureDto signature) =>
        signature.Kind == Organization ? Texts.Get("templates.use.orgSignature") : signature.Name;

    /// <summary>Şablon metnini yazılanı silmeden yanıtın sonuna ekler; sınır aşılırsa null.</summary>
    public static string? AppendToReply(string body, string text, int maxLength)
    {
        string result = string.IsNullOrWhiteSpace(body) ? text : body.TrimEnd() + "\n\n" + text;
        return result.Length > maxLength ? null : result;
    }

    /// <summary>Gövdeye eklenen alan işareti: <c>{{anahtar}}</c>.</summary>
    public static string Tag(string fieldName) => "{{" + fieldName + "}}";

    /// <summary>Kayıt türünün görünen adı; tür yoksa genel şablon etiketi.</summary>
    public static string EntityLabel(TemplateCatalogDto? catalog, string? entityKey) =>
        string.IsNullOrEmpty(entityKey) ? Texts.Get("templates.entity.general")
            : catalog?.Entities.FirstOrDefault(e => e.EntityKey == entityKey)?.DisplayName ?? entityKey;

    /// <summary>Sunucu yalnız kaydedilmiş ve Etkin şablonu önizler/dener; değilse nedeninin sözlük anahtarı, uygunsa null.</summary>
    public static string? PreviewBlockKey(Guid? id, string? savedStatus) =>
        id is null ? "templates.preview.unsaved" : savedStatus == Active ? null : "templates.preview.draft";

    /// <summary>Önizleme kayıt seçicisinin türü: şablonun türü katalogda listeleniyorsa o, değilse null (seçici gizlenir, kayıtsız önizleme).</summary>
    public static string? PickerEntity(TemplateCatalogDto? catalog, string? entityKey) =>
        !string.IsNullOrEmpty(entityKey) && catalog?.Entities.Any(e => e.EntityKey == entityKey) == true ? entityKey : null;

    /// <summary>Kopyanın adı: sonek eklenir, ad uzunluk sınırını (150) aşmaz.</summary>
    public static string CopyName(string name, string suffix, int max = 150)
    {
        string trimmed = name.Trim();
        return trimmed.Length + suffix.Length <= max ? trimmed + suffix : trimmed[..Math.Max(0, max - suffix.Length)] + suffix;
    }

    /// <summary>"Kullanıcılar kendi imzasını tanımlayabilsin" ayarı açık mı (ayar değeri <c>true</c>/<c>false</c>; ayar yoksa varsayılan açık).</summary>
    public static bool UserSignaturesEnabled(IEnumerable<Modulix.Shared.Settings.SettingDto> settings) =>
        settings.FirstOrDefault(s => s.Key == Modulix.Shared.Settings.SettingKeys.UserSignaturesEnabled)?.Value != "false";

    /// <summary>Arama (ad, kayıt türü, kullanım etiketi) ve kayıt türü / kapsam / durum süzgeçleri; boş süzgeç hepsini geçirir.</summary>
    public static IReadOnlyList<TemplateDto> Filter(
        IEnumerable<TemplateDto> items, string? search, string? entity, string? scope, string? status, Func<string?, string>? entityLabel = null)
    {
        string term = (search ?? string.Empty).Trim();
        Func<string?, string> label = entityLabel ?? (k => k ?? string.Empty);
        return [.. items.Where(t =>
            (string.IsNullOrEmpty(entity) || t.EntityKey == entity)
            && (string.IsNullOrEmpty(scope) || t.Scope == scope)
            && (string.IsNullOrEmpty(status) || t.Status == status)
            && (term.Length == 0
                || t.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || (t.UsageLabel?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || label(t.EntityKey).Contains(term, StringComparison.CurrentCultureIgnoreCase)))];
    }

    /// <summary>Başlığa göre sıralama (anahtar biçimi <see cref="ClientSort"/> ile aynı: <c>name</c>, <c>-name</c>).</summary>
    public static IReadOnlyList<TemplateDto> Sort(IEnumerable<TemplateDto> items, string? sort, Func<string?, string> entityLabel) =>
        ClientSort.Apply(items, sort, new Dictionary<string, Func<TemplateDto, object?>>
        {
            ["name"] = t => t.Name,
            ["entity"] = t => entityLabel(t.EntityKey),
            ["usage"] = t => t.UsageLabel,
            ["language"] = t => string.Join(",", t.Texts.Select(x => x.Language)),
            ["scope"] = t => ScopeLabel(t.Scope),
            ["status"] = t => StatusLabel(t.Status),
            ["updated"] = t => t.UpdatedAt,
        });
}

/// <summary>Düzenleyicide bir dilin değiştirilebilir satırı (konu ve HTML gövde); kaydederken <see cref="TemplateTextDto"/>'ya çevrilir.</summary>
public sealed class TemplateTextRow
{
    public string Language { get; set; } = "tr";

    public string Subject { get; set; } = string.Empty;

    public string BodyHtml { get; set; } = string.Empty;

    public static TemplateTextRow From(TemplateTextDto dto) => new() { Language = dto.Language, Subject = dto.Subject, BodyHtml = dto.BodyHtml };

    public TemplateTextDto ToDto() => new(Language, Subject, BodyHtml);
}
