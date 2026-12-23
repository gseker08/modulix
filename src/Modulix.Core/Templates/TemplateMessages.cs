using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Templates;

/// <summary>
/// E-posta şablonu kural iletileri (ADR-0034 §6, ADR-0066). Anahtarlar <c>templates.server.*</c>; Türkçe metin <c>tr.json</c>'daki kalıpla aynıdır
/// (birim testle denetlenir) ve HTTP sınırında isteğin diline çevrilir.
/// </summary>
public static class TemplateMessages
{
    public static ServerMessage NotFound => ServerMessage.Of("templates.server.not-found", "Şablon bulunamadı.");

    public static ServerMessage RecordNotFound => ServerMessage.Of("templates.server.record-not-found", "Kayıt bulunamadı.");

    public static ServerMessage NameInvalid(int maxLength) =>
        ServerMessage.Of("templates.server.name-invalid", "Şablon adı zorunludur ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage NameDuplicate =>
        ServerMessage.Of("templates.server.name-duplicate", "Bu kapsamda aynı adlı bir şablon zaten var.");

    public static ServerMessage UsageLabelTooLong(int maxLength) =>
        ServerMessage.Of("templates.server.usage-label-too-long", "Kullanım etiketi en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage EntityUnknown(string entityKey) =>
        ServerMessage.Of("templates.server.entity-unknown", "Bilinmeyen ya da erişemediğiniz kayıt türü: {0}.", entityKey);

    public static ServerMessage ScopeInvalid => ServerMessage.Of("templates.server.scope-invalid", "Geçersiz kapsam.");

    public static ServerMessage StatusInvalid => ServerMessage.Of("templates.server.status-invalid", "Geçersiz durum.");

    public static ServerMessage TeamRequired => ServerMessage.Of("templates.server.team-required", "Ekip kapsamı için bir ekip seçilmeli.");

    public static ServerMessage TeamUnknown => ServerMessage.Of("templates.server.team-unknown", "Ekip bulunamadı.");

    public static ServerMessage TextsRequired =>
        ServerMessage.Of("templates.server.texts-required", "En az bir dilde konu ve gövde girilmeli.");

    public static ServerMessage LanguageInvalid(string language) =>
        ServerMessage.Of("templates.server.language-invalid", "Desteklenmeyen dil: {0}.", language);

    public static ServerMessage LanguageDuplicate(string language) =>
        ServerMessage.Of("templates.server.language-duplicate", "{0} dili birden fazla kez verilmiş.", language);

    public static ServerMessage SubjectInvalid(string language, int maxLength) =>
        ServerMessage.Of("templates.server.subject-invalid", "{0} dilinde konu zorunludur ve en çok {1} karakter olabilir.", language, maxLength);

    public static ServerMessage BodyInvalid(string language, int maxLength) =>
        ServerMessage.Of("templates.server.body-invalid", "{0} dilinde gövde zorunludur ve en çok {1} karakter olabilir.", language, maxLength);

    public static ServerMessage FieldUnknown(string placeholder) =>
        ServerMessage.Of("templates.server.field-unknown", "Şablonda bilinmeyen alan var: {0}.", placeholder);

    public static ServerMessage NotActive =>
        ServerMessage.Of("templates.server.not-active", "Yalnızca etkin şablon doldurulabilir ve gönderilebilir.");

    public static ServerMessage Conflict =>
        ServerMessage.Of("templates.server.conflict", "Şablon başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");

    public static ServerMessage DeleteVersionRequired =>
        ServerMessage.Of("templates.server.delete-version-required", "Silmek için sürüm (version) gerekli.");

    public static ServerMessage TooManyTemplates(int max) =>
        ServerMessage.Of("templates.server.too-many-templates", "Firma başına en çok {0} şablon tanımlanabilir.", max);

    public static ServerMessage ManageRequired =>
        ServerMessage.Of("templates.server.manage-required", "Kuruluş ve ekip şablonlarını yönetmek için şablon yönetim izni gerekir.");

    public static ServerMessage ActiveMemberRequired =>
        ServerMessage.Of("templates.server.active-member-required", "Bu işlem için etkin üyelik ve yazma erişimi gerekir.");

    public static ServerMessage OwnerInvalid =>
        ServerMessage.Of("templates.server.owner-invalid", "Yeni sahip bu firmanın etkin bir üyesi olmalıdır.");

    public static ServerMessage OwnerPermissionRequired =>
        ServerMessage.Of("templates.server.owner-permission", "Yeni sahibin şablon görme izni olmalıdır.");

    public static ServerMessage TestRateLimited(int perHour) =>
        ServerMessage.Of("templates.server.test-rate-limited", "Deneme e-postası saatte en çok {0} kez gönderilebilir.", perHour);

    public static ServerMessage TestNoAddress =>
        ServerMessage.Of("templates.server.test-no-address", "Hesabınızda e-posta adresi yok; deneme e-postası gönderilemez.");

    public static ServerMessage UsePermissionRequired =>
        ServerMessage.Of("templates.server.use-permission", "Şablon seçmek için şablon görme izni gerekir.");

    public static ServerMessage EntityMismatch =>
        ServerMessage.Of("templates.server.entity-mismatch", "Bu şablon bu kayıt türünde kullanılamaz.");

    public static ServerMessage ComposeSubjectInvalid(int maxLength) =>
        ServerMessage.Of("templates.server.compose-subject-invalid", "Konu zorunludur, tek satır olmalı ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage ComposeBodyInvalid(int maxLength) =>
        ServerMessage.Of("templates.server.compose-body-invalid", "İleti zorunludur ve en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage TooManyAttachments(int max) =>
        ServerMessage.Of("templates.server.attachment-count", "Bir şablona en çok {0} ek dosya eklenebilir.", max);

    public static ServerMessage AttachmentsTooLarge(int maxMegabytes) =>
        ServerMessage.Of("templates.server.attachment-total", "Ek dosyaların toplam boyutu en çok {0} MB olabilir.", maxMegabytes);

    public static ServerMessage AttachmentNotFound =>
        ServerMessage.Of("templates.server.attachment-not-found", "Ek dosya bulunamadı.");

    public static ServerMessage AttachmentVersionRequired =>
        ServerMessage.Of("templates.server.attachment-version", "Ek işlemi için şablon sürümü gerekir.");

    public static ServerMessage AttachmentSelectionInvalid =>
        ServerMessage.Of("templates.server.attachment-selection", "Seçilen eklerden biri bu şablonda yok.");

    public static ServerMessage ComposeUnfilled =>
        ServerMessage.Of("templates.server.compose-unfilled", "Konu ya da iletide doldurulmamış bir alan işareti kaldı.");

    public static ServerMessage DocumentEntityRequired =>
        ServerMessage.Of("templates.server.entity-required", "Kayıt türü seçilmeli.");

    public static ServerMessage DocumentEntityMismatch =>
        ServerMessage.Of("templates.server.document-entity-mismatch", "Şablon bu kayıt türü için tanımlanmamış.");

    public static ServerMessage DocumentReadRequired =>
        ServerMessage.Of("templates.server.document-read-required", "Belge oluşturmak için şablonları görme izni de gerekir.");

    public static ServerMessage DocumentTextsRequired =>
        ServerMessage.Of("templates.server.document-texts-required", "En az bir dilde gövde girilmeli.");

    public static ServerMessage DocumentKindTooLong(int maxLength) =>
        ServerMessage.Of("templates.server.document-kind-too-long", "Belge türü en çok {0} karakter olabilir.", maxLength);

    public static ServerMessage MarginInvalid(int min, int max) =>
        ServerMessage.Of("templates.server.margin-invalid", "Kenar boşluğu {0} ile {1} mm arasında olmalı.", min, max);

    public static ServerMessage DocumentTooComplex(int rows, int columns, int depth) =>
        ServerMessage.Of("templates.server.document-too-complex", "Belge içeriği çok karmaşık: tablo en çok {0} satır ve {1} sütun, iç içelik en çok {2} düzey olabilir.", rows, columns, depth);

    public static ServerMessage DocumentTooManyPages(int max) =>
        ServerMessage.Of("templates.server.document-too-many-pages", "Belge en çok {0} sayfa olabilir.", max);

    public static ServerMessage DocumentLinePlacement =>
        ServerMessage.Of("templates.server.document-line-placement", "Kalem alanları yalnız gövdede, bir tablo satırının içinde kullanılabilir.");

    public static ServerMessage DocumentLineUnsupported =>
        ServerMessage.Of("templates.server.document-line-unsupported", "Bu kayıt türünde kalem alanı kullanılamaz.");

    public static ServerMessage DocumentLineRowSpan =>
        ServerMessage.Of("templates.server.document-line-rowspan", "Kalem satırı bulunan tabloda dikey birleştirme (rowspan) kullanılamaz.");

    public static ServerMessage DocumentLineNestedTable =>
        ServerMessage.Of("templates.server.document-line-nested-table", "Kalem satırının içine tablo konulamaz.");

    public static ServerMessage DocumentRenderFailed =>
        ServerMessage.Of("templates.server.document-render-failed", "Belge oluşturulamadı: içerik sayfaya sığmıyor ya da yazı tipinde olmayan bir karakter (ör. emoji) var.");

    public static ServerMessage DocumentRendererBusy =>
        ServerMessage.Of("templates.server.document-renderer-busy", "Şu anda çok sayıda belge oluşturuluyor; biraz sonra yeniden deneyin.");

    public static ServerMessage HeaderFooterTooLong(string language, int maxLength) =>
        ServerMessage.Of("templates.server.header-footer-too-long", "{0} dilinde üst ve alt bilgi en çok {1} karakter olabilir.", language, maxLength);
}
