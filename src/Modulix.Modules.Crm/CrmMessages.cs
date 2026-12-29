using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Crm;

/// <summary>
/// CRM'in sunucu iletileri (ADR-0034 §6, aşama 4 dilim 18d-1): kayıt alanlarının biçim iletileri, bağlı kayıt denetimleri ve
/// CRM iş kurallarının iletileri. Anahtarlar <c>crm.server.*</c>; Türkçe metin <c>tr.json</c>'daki kalıpla aynıdır (birim testle
/// denetlenir) ve HTTP sınırında isteğin diline çevrilir. Ortak iletiler (<see cref="ServerMessages"/>) burada yinelenmez.
/// </summary>
internal static class CrmMessages
{
    /// <summary>Bağlı kayıt denetimleri.</summary>
    public static class Lookup
    {
        public static ServerMessage CompanyNotFound => ServerMessage.Of("crm.server.lookup.company-not-found", "Firma bulunamadı.");

        public static ServerMessage ContactNotFound => ServerMessage.Of("crm.server.lookup.contact-not-found", "Kişi bulunamadı.");

        public static ServerMessage CampaignNotFound => ServerMessage.Of("crm.server.lookup.campaign-not-found", "Kampanya bulunamadı.");

        public static ServerMessage ContactNotOfCompany =>
            ServerMessage.Of("crm.server.lookup.contact-not-of-company", "Kişi seçilen firmayla ilişkili değil.");

        public static ServerMessage ContactNotRelated => ServerMessage.Of("crm.server.lookup.contact-not-related", "Kişi bu firmayla ilişkili değil.");

        public static ServerMessage OpportunityNotOfCompany =>
            ServerMessage.Of("crm.server.lookup.opportunity-not-of-company", "Fırsat seçilen firmaya ait değil.");

        public static ServerMessage LocationNotOfCompany =>
            ServerMessage.Of("crm.server.lookup.location-not-of-company", "Lokasyon bu firmaya ait değil.");

        public static ServerMessage RelationNotOfContact =>
            ServerMessage.Of("crm.server.lookup.relation-not-of-contact", "İlişki bu kişiye ait değil.");
    }

    /// <summary>Firma, firma ilişkisi, lokasyon, adres ve iletişim noktası iletileri.</summary>
    public static class Company
    {
        public static ServerMessage AlreadyInCrm => ServerMessage.Of("crm.server.company.already-in-crm", "Bu firma CRM'de zaten kayıtlı.");

        public static ServerMessage TaxNumberTaken =>
            ServerMessage.Of("crm.server.company.tax-number-taken", "Bu vergi numarasıyla kayıtlı bir firma var.");

        /// <summary>Kapsam dışı kaydı gizleyen rollerde çakışma iletisine eklenen yönlendirme (ADR-0026 K9).</summary>
        public static ServerMessage AlreadyInCrmReferral =>
            ServerMessage.Of("crm.server.company.already-in-crm.referral",
                "Bu firma CRM'de zaten kayıtlı. Kaydı göremiyorsanız yetkili (merkez) kullanıcıya başvurun.");

        public static ServerMessage TaxNumberTakenReferral =>
            ServerMessage.Of("crm.server.company.tax-number-taken.referral",
                "Bu vergi numarasıyla kayıtlı bir firma var. Kaydı göremiyorsanız yetkili (merkez) kullanıcıya başvurun.");

        public static ServerMessage NationalIdLength =>
            ServerMessage.Of("crm.server.company.national-id-length", "T.C. kimlik numarası 11 haneli olmalıdır.");

        public static ServerMessage TaxNumberLength => ServerMessage.Of("crm.server.company.tax-number-length", "Vergi numarası 10 haneli olmalıdır.");

        public static ServerMessage HasDirectory =>
            ServerMessage.Of("crm.server.company.has-directory", "Firmanın lokasyonları veya firma ilişkileri var; önce onları kaldırın.");

        public static ServerMessage SelfRelation => ServerMessage.Of("crm.server.company.self-relation", "Bir firma kendisine bağlanamaz.");

        public static ServerMessage RelationExists =>
            ServerMessage.Of("crm.server.company.relation-exists", "Bu iki firma arasında zaten aktif bir ilişki var.");

        public static ServerMessage RelationCycle => ServerMessage.Of("crm.server.company.relation-cycle", "Bu bağ firma hiyerarşisinde döngü oluşturur.");

        public static ServerMessage ContactAlreadyLinked =>
            ServerMessage.Of("crm.server.company.contact-already-linked", "Bu kişi bu firmayla zaten ilişkili.");

        public static ServerMessage PrimaryContactExists =>
            ServerMessage.Of("crm.server.company.primary-contact-exists",
                "Bu firmada zaten bir ana irtibat var; önce onun ana irtibat işaretini kaldırın.");

        public static ServerMessage LocationCodeTaken =>
            ServerMessage.Of("crm.server.company.location-code-taken", "Bu kod firmanın başka bir lokasyonunda kullanılıyor.");

        public static ServerMessage PrimaryAddressExists =>
            ServerMessage.Of("crm.server.company.primary-address-exists",
                "Bu sahipte zaten bir ana adres var; önce onun ana adres işaretini kaldırın.");

        public static ServerMessage ContactPointPhone =>
            ServerMessage.Of("crm.server.company.contact-point-phone",
                "Geçerli bir telefon numarası girin (7-15 rakam; dahili numara nota yazılır).");

        public static ServerMessage ContactPointPhoneLength(int max) =>
            ServerMessage.Of("crm.server.company.contact-point-phone-length", "Telefon en fazla {0} karakter olabilir.", max);

        public static ServerMessage ContactPointExists =>
            ServerMessage.Of("crm.server.company.contact-point-exists", "Bu iletişim noktası aynı sahipte zaten kayıtlı.");

        public static ServerMessage PrimaryContactPointExists =>
            ServerMessage.Of("crm.server.company.primary-contact-point-exists",
                "Bu sahipte bu kanal için zaten bir ana kayıt var; önce onun ana işaretini kaldırın.");

        public static ServerMessage IndustryNotInCatalog => ServerMessage.Of("crm.server.company.industry-not-in-catalog", "Katalogda olmayan sektör.");

        public static ServerMessage IndustryRetired => ServerMessage.Of("crm.server.company.industry-retired", "Bu sektör artık kullanılmıyor.");

        public static ServerMessage UnknownServiceActivities(string activities) =>
            ServerMessage.Of("crm.server.company.unknown-service-activities", "Katalogda olmayan faaliyet: {0}.", activities);

        public static ServerMessage ServiceNotActivity(string codes) =>
            ServerMessage.Of("crm.server.company.service-not-activity",
                "Hizmet kapsamı için sektör veya grup değil, faaliyet seçilmeli: {0}.", codes);

        public static ServerMessage InactiveServiceActivities(string activities) =>
            ServerMessage.Of("crm.server.company.inactive-service-activities", "Pasif faaliyet eklenemez: {0}.", activities);

        public static ServerMessage MergeChoice =>
            ServerMessage.Of("crm.server.company.merge-choice", "Değer \"source\" veya \"target\" olmalıdır.");
    }

    /// <summary>Kişi iletileri.</summary>
    public static class Contact
    {
        public static ServerMessage AlreadyInCrm => ServerMessage.Of("crm.server.contact.already-in-crm", "Bu kişi CRM'de zaten kayıtlı.");
    }

    /// <summary>Müşteri adayı (lead) kayıtları, iş akışı, dönüşüm, form ve puan kuralı iletileri.</summary>
    public static class Lead
    {
        public static ServerMessage AssignOpenOnly => ServerMessage.Of("crm.server.lead.assign-open-only", "Yalnızca açık müşteri adayları atanabilir.");

        public static ServerMessage ContactingNotAllowed =>
            ServerMessage.Of("crm.server.lead.contacting-not-allowed",
                "İletişime geçilebilmesi için müşteri adayı yeni ya da daha sonra takipte olmalıdır.");

        public static ServerMessage AlreadyQualified => ServerMessage.Of("crm.server.lead.already-qualified", "Müşteri adayı zaten nitelikli.");

        public static ServerMessage QualifyNotAllowed =>
            ServerMessage.Of("crm.server.lead.qualify-not-allowed", "Bu durumdaki müşteri adayı nitelendirilemez.");

        public static ServerMessage AlreadyNurturing =>
            ServerMessage.Of("crm.server.lead.already-nurturing",
                "Müşteri adayı zaten daha sonra takipte (tarihi değiştirmek için yeniden takibe alın).");

        public static ServerMessage NurtureNotAllowed => ServerMessage.Of("crm.server.lead.nurture-not-allowed", "Bu durumdaki müşteri adayı takibe alınamaz.");

        public static ServerMessage DisqualifyOpenOnly =>
            ServerMessage.Of("crm.server.lead.disqualify-open-only", "Yalnızca açık müşteri adayları elenebilir.");

        public static ServerMessage ConvertedCannotReopen =>
            ServerMessage.Of("crm.server.lead.converted-cannot-reopen", "Dönüştürülmüş müşteri adayı yeniden açılamaz.");

        public static ServerMessage ReopenDisqualifiedOnly =>
            ServerMessage.Of("crm.server.lead.reopen-disqualified-only", "Yalnızca elenmiş müşteri adayı yeniden açılabilir.");

        public static ServerMessage AlreadyConverted => ServerMessage.Of("crm.server.lead.already-converted", "Müşteri adayı zaten dönüştürülmüş.");

        /// <summary>Zaten dönüştürülmüş adayın çakışma iletisi; oluşan fırsatın kimliğiyle.</summary>
        public static ServerMessage AlreadyConvertedTo(string opportunityId) =>
            ServerMessage.Of("crm.server.lead.already-converted-to", "Müşteri adayı zaten dönüştürülmüş. Fırsat: {0}", opportunityId);

        public static ServerMessage ConvertQualifiedOnly =>
            ServerMessage.Of("crm.server.lead.convert-qualified-only", "Yalnızca nitelikli müşteri adayı dönüştürülebilir.");

        public static ServerMessage MissingNeed =>
            ServerMessage.Of("crm.server.lead.missing-need", "İhtiyaç: açıklama, ihtiyaç ya da ilgilenilen ürün/hizmet girilmeli.");

        public static ServerMessage MissingContact =>
            ServerMessage.Of("crm.server.lead.missing-contact", "İletişim: e-posta, telefon ya da mevcut kişi girilmeli.");

        public static ServerMessage MissingRequester =>
            ServerMessage.Of("crm.server.lead.missing-requester", "Talep sahibi: ad, firma adı ya da mevcut firma/kişi girilmeli.");

        public static ServerMessage QualifyIncomplete =>
            ServerMessage.Of("crm.server.lead.qualify-incomplete", "Müşteri adayı nitelendirilemedi: eksik bilgiler var.");

        public static ServerMessage DisqualificationReasonRequired =>
            ServerMessage.Of("crm.server.lead.disqualification-reason-required", "Eleme nedeni zorunludur.");

        public static ServerMessage FollowUpRequired =>
            ServerMessage.Of("crm.server.lead.follow-up-required",
                "Takip tarihi girin ya da müşteri adayına vadeli bir takip aktivitesi ekleyin.");

        public static ServerMessage FollowUpInFuture => ServerMessage.Of("crm.server.lead.follow-up-in-future", "Takip tarihi gelecekte olmalıdır.");

        public static ServerMessage ReopenReasonRequired =>
            ServerMessage.Of("crm.server.lead.reopen-reason-required", "Yeniden açma gerekçesi zorunludur.");

        public static ServerMessage ConvertPermissionDenied =>
            ServerMessage.Of("crm.server.lead.convert-permission-denied", "Müşteri adayı dönüştürme izniniz yok.");

        public static ServerMessage ConvertCompanyChoice =>
            ServerMessage.Of("crm.server.lead.convert-company-choice",
                "Mevcut bir firma seçin ya da yeni firma oluşturmayı seçin (ikisinden tam biri).");

        public static ServerMessage ConvertContactChoice =>
            ServerMessage.Of("crm.server.lead.convert-contact-choice", "Mevcut kişi ile yeni kişi oluşturma birlikte seçilemez.");

        public static ServerMessage ConvertConcurrency(long expected, long current) =>
            ServerMessage.Of("crm.server.lead.convert-concurrency",
                "Müşteri adayı siz düzenlerken değişti (beklenen sürüm {0}, güncel sürüm {1}). Güncel halini alıp tekrar deneyin.",
                expected, current);

        public static ServerMessage ConvertIncomplete =>
            ServerMessage.Of("crm.server.lead.convert-incomplete", "Müşteri adayı dönüştürülemedi: eksik bilgiler var.");

        public static ServerMessage NewContactName => ServerMessage.Of("crm.server.lead.new-contact-name", "Yeni kişi için ad ve soyad gerekir.");

        public static ServerMessage IdentityRequired =>
            ServerMessage.Of("crm.server.lead.identity-required",
                "Talep sahibini tanıtan en az bir bilgi girin (ad, firma adı, e-posta, telefon ya da mevcut firma/kişi).");

        public static ServerMessage AssignPermissionRequired =>
            ServerMessage.Of("crm.server.lead.assign-permission-required", "Başka birine atamak için atama izni gerekir.");

        public static ServerMessage FormOrigins =>
            ServerMessage.Of("crm.server.lead.form-origins",
                "Her kaynak https://alanadi[:port] biçiminde olmalı (yol, joker ya da boşluk içermez); virgül ya da satırla ayırın.");

        public static ServerMessage ScoreFieldRequired => ServerMessage.Of("crm.server.lead.score-field-required", "Puanlanacak alanı seçin.");

        public static ServerMessage ScoreOperatorNotAllowed(string field) =>
            ServerMessage.Of("crm.server.lead.score-operator-not-allowed", "\"{0}\" alanı için bu karşılaştırma kullanılamaz.", field);

        public static ServerMessage ScoreValueRequired => ServerMessage.Of("crm.server.lead.score-value-required", "Karşılaştırılacak değeri girin.");

        public static ServerMessage ScorePointsNonZero =>
            ServerMessage.Of("crm.server.lead.score-points-non-zero", "Puan sıfır olamaz; -100 ile 100 arasında bir değer girin.");

        public static ServerMessage ReportRangeTitle => ServerMessage.Of("crm.server.lead.report-range.title", "Geçersiz tarih aralığı.");

        public static ServerMessage ReportRangeDetail => ServerMessage.Of("crm.server.lead.report-range.detail", "Başlangıç, bitişten önce olmalıdır.");
    }

    /// <summary>Fırsat kayıtları, aşama/kapanış iş akışı ve fırsat raporu iletileri.</summary>
    public static class Opportunity
    {
        public static ServerMessage NotFound => ServerMessage.Of("crm.server.opportunity.not-found", "Fırsat bulunamadı.");

        public static ServerMessage StageOnHold =>
            ServerMessage.Of("crm.server.opportunity.stage-on-hold", "Beklemedeki fırsatın durumu değiştirilemez; önce beklemeden çıkarın.");

        public static ServerMessage StageClosed =>
            ServerMessage.Of("crm.server.opportunity.stage-closed", "Kapanmış fırsatın durumu değiştirilemez; önce yeniden açın.");

        public static ServerMessage CloseOnHold =>
            ServerMessage.Of("crm.server.opportunity.close-on-hold", "Beklemedeki fırsat kapatılamaz; önce beklemeden çıkarın.");

        public static ServerMessage AlreadyClosed => ServerMessage.Of("crm.server.opportunity.already-closed", "Fırsat zaten kapanmış.");

        public static ServerMessage AlreadyOnHold => ServerMessage.Of("crm.server.opportunity.already-on-hold", "Fırsat zaten beklemede.");

        public static ServerMessage HoldClosed => ServerMessage.Of("crm.server.opportunity.hold-closed", "Kapanmış fırsat beklemeye alınamaz.");

        public static ServerMessage ResumeOnHoldOnly =>
            ServerMessage.Of("crm.server.opportunity.resume-on-hold-only", "Yalnızca beklemedeki fırsat beklemeden çıkarılır.");

        public static ServerMessage ReopenClosedOnly =>
            ServerMessage.Of("crm.server.opportunity.reopen-closed-only",
                "Yalnızca kapanmış (kazanılan, kaybedilen ya da iptal edilen) fırsat yeniden açılır.");

        public static ServerMessage UnknownStage =>
            ServerMessage.Of("crm.server.opportunity.unknown-stage", "Listede olmayan ya da kullanılmayan durum.");

        public static ServerMessage StageNeedsClose =>
            ServerMessage.Of("crm.server.opportunity.stage-needs-close",
                "Kazanıldı/kaybedildi durumuna geçmek için fırsatı kapatın (kazan / kaybet).");

        public static ServerMessage CloseDateInFuture =>
            ServerMessage.Of("crm.server.opportunity.close-date-in-future", "Gerçek kapanış tarihi gelecekte olamaz.");

        public static ServerMessage WonAmountNegative =>
            ServerMessage.Of("crm.server.opportunity.won-amount-negative", "Kazanılan tutar negatif olamaz.");

        public static ServerMessage NoWonStage =>
            ServerMessage.Of("crm.server.opportunity.no-won-stage", "Kazanıldı kategorisinde etkin bir durum bulunamadı.");

        public static ServerMessage LossReasonRequired =>
            ServerMessage.Of("crm.server.opportunity.loss-reason-required", "Kaybetme nedeni zorunludur.");

        public static ServerMessage UnknownLossReason =>
            ServerMessage.Of("crm.server.opportunity.unknown-loss-reason", "Listede olmayan ya da kullanılmayan kaybetme nedeni.");

        public static ServerMessage OtherReasonText =>
            ServerMessage.Of("crm.server.opportunity.other-reason-text", "\"Diğer\" nedeni için açıklama girin.");

        public static ServerMessage CompetitorReasonOnly =>
            ServerMessage.Of("crm.server.opportunity.competitor-reason-only",
                "Kazanan rakip yalnızca \"rakibe kaybedildi\" kategorisindeki nedenlerle belirtilir.");

        public static ServerMessage CompetitorNotListed =>
            ServerMessage.Of("crm.server.opportunity.competitor-not-listed", "Rakip bu fırsatın rakipleri arasında değil.");

        public static ServerMessage CompetitorNotFound =>
            ServerMessage.Of("crm.server.opportunity.competitor-record-not-found", "Rakip bulunamadı.");

        public static ServerMessage CompetitorInactive =>
            ServerMessage.Of("crm.server.opportunity.competitor-record-inactive", "Pasif rakip fırsata eklenemez; önce rakibi etkinleştirin.");

        public static ServerMessage CompetitorAlreadyAdded =>
            ServerMessage.Of("crm.server.opportunity.competitor-already-added", "Bu rakip fırsata zaten eklenmiş.");

        public static ServerMessage AmountFromLines =>
            ServerMessage.Of("crm.server.opportunity.amount-from-lines", "Tutar ürün satırlarından hesaplanıyor; elle değiştirilemez. Önce tutar kaynağını \"Elle\" yapın.");

        public static ServerMessage PricingLocked =>
            ServerMessage.Of("crm.server.opportunity.pricing-locked", "Kapanmış fırsatın fiyat listesi ve tutar kaynağı değiştirilemez.");

        public static ServerMessage AmountSourceDenied =>
            ServerMessage.Of("crm.server.opportunity.amount-source-denied", "Tutar kaynağını değiştirmek için fırsat tutarlarını görme izni gerekir.");

        public static ServerMessage LinesLocked =>
            ServerMessage.Of("crm.server.opportunity.lines-locked", "Kapanmış fırsatın ürün satırları değiştirilemez.");

        public static ServerMessage CurrencyLockedByLines =>
            ServerMessage.Of("crm.server.opportunity.currency-locked-by-lines", "Ürün satırı olan fırsatın para birimi değiştirilemez.");

        public static ServerMessage PriceListCurrency(string currency) =>
            ServerMessage.Of("crm.server.opportunity.price-list-currency", "Fiyat listesi para birimi ({0}) fırsatın para biriminden farklı.", currency);

        public static ServerMessage LineNameRequired => ServerMessage.Of("crm.server.opportunity.line-name-required", "Satır adı zorunludur.");

        public static ServerMessage LineQuantityInvalid => ServerMessage.Of("crm.server.opportunity.line-quantity-invalid", "Miktar sıfırdan büyük olmalıdır.");

        public static ServerMessage LinePriceNegative => ServerMessage.Of("crm.server.opportunity.line-price-negative", "Birim fiyat negatif olamaz.");

        public static ServerMessage LineDiscountPercentInvalid =>
            ServerMessage.Of("crm.server.opportunity.line-discount-invalid", "İndirim türü geçersiz ya da yüzde 0-100 arasında değil.");

        public static ServerMessage LineDiscountExceeds =>
            ServerMessage.Of("crm.server.opportunity.line-discount-exceeds", "İndirim satır tutarını aşamaz ve negatif olamaz.");

        public static ServerMessage LineProductNotFound => ServerMessage.Of("crm.server.opportunity.line-product-not-found", "Ürün bulunamadı.");

        public static ServerMessage LineProductNotSellable =>
            ServerMessage.Of("crm.server.opportunity.line-product-not-sellable", "Pasif ya da taslak ürün fırsata eklenemez.");

        public static ServerMessage LineLimit(int max) =>
            ServerMessage.Of("crm.server.opportunity.line-limit", "Bir fırsatta en fazla {0} ürün satırı olabilir.", max);

        public static ServerMessage CompetitorNameTaken =>
            ServerMessage.Of("crm.server.competitor.name-taken", "Bu adla bir rakip zaten kayıtlı.");

        public static ServerMessage CompetitorInUse =>
            ServerMessage.Of("crm.server.competitor.in-use", "Fırsatlara bağlı rakip silinemez; pasifleştirin.");

        public static ServerMessage RecontactInFuture =>
            ServerMessage.Of("crm.server.opportunity.recontact-in-future", "Yeniden iletişim tarihi gelecekte olmalıdır.");

        public static ServerMessage RecontactRequired =>
            ServerMessage.Of("crm.server.opportunity.recontact-required", "Takip aktivitesi için yeniden iletişim tarihi girin.");

        public static ServerMessage FollowUpPermission =>
            ServerMessage.Of("crm.server.opportunity.follow-up-permission", "Takip aktivitesi oluşturmak için aktivite yazma izni gerekir.");

        public static ServerMessage NoLostStage =>
            ServerMessage.Of("crm.server.opportunity.no-lost-stage", "Kaybedildi kategorisinde etkin bir durum bulunamadı.");

        public static ServerMessage CancelReasonRequired =>
            ServerMessage.Of("crm.server.opportunity.cancel-reason-required", "İptal gerekçesi zorunludur.");

        public static ServerMessage HoldReasonRequired =>
            ServerMessage.Of("crm.server.opportunity.hold-reason-required", "Beklemeye alma gerekçesi zorunludur.");

        public static ServerMessage ReviewDateInFuture =>
            ServerMessage.Of("crm.server.opportunity.review-date-in-future", "Yeniden değerlendirme tarihi gelecekte olmalıdır.");

        public static ServerMessage ReopenReasonRequired =>
            ServerMessage.Of("crm.server.opportunity.reopen-reason-required", "Yeniden açma gerekçesi zorunludur.");

        public static ServerMessage ReopenStage =>
            ServerMessage.Of("crm.server.opportunity.reopen-stage", "Yeniden açılan fırsat için etkin, açık bir durum seçin.");

        public static ServerMessage ExpectedCloseInPast =>
            ServerMessage.Of("crm.server.opportunity.expected-close-in-past", "Tahmini kapanış tarihi geçmişte olamaz.");

        public static ServerMessage ProbabilityRange =>
            ServerMessage.Of("crm.server.opportunity.probability-range", "Olasılık 0 ile 100 arasında olmalıdır.");

        public static ServerMessage NewMustBeOpen =>
            ServerMessage.Of("crm.server.opportunity.new-must-be-open",
                "Yeni fırsat açık bir durumda başlamalıdır (kazanıldı/kaybedildi durumu seçilemez).");

        public static ServerMessage StageByActionOnly =>
            ServerMessage.Of("crm.server.opportunity.stage-by-action-only",
                "Durum ve kayıt durumu yalnızca durum değiştirme / kapatma eylemleriyle değişir.");

        public static ServerMessage StageStatusMismatch => ServerMessage.Of("crm.server.opportunity.stage-status-mismatch", "Durum ile kayıt durumu çelişiyor.");

        public static ServerMessage WonAmountRequired =>
            ServerMessage.Of("crm.server.opportunity.won-amount-required", "Kazanılan tutar girilmeli (fırsat tutarı da bilinmiyor).");

        public static ServerMessage StageFieldRequired(string stage) =>
            ServerMessage.Of("crm.server.opportunity.stage-field-required", "\"{0}\" durumuna geçmek için bu alan dolu olmalı.", stage);

        public static ServerMessage ContactAlreadyLinked =>
            ServerMessage.Of("crm.server.opportunity.contact-already-linked", "Bu kişi bu fırsata zaten bağlı.");

        public static ServerMessage PrimaryContactExists =>
            ServerMessage.Of("crm.server.opportunity.primary-contact-exists", "Bu fırsatta zaten bir ana irtibat var; önce onun işaretini kaldırın.");

        public static ServerMessage AlternativeCurrencyRequired =>
            ServerMessage.Of("crm.server.opportunity.alternative-currency-required", "Alternatif teklif tutarı için para birimi girin.");
    }

    /// <summary>Aktivite kayıtları, durum geçişleri, zamanlama, ilişki ve katılımcı iletileri.</summary>
    public static class Activity
    {
        public static ServerMessage NotFound => ServerMessage.Of("crm.server.activity.not-found", "Aktivite bulunamadı.");

        public static ServerMessage LeadNotFound => ServerMessage.Of("crm.server.activity.lead-not-found", "Müşteri adayı bulunamadı.");

        public static ServerMessage AlreadyInStatus => ServerMessage.Of("crm.server.activity.already-in-status", "Aktivite zaten bu durumda.");

        public static ServerMessage StatusNotForType => ServerMessage.Of("crm.server.activity.status-not-for-type", "Bu tür aktivite bu duruma geçemez.");

        public static ServerMessage SentEmailLocked => ServerMessage.Of("crm.server.activity.sent-email-locked", "Gönderilmiş e-posta değiştirilemez.");

        public static ServerMessage TransitionNotAllowed =>
            ServerMessage.Of("crm.server.activity.transition-not-allowed", "Bu durumdan istenen duruma geçilemez.");

        public static ServerMessage AllDayStartRequired =>
            ServerMessage.Of("crm.server.activity.all-day-start-required", "Tüm gün etkinliğinde başlangıç tarihi zorunludur.");

        public static ServerMessage AllDayNoTime => ServerMessage.Of("crm.server.activity.all-day-no-time", "Tüm gün etkinliği saat içermez.");

        public static ServerMessage DateRangeAllDayOnly =>
            ServerMessage.Of("crm.server.activity.date-range-all-day-only", "Tarih aralığı yalnızca tüm gün etkinliğinde kullanılır.");

        public static ServerMessage EndNeedsStart => ServerMessage.Of("crm.server.activity.end-needs-start", "Bitiş verilmişse başlangıç da verilmelidir.");

        public static ServerMessage EndAfterStart => ServerMessage.Of("crm.server.activity.end-after-start", "Bitiş, başlangıçtan sonra olmalıdır.");

        public static ServerMessage BlockReasonRequired => ServerMessage.Of("crm.server.activity.block-reason-required", "Bloke nedeni zorunludur.");

        public static ServerMessage CancelReasonRequired => ServerMessage.Of("crm.server.activity.cancel-reason-required", "İptal gerekçesi zorunludur.");

        public static ServerMessage ReopenReasonRequired =>
            ServerMessage.Of("crm.server.activity.reopen-reason-required", "Yeniden açma gerekçesi zorunludur.");

        public static ServerMessage AlreadyOpen => ServerMessage.Of("crm.server.activity.already-open", "Aktivite zaten açık.");

        public static ServerMessage RescheduleReasonRequired =>
            ServerMessage.Of("crm.server.activity.reschedule-reason-required", "Erteleme gerekçesi zorunludur.");

        public static ServerMessage RescheduleClosed =>
            ServerMessage.Of("crm.server.activity.reschedule-closed", "Kapanmış aktivite ertelenemez; önce yeniden açın.");

        public static ServerMessage Conflicts(int count) =>
            ServerMessage.Of("crm.server.activity.conflicts", "Bu saatte aynı sorumlunun {0} çakışan aktivitesi var.", count);

        public static ServerMessage ReassignClosed => ServerMessage.Of("crm.server.activity.reassign-closed", "Kapanmış aktivite yeniden atanamaz.");

        public static ServerMessage TaskNoOutcome => ServerMessage.Of("crm.server.activity.task-no-outcome", "Görevin sonuç kodu olmaz.");

        public static ServerMessage OutcomeOneOf(string allowed) =>
            ServerMessage.Of("crm.server.activity.outcome-one-of", "Sonuç şunlardan biri olmalıdır: {0}.", allowed);

        public static ServerMessage CompletedInFuture =>
            ServerMessage.Of("crm.server.activity.completed-in-future", "Tamamlanma zamanı gelecekte olamaz.");

        public static ServerMessage BlockedCannotComplete =>
            ServerMessage.Of("crm.server.activity.blocked-cannot-complete", "Bloke görev tamamlanamaz; önce engeli kaldırın.");

        public static ServerMessage NextStepSubjectRequired =>
            ServerMessage.Of("crm.server.activity.next-step-subject-required", "Sonraki adımın konusu zorunludur.");

        public static ServerMessage NotBlocked => ServerMessage.Of("crm.server.activity.not-blocked", "Aktivite bloke değil.");

        public static ServerMessage FamilyChangeLocked =>
            ServerMessage.Of("crm.server.activity.family-change-locked",
                "Başlamış ya da kapanmış bir aktivitenin türü başka bir aileye değiştirilemez.");

        public static ServerMessage TimedBlockMaxDays(int days) =>
            ServerMessage.Of("crm.server.activity.timed-block-max-days", "Zaman bloğu en fazla {0} gün olabilir.", days);

        public static ServerMessage AllDayMaxDays(int days) =>
            ServerMessage.Of("crm.server.activity.all-day-max-days", "Tüm gün etkinliği en fazla {0} gün sürebilir.", days);

        public static ServerMessage InvalidTimeZone =>
            ServerMessage.Of("crm.server.activity.invalid-time-zone", "Geçerli bir saat dilimi kimliği girin (ör. Europe/Istanbul).");

        public static ServerMessage TimeZoneRequired =>
            ServerMessage.Of("crm.server.activity.time-zone-required", "Saatli etkinlik için saat dilimi zorunludur.");

        public static ServerMessage ClosedScheduleLocked =>
            ServerMessage.Of("crm.server.activity.closed-schedule-locked", "Kapanmış aktivitenin zamanı değiştirilemez; önce yeniden açın.");

        public static ServerMessage RelationRequired =>
            ServerMessage.Of("crm.server.activity.relation-required", "Aktivite ve ilişkilendirilecek kayıt zorunludur.");

        public static ServerMessage ActivityRequired => ServerMessage.Of("crm.server.activity.activity-required", "Aktivite zorunludur.");

        public static ServerMessage RelationRecordLocked =>
            ServerMessage.Of("crm.server.activity.relation-record-locked", "Bağlı kayıt değiştirilemez; ilişkiyi silip yenisini ekleyin.");

        public static ServerMessage RelationTypeNotAllowed =>
            ServerMessage.Of("crm.server.activity.relation-type-not-allowed", "Bu kayıt türü aktiviteye bağlanamaz.");

        public static ServerMessage RelationExists => ServerMessage.Of("crm.server.activity.relation-exists", "Bu kayıt aktiviteye zaten bağlı.");

        public static ServerMessage PrimaryRelationExists =>
            ServerMessage.Of("crm.server.activity.primary-relation-exists",
                "Aktivitenin zaten birincil bir ilişkisi var; önce onu birincil olmaktan çıkarın.");

        public static ServerMessage ParticipantOneOf =>
            ServerMessage.Of("crm.server.activity.participant-one-of", "Katılımcı olarak tam olarak biri verilmelidir: kullanıcı, kişi ya da e-posta.");

        public static ServerMessage ParticipantLocked =>
            ServerMessage.Of("crm.server.activity.participant-locked", "Katılımcı değiştirilemez; silip yenisini ekleyin.");

        public static ServerMessage ParticipantExists => ServerMessage.Of("crm.server.activity.participant-exists", "Bu katılımcı zaten ekli.");

        public static ServerMessage BulkInvalidTitle => ServerMessage.Of("crm.server.activity.bulk-invalid.title", "Geçersiz istek.");

        public static ServerMessage BulkCount(int max) =>
            ServerMessage.Of("crm.server.activity.bulk-count", "Bir seferde 1 ile {0} arasında kayıt işlenebilir.", max);

        public static ServerMessage BulkUnknownAction => ServerMessage.Of("crm.server.activity.bulk-unknown-action", "Bilinmeyen toplu işlem.");

        public static ServerMessage BulkOwnerRequired => ServerMessage.Of("crm.server.activity.bulk-owner-required", "Yeni sorumlu zorunludur.");

        public static ServerMessage BulkShiftDays =>
            ServerMessage.Of("crm.server.activity.bulk-shift-days", "Kaydırılacak gün sayısı 1-366 arası olmalıdır.");
    }

    /// <summary>Teklif kayıtları, kalemleri, kuralları, onay ve paylaşım iletileri.</summary>
    public static class Quote
    {
        public static ServerMessage NotFound => ServerMessage.Of("crm.server.quote.not-found", "Teklif bulunamadı.");

        public static ServerMessage SubmitDraftOnly => ServerMessage.Of("crm.server.quote.submit-draft-only", "Yalnızca taslak teklif onaya gönderilebilir.");

        public static ServerMessage SubmitNeedsLines => ServerMessage.Of("crm.server.quote.submit-needs-lines", "Onaya göndermek için en az bir kalem gerekir.");

        public static ServerMessage AlreadyPending => ServerMessage.Of("crm.server.quote.already-pending", "Teklif zaten onay bekliyor.");

        public static ServerMessage NothingToWithdraw => ServerMessage.Of("crm.server.quote.nothing-to-withdraw", "Geri çekilecek bekleyen onay yok.");

        public static ServerMessage NotPending => ServerMessage.Of("crm.server.quote.not-pending", "Teklif onay beklemiyor.");

        public static ServerMessage PresentDraftOnly =>
            ServerMessage.Of("crm.server.quote.present-draft-only", "Yalnızca taslak teklif müşteriye sunulabilir.");

        public static ServerMessage PresentNeedsLines => ServerMessage.Of("crm.server.quote.present-needs-lines", "Sunmak için en az bir kalem gerekir.");

        public static ServerMessage PresentExpired =>
            ServerMessage.Of("crm.server.quote.present-expired", "Geçerlilik tarihi geçmiş teklif sunulamaz; tarihi güncelleyin.");

        public static ServerMessage ApprovalRequired =>
            ServerMessage.Of("crm.server.quote.approval-required", "İç onay tamamlanmadan teklif müşteriye sunulamaz.");

        public static ServerMessage Expired => ServerMessage.Of("crm.server.quote.expired", "Teklifin geçerlilik süresi dolmuş.");

        public static ServerMessage ShareDraft => ServerMessage.Of("crm.server.quote.share-draft", "Taslak teklif paylaşılamaz; önce müşteriye sunun.");

        public static ServerMessage ShareExpired =>
            ServerMessage.Of("crm.server.quote.share-expired", "Teklifin geçerlilik süresi dolmuş; paylaşım bağlantısı üretilemez.");

        public static ServerMessage CancelNotAllowed => ServerMessage.Of("crm.server.quote.cancel-not-allowed", "Bu durumdaki teklif iptal edilemez.");

        public static ServerMessage UnknownAction => ServerMessage.Of("crm.server.quote.unknown-action", "Bilinmeyen eylem.");

        public static ServerMessage AlreadyAccepted => ServerMessage.Of("crm.server.quote.already-accepted", "Teklif daha önce kabul edilmiş.");

        public static ServerMessage AlreadyRejected => ServerMessage.Of("crm.server.quote.already-rejected", "Teklif daha önce reddedilmiş.");

        public static ServerMessage Cancelled => ServerMessage.Of("crm.server.quote.cancelled", "Teklif iptal edilmiş.");

        public static ServerMessage Superseded => ServerMessage.Of("crm.server.quote.superseded", "Bu sürüm yeni bir revizyonla geçersizleşmiş.");

        public static ServerMessage NotPresented => ServerMessage.Of("crm.server.quote.not-presented", "Teklif henüz müşteriye sunulmamış.");

        public static ServerMessage ReviseDraft =>
            ServerMessage.Of("crm.server.quote.revise-draft", "Taslak teklif zaten düzenlenebilir; revizyon gerekmez.");

        public static ServerMessage ReviseAccepted =>
            ServerMessage.Of("crm.server.quote.revise-accepted", "Kabul edilmiş teklif yeniden yazılamaz; sonraki ticari değişiklik ayrı süreçtir.");

        public static ServerMessage ReviseNotAllowed => ServerMessage.Of("crm.server.quote.revise-not-allowed", "Bu durumdaki tekliften revizyon açılamaz.");

        public static ServerMessage RevisionReasonRequired => ServerMessage.Of("crm.server.quote.revision-reason-required", "Revizyon gerekçesi zorunludur.");

        public static ServerMessage ReasonRequired => ServerMessage.Of("crm.server.quote.reason-required", "Gerekçe zorunludur.");

        public static ServerMessage ActionNotAllowed => ServerMessage.Of("crm.server.quote.action-not-allowed", "Bu işlem şu an yapılamaz.");

        public static ServerMessage OwnApproval => ServerMessage.Of("crm.server.quote.own-approval", "Kendi gönderdiğiniz teklifi onaylayamazsınız.");

        public static ServerMessage NotLinkedToOpportunity => ServerMessage.Of("crm.server.quote.not-linked-to-opportunity", "Teklif bu fırsata bağlı değil.");

        public static ServerMessage ImportNotDraft =>
            ServerMessage.Of("crm.server.quote.import-not-draft", "Fırsattan ürün yalnızca taslak teklife alınabilir.");

        public static ServerMessage ImportNoOpportunity =>
            ServerMessage.Of("crm.server.quote.import-no-opportunity", "Teklif bir fırsata bağlı olmadığı için ürün alınamaz.");

        public static ServerMessage ImportNoLines =>
            ServerMessage.Of("crm.server.quote.import-no-lines", "Fırsatta alınacak ürün satırı yok.");

        public static ServerMessage ImportCurrencyMismatch(string quoteCurrency, string opportunityCurrency) =>
            ServerMessage.Of("crm.server.quote.import-currency-mismatch",
                "Teklif para birimi ({0}) fırsatın para biriminden ({1}) farklı; ürünler alınamaz.", quoteCurrency, opportunityCurrency);

        public static ServerMessage PrimaryNeedsPresented =>
            ServerMessage.Of("crm.server.quote.primary-needs-presented",
                "Yalnızca müşteriye sunulmuş ya da kabul edilmiş teklif esas teklif olabilir.");

        public static ServerMessage CompareSameFamily =>
            ServerMessage.Of("crm.server.quote.compare-same-family", "Yalnızca aynı teklif ailesinin iki farklı revizyonu karşılaştırılır.");

        public static ServerMessage AcceptedNotFound => ServerMessage.Of("crm.server.quote.accepted-not-found", "Kabul edilmiş teklif bulunamadı.");

        public static ServerMessage InvalidPdf => ServerMessage.Of("crm.server.quote.invalid-pdf", "Üretilen belge geçerli bir PDF değil.");

        public static ServerMessage DocumentNotFound => ServerMessage.Of("crm.server.quote.document-not-found", "Belge bulunamadı.");

        public static ServerMessage RecipientNameTooLong => ServerMessage.Of("crm.server.quote.recipient-name-too-long", "Alıcı adı çok uzun.");

        public static ServerMessage LinkDays(int max) =>
            ServerMessage.Of("crm.server.quote.link-days", "Bağlantı süresi 1-{0} gün olmalıdır.", max);

        public static ServerMessage LinkNeedsDocument =>
            ServerMessage.Of("crm.server.quote.link-needs-document", "Bağlantı için önce müşteri belgesi (PDF) üretilmelidir.");

        public static ServerMessage RevokeReasonRequired => ServerMessage.Of("crm.server.quote.revoke-reason-required", "İptal gerekçesi zorunludur.");

        public static ServerMessage LinkNotFound => ServerMessage.Of("crm.server.quote.link-not-found", "Bağlantı bulunamadı.");

        public static ServerMessage InvalidDeliveryStatus => ServerMessage.Of("crm.server.quote.invalid-delivery-status", "Geçersiz gönderim durumu.");

        public static ServerMessage ShareNotAllowed => ServerMessage.Of("crm.server.quote.share-not-allowed", "Bu teklif paylaşılamaz.");

        public static ServerMessage TemplateNeedsEmail =>
            ServerMessage.Of("crm.server.quote.template-needs-email", "Şablon yalnızca e-posta gönderilirken seçilebilir.");

        public static ServerMessage ContentNeedsTemplate =>
            ServerMessage.Of("crm.server.quote.content-needs-template", "Konu ve ileti yalnızca şablon seçildiğinde verilebilir.");

        public static ServerMessage RevisionAndCopy => ServerMessage.Of("crm.server.quote.revision-and-copy", "Revizyon ve çoğaltma birlikte verilemez.");

        public static ServerMessage ReviseLatestOnly =>
            ServerMessage.Of("crm.server.quote.revise-latest-only", "Yalnızca ailenin son revizyonundan yeni revizyon açılır.");

        public static ServerMessage DraftRevisionExists =>
            ServerMessage.Of("crm.server.quote.draft-revision-exists", "Bu ailede zaten açık bir taslak revizyon var.");

        public static ServerMessage NotDraftLocked =>
            ServerMessage.Of("crm.server.quote.not-draft-locked", "Taslak olmayan teklif değiştirilemez; yeni revizyon açın.");

        public static ServerMessage DiscountDenied => ServerMessage.Of("crm.server.quote.discount-denied", "İndirim uygulama yetkiniz yok.");

        public static ServerMessage DiscountPoliciesInvalid =>
            ServerMessage.Of("crm.server.quote.discount-policies-invalid", "İndirim politikası listesi geçersiz.");

        public static ServerMessage DiscountPolicyNotFound =>
            ServerMessage.Of("crm.server.quote.discount-policy-not-found", "İndirim politikası bulunamadı.");

        public static ServerMessage DiscountPolicyInactive(string name) =>
            ServerMessage.Of("crm.server.quote.discount-policy-inactive", "'{0}' indirim politikası pasif.", name);

        public static ServerMessage DiscountPolicyNotValid(string name) =>
            ServerMessage.Of("crm.server.quote.discount-policy-not-valid", "'{0}' indirim politikası bugün geçerli değil.", name);

        public static ServerMessage DiscountPolicyExclusive(string name) =>
            ServerMessage.Of("crm.server.quote.discount-policy-exclusive", "'{0}' indirimi başka indirim politikasıyla birlikte uygulanamaz.", name);

        public static ServerMessage DiscountPolicyCurrency(string name, string currency) =>
            ServerMessage.Of("crm.server.quote.discount-policy-currency", "'{0}' tutar indirimi {1} para birimindedir; teklifin para biriminden farklı.", name, currency);

        public static ServerMessage DiscountPolicyGroup(string name) =>
            ServerMessage.Of("crm.server.quote.discount-policy-group", "'{0}' indirim politikası bu firmanın müşteri grubuna uygulanamaz.", name);

        public static ServerMessage DiscountPolicyLimit(int max) =>
            ServerMessage.Of("crm.server.quote.discount-policy-limit", "En fazla {0} indirim politikası seçilebilir.", max);

        public static ServerMessage ExchangeRateTogether =>
            ServerMessage.Of("crm.server.quote.exchange-rate-together", "Kur, raporlama para birimi ve kur tarihi birlikte verilmelidir.");

        public static ServerMessage ExchangeRateNotFound =>
            ServerMessage.Of("crm.server.quote.exchange-rate-not-found", "Gösterge para birimi için kur defterinde kur bulunamadı; kuru girin ya da Yönetim > Döviz kurları'na ekleyin.");

        public static ServerMessage ReportingCurrencyDifferent =>
            ServerMessage.Of("crm.server.quote.reporting-currency-different", "Raporlama para birimi teklif para biriminden farklı olmalıdır.");

        public static ServerMessage DeleteDraftOnly =>
            ServerMessage.Of("crm.server.quote.delete-draft-only", "Yalnızca taslak teklif silinebilir; diğerleri iptal edilir.");

        public static ServerMessage ContactNotOfCompany =>
            ServerMessage.Of("crm.server.quote.contact-not-of-company", "Seçilen kişi bu firmayla ilişkili değil.");

        public static ServerMessage OpportunityNotOfCompany =>
            ServerMessage.Of("crm.server.quote.opportunity-not-of-company", "Fırsat bu firmaya ait değil.");

        public static ServerMessage PriceListCurrency(string currency) =>
            ServerMessage.Of("crm.server.quote.price-list-currency", "Fiyat listesi para birimi ({0}) teklifin para biriminden farklı.", currency);

        public static ServerMessage LineLocked =>
            ServerMessage.Of("crm.server.quote.line-locked", "Taslak olmayan teklifin kalemi değiştirilemez; yeni revizyon açın.");

        public static ServerMessage LineDeleteLocked =>
            ServerMessage.Of("crm.server.quote.line-delete-locked", "Taslak olmayan teklifin kalemi silinemez; yeni revizyon açın.");

        public static ServerMessage LinePropertiesNotAllowed =>
            ServerMessage.Of("crm.server.quote.line-properties-not-allowed", "Bu kalemin ürününün ürün ailesinde özellik yok; özellik değeri gönderilemez.");

        public static ServerMessage LinePropertiesInvalid =>
            ServerMessage.Of("crm.server.quote.line-properties-invalid", "Özellik listesi geçersiz: her öğe bir anahtar ve değer içermeli, anahtar tekrar etmemelidir.");

        public static ServerMessage LinePropertyUnknown =>
            ServerMessage.Of("crm.server.quote.line-property-unknown", "Bu özellik ürünün ürün ailesinde etkin değil ya da gizli.");

        public static ServerMessage LinePropertyRequired =>
            ServerMessage.Of("crm.server.quote.line-property-required", "Zorunlu özellik: bir değer girin.");

        public static ServerMessage SurchargeLineLocked =>
            ServerMessage.Of("crm.server.quote.surcharge-line-locked", "Bu kalem bir ek ücret kuralından üretildi; düzenlenemez. Kuralı değiştirin ya da kapatın.");

        public static ServerMessage SurchargeLineDeleteLocked =>
            ServerMessage.Of("crm.server.quote.surcharge-line-delete-locked", "Kuraldan üretilen kalem silinemez; ilgili kuralı kapatın ya da koşullarını değiştirin.");

        public static ServerMessage PackageComponentLocked =>
            ServerMessage.Of("crm.server.quote.package-component-locked", "Bu kalem paketle birlikte gelen bir bileşendir; miktarı, ürünü ve üst kalemi değiştirilemez. Paket miktarını ya da ürününü değiştirin.");

        public static ServerMessage PackageComponentDeleteLocked =>
            ServerMessage.Of("crm.server.quote.package-component-delete-locked", "Paketle gelen bileşen tek başına silinemez; paketi kaldırın ya da ürününü değiştirin.");

        public static ServerMessage PackageComponentNotSellable(string code) =>
            ServerMessage.Of("crm.server.quote.package-component-not-sellable", "Paketin zorunlu bileşeni ({0}) pasif ya da taslak olduğu için paket teklife eklenemez.", code);

        public static ServerMessage ProductNotFound => ServerMessage.Of("crm.server.quote.product-not-found", "Ürün bulunamadı.");

        public static ServerMessage ProductNotSellable =>
            ServerMessage.Of("crm.server.quote.product-not-sellable", "Pasif ya da taslak ürün yeni teklif kalemine eklenemez.");

        public static ServerMessage LineNameRequired => ServerMessage.Of("crm.server.quote.line-name-required", "Kalem adı zorunludur.");

        public static ServerMessage FreeLineDenied =>
            ServerMessage.Of("crm.server.quote.free-line-denied", "Serbest kalem ekleme ve elle fiyat girme yetkiniz yok.");

        public static ServerMessage ParentRequired => ServerMessage.Of("crm.server.quote.parent-required", "Paket bileşeninin ana satırı gerekir.");

        public static ServerMessage ParentNotFound => ServerMessage.Of("crm.server.quote.parent-not-found", "Ana satır bu teklifte bulunamadı.");

        public static ServerMessage PriceNotFound => ServerMessage.Of("crm.server.quote.price-not-found", "Ürün için fiyat bulunamadı.");

        public static ServerMessage TaxModeMismatch =>
            ServerMessage.Of("crm.server.quote.tax-mode-mismatch", "Ürün fiyatının vergi dahil/hariç biçimi teklifinkiyle uyuşmuyor.");

        public static ServerMessage ManualPriceDenied =>
            ServerMessage.Of("crm.server.quote.manual-price-denied", "Elle birim fiyat girme yetkiniz yok; fiyat listeden gelir.");

        public static ServerMessage DelegatorRequired => ServerMessage.Of("crm.server.quote.delegator-required", "Vekâlet veren zorunludur.");

        public static ServerMessage DelegateRequired => ServerMessage.Of("crm.server.quote.delegate-required", "Vekil zorunludur.");

        public static ServerMessage SelfDelegation => ServerMessage.Of("crm.server.quote.self-delegation", "Kişi kendine vekâlet veremez.");

        public static ServerMessage RuleConditionRequired =>
            ServerMessage.Of("crm.server.quote.rule-condition-required", "En az bir koşul girin: indirim yüzdesi ya da genel toplam.");

        public static ServerMessage RuleDiscountRange =>
            ServerMessage.Of("crm.server.quote.rule-discount-range", "İndirim eşiği 0 ile 100 arasında (100 hariç) olmalıdır.");

        public static ServerMessage RuleStepRange => ServerMessage.Of("crm.server.quote.rule-step-range", "Onay adımı 1 ile 9 arasında olmalıdır.");

        public static ServerMessage RuleAmountNegative => ServerMessage.Of("crm.server.quote.rule-amount-negative", "Tutar eşiği negatif olamaz.");

        public static ServerMessage ReportPermission(string permission) =>
            ServerMessage.Of("crm.server.quote.report-permission", "Bu rapor için '{0}' izni gerekir.", permission);
    }

    /// <summary>Satış belgesi ve belge bağlantısı iletileri.</summary>
    public static class SalesDocuments
    {
        public static ServerMessage Archived =>
            ServerMessage.Of("crm.server.sales-document.archived", "Arşivlenmiş satış belgesi değiştirilemez; önce arşivden çıkarın.");

        public static ServerMessage DeleteNotAllowed =>
            ServerMessage.Of("crm.server.sales-document.delete-not-allowed", "Satış belgesi silinemez; arşivleyin.");

        public static ServerMessage DateRange =>
            ServerMessage.Of("crm.server.sales-document.date-range", "Geçerlilik bitişi başlangıçtan önce olamaz.");

        public static ServerMessage DocumentNotFound =>
            ServerMessage.Of("crm.server.sales-document.not-found", "Satış belgesi bulunamadı.");

        public static ServerMessage TargetNotFound =>
            ServerMessage.Of("crm.server.sales-document.target-not-found", "Bağlanacak ürün ya da rakip bulunamadı.");

        public static ServerMessage LinkExists =>
            ServerMessage.Of("crm.server.sales-document.link-exists", "Bu belge zaten bu kayda bağlı.");

        public static ServerMessage CompetitorHasDocuments =>
            ServerMessage.Of("crm.server.sales-document.competitor-has-documents", "Bağlı satış belgesi olan rakip silinemez; önce belge bağlarını kaldırın.");

        public static ServerMessage ProductHasDocuments =>
            ServerMessage.Of("crm.server.sales-document.product-has-documents", "Bağlı satış belgesi olan ürün silinemez; önce belge bağlarını kaldırın.");
    }

    public static class Segmentation
    {
        public static ServerMessage ClassName =>
            ServerMessage.Of("crm.server.segmentation.class-name", "Sınıf adı boş olamaz ve en çok 60 karakter olabilir.");

        public static ServerMessage DuplicateName =>
            ServerMessage.Of("crm.server.segmentation.duplicate-name", "Sınıf adları birbirinden farklı olmalıdır.");

        public static ServerMessage ClassCount =>
            ServerMessage.Of("crm.server.segmentation.class-count", "En az 2, en çok 10 etkin sınıf tanımlanmalıdır.");

        public static ServerMessage UnknownClass =>
            ServerMessage.Of("crm.server.segmentation.unknown-class", "Sınıf listesi güncel değil; sayfayı yenileyip yeniden deneyin.");

        public static ServerMessage ClassInUse =>
            ServerMessage.Of("crm.server.segmentation.class-in-use", "Firmada ya da fiyat listesinde kullanılan sınıf silinemez; pasife alın.");

        public static ServerMessage CannotDelete =>
            ServerMessage.Of("crm.server.segmentation.cannot-delete", "Segmentasyon ayarı silinemez.");

        public static ServerMessage ShareLimits =>
            ServerMessage.Of("crm.server.segmentation.share-limits", "Üst sınır yüzdeleri sırayla artmalı ve son etkin sınıfınki 100 olmalıdır.");

        public static ServerMessage AmountThresholds =>
            ServerMessage.Of("crm.server.segmentation.amount-thresholds", "Alt tutar eşikleri sırayla azalmalı ve son etkin sınıfınki 0 olmalıdır.");

        public static ServerMessage Period =>
            ServerMessage.Of("crm.server.segmentation.period", "Dönem 1 ile 120 ay arasında olmalıdır.");

        public static ServerMessage ClassAutomatic =>
            ServerMessage.Of("crm.server.segmentation.class-automatic", "Müşteri sınıfı otomatik hesaplanır; elle değiştirilemez.");
    }

    /// <summary>Ürün kataloğu, birim, vergi, kur, fiyat listesi, paket ve indirim politikası iletileri.</summary>
    public static class Pricing
    {
        public static ServerMessage CategoryCycle => ServerMessage.Of("crm.server.pricing.category-cycle", "Ürün ailesi kendi altına taşınamaz (döngü).");

        public static ServerMessage SurchargeAmountRequired =>
            ServerMessage.Of("crm.server.pricing.surcharge-amount-required", "Bu kural türü için sıfırdan büyük bir tutar girin.");

        public static ServerMessage SurchargePercentRequired =>
            ServerMessage.Of("crm.server.pricing.surcharge-percent-required", "Bu kural türü için sıfırdan büyük bir yüzde girin.");

        public static ServerMessage SurchargeAmountOrPercent =>
            ServerMessage.Of("crm.server.pricing.surcharge-amount-or-percent", "Bu kural türü için yalnızca tutar ya da yalnızca yüzde girilir, ikisi birlikte olmaz.");

        public static ServerMessage SurchargeTaxRequired =>
            ServerMessage.Of("crm.server.pricing.surcharge-tax-required", "Vergi oranı girin; kuraldan üretilen teklif satırı bu oranla hesaplanır.");

        public static ServerMessage SurchargeBaseRequired =>
            ServerMessage.Of("crm.server.pricing.surcharge-base-required", "Yüzde için taban anahtarı girin.");

        public static ServerMessage SurchargeGroupRequired =>
            ServerMessage.Of("crm.server.pricing.surcharge-group-required", "Asgari bedel kuralı için grup girin.");

        public static ServerMessage SurchargeDurationRequired =>
            ServerMessage.Of("crm.server.pricing.surcharge-duration-required", "Süre aşımı kuralı için süre anahtarı girin.");

        public static ServerMessage SurchargeMinimumNoMultiplier =>
            ServerMessage.Of("crm.server.pricing.surcharge-minimum-no-multiplier", "Asgari bedel kuralı çarpan anahtarı alamaz.");

        public static ServerMessage SurchargeKeyInvalid =>
            ServerMessage.Of("crm.server.pricing.surcharge-key-invalid", "Anahtar yalnızca harf, rakam, nokta, alt çizgi ve tire içerebilir (en çok 100 karakter).");

        public static ServerMessage SurchargeListInvalid =>
            ServerMessage.Of("crm.server.pricing.surcharge-list-invalid", "Liste geçersiz: çarpan anahtarları geçerli ve tekrarsız, koşullar anahtar, işleç ve değer içermelidir.");

        public static ServerMessage CategoryInUse =>
            ServerMessage.Of("crm.server.pricing.category-in-use", "Alt ailesi ya da ürünü olan ürün ailesi silinemez; pasifleştirin.");

        public static ServerMessage UnitFactorPositive =>
            ServerMessage.Of("crm.server.pricing.unit-factor-positive", "Dönüşüm katsayısı sıfırdan büyük olmalıdır.");

        public static ServerMessage UnitCodeTaken => ServerMessage.Of("crm.server.pricing.unit-code-taken", "Bu birim kodu zaten kullanılıyor.");

        public static ServerMessage UnitInUseLocked =>
            ServerMessage.Of("crm.server.pricing.unit-in-use-locked",
                "Ürünlerde kullanılan birimin grubu ve katsayısı değiştirilemez; yeni birim tanımlayın.");

        public static ServerMessage UnitInUse => ServerMessage.Of("crm.server.pricing.unit-in-use", "Ürünlerde kullanılan birim silinemez.");

        public static ServerMessage UnitInPriceItem =>
            ServerMessage.Of("crm.server.pricing.unit-in-price-item", "Fiyat listesi kaleminde kullanılan birim silinemez.");

        public static ServerMessage ListPriceCurrencyRequired =>
            ServerMessage.Of("crm.server.pricing.list-price-currency-required", "Liste fiyatı için para birimi zorunludur.");

        public static ServerMessage ProductUnitGroupLocked =>
            ServerMessage.Of("crm.server.pricing.product-unit-group-locked",
                "Fiyat listesi kaleminde birimi kullanılan ürünün temel birimi başka bir birim grubuna taşınamaz.");

        public static ServerMessage ItemUnitGroup =>
            ServerMessage.Of("crm.server.pricing.item-unit-group", "Kalem birimi ürünün temel birimiyle aynı birim grubunda olmalıdır.");

        public static ServerMessage ItemFreeAmountOnly =>
            ServerMessage.Of("crm.server.pricing.item-free-amount-only", "Ücretsiz satır yalnızca Tutar yönteminde olabilir.");

        public static ServerMessage ItemFlatAmountOnly =>
            ServerMessage.Of("crm.server.pricing.item-flat-amount-only", "Sabit (Flat) kademeli listede yalnızca Tutar yöntemi kullanılabilir.");

        public static ServerMessage ItemCostPermission =>
            ServerMessage.Of("crm.server.pricing.item-cost-permission", "Maliyet tabanlı fiyat yöntemi için maliyet görme izni gerekir.");

        public static ServerMessage ItemPercentRequired =>
            ServerMessage.Of("crm.server.pricing.item-percent-required", "Bu yöntem için yüzde zorunludur.");

        public static ServerMessage ItemQuantitySellingInvalid =>
            ServerMessage.Of("crm.server.pricing.item-quantity-selling-invalid", "Satılabilir miktar seçeneği geçersiz.");

        public static ServerMessage PublishItemFailed(string productCode, string reason) =>
            ServerMessage.Of("crm.server.pricing.publish-item-failed", "Yayımlanamadı: '{0}' ürününün fiyat hesabı başarısız. {1}", productCode, reason);

        public static ServerMessage UnitGroupNotFound =>
            ServerMessage.Of("crm.server.pricing.unit-group-not-found", "Birim grubu bulunamadı.");

        public static ServerMessage UnitGroupInactive =>
            ServerMessage.Of("crm.server.pricing.unit-group-inactive", "Pasif gruba birim eklenemez; önce grubu etkinleştirin.");

        public static ServerMessage UnitGroupLocked =>
            ServerMessage.Of("crm.server.pricing.unit-group-locked", "Birim başka bir gruba taşınamaz.");

        public static ServerMessage UnitParentRequired =>
            ServerMessage.Of("crm.server.pricing.unit-parent-required", "Temel olmayan birim için \"şu birimin katı\" seçilmelidir.");

        public static ServerMessage UnitParentOtherGroup =>
            ServerMessage.Of("crm.server.pricing.unit-parent-other-group", "Üst birim aynı gruptan olmalıdır.");

        public static ServerMessage UnitParentCycle =>
            ServerMessage.Of("crm.server.pricing.unit-parent-cycle", "Birim kendisinin ya da altındaki bir birimin katı olamaz.");

        public static ServerMessage UnitChainTooDeep =>
            ServerMessage.Of("crm.server.pricing.unit-chain-too-deep", "Birim zinciri en fazla 8 düzey olabilir.");

        public static ServerMessage UnitFactorRange =>
            ServerMessage.Of("crm.server.pricing.unit-factor-range", "Temel birime göre hesaplanan katsayı geçersiz: sıfırdan büyük, en çok 10 ondalıklı ve 1 trilyonu aşmayan bir değer olmalıdır.");

        public static ServerMessage UnitBaseFixed =>
            ServerMessage.Of("crm.server.pricing.unit-base-fixed", "Temel birimin miktarı 1'dir; üst birimi ve katsayısı değiştirilemez.");

        public static ServerMessage UnitBaseDelete =>
            ServerMessage.Of("crm.server.pricing.unit-base-delete", "Grubun temel birimi silinemez.");

        public static ServerMessage UnitHasChildren =>
            ServerMessage.Of("crm.server.pricing.unit-has-children", "Başka birimlerin katı olarak kullanılan birim silinemez.");

        public static ServerMessage UnitGroupNameTaken =>
            ServerMessage.Of("crm.server.pricing.unit-group-name-taken", "Bu grup adı zaten kullanılıyor.");

        public static ServerMessage UnitGroupHasUnits =>
            ServerMessage.Of("crm.server.pricing.unit-group-has-units", "Birimleri olan grup silinemez; pasifleştirin.");

        public static ServerMessage UnitGroupInUse =>
            ServerMessage.Of("crm.server.pricing.unit-group-in-use", "Ürünlerde kullanılan birimi olan grup silinemez; pasifleştirin.");

        public static ServerMessage DiscountListNameTaken =>
            ServerMessage.Of("crm.server.pricing.discount-list-name-taken", "Bu indirim listesi adı zaten kullanılıyor.");

        public static ServerMessage DiscountListNotFound =>
            ServerMessage.Of("crm.server.pricing.discount-list-not-found", "İndirim listesi bulunamadı.");

        public static ServerMessage DiscountListInactive =>
            ServerMessage.Of("crm.server.pricing.discount-list-inactive", "Pasif indirim listesi fiyat kalemine bağlanamaz.");

        public static ServerMessage DiscountListCurrency =>
            ServerMessage.Of("crm.server.pricing.discount-list-currency", "Tutar türündeki indirim listesinin para birimi fiyat listesininkiyle aynı olmalıdır.");

        public static ServerMessage ProductLinked =>
            ServerMessage.Of("crm.server.pricing.product-linked", "Paket bileşeni ya da ilişkili ürün bağı olan ürün silinemez; önce bağları kaldırın.");

        public static ServerMessage DiscountListInUse =>
            ServerMessage.Of("crm.server.pricing.discount-list-in-use", "Fiyat kalemlerine bağlı indirim listesi silinemez; pasifleştirin.");

        public static ServerMessage DiscountListLocked =>
            ServerMessage.Of("crm.server.pricing.discount-list-locked", "Aralığı olan ya da fiyat kalemine bağlı indirim listesinin türü ve para birimi değiştirilemez.");

        public static ServerMessage RelationshipSelf =>
            ServerMessage.Of("crm.server.pricing.relationship-self", "Ürün kendisiyle ilişkilendirilemez.");

        public static ServerMessage RelationshipExists =>
            ServerMessage.Of("crm.server.pricing.relationship-exists", "Bu ürün için aynı türde bu ilişki zaten tanımlı.");

        public static ServerMessage RelationshipReverse =>
            ServerMessage.Of("crm.server.pricing.relationship-reverse", "Aynı türde ters yönde çift yönlü bir ilişki zaten var.");

        public static ServerMessage FamilyNotFound =>
            ServerMessage.Of("crm.server.pricing.family-not-found", "Ürün ailesi bulunamadı.");

        public static ServerMessage FamilyPropertyNotFound =>
            ServerMessage.Of("crm.server.pricing.family-property-not-found", "Aile özelliği bulunamadı.");

        public static ServerMessage FamilyKeyConflict(string families) =>
            ServerMessage.Of("crm.server.pricing.family-key-conflict", "Bu özellik anahtarı şu ürün ailelerinde (üst ya da alt aile dahil) zaten var: {0}.", families);

        public static ServerMessage FamilyBoundConflictsWithOverrides(string families) =>
            ServerMessage.Of("crm.server.pricing.family-bound-conflicts-overrides", "Yeni sınır şu ürün ailelerindeki geçersiz kılma varsayılanlarıyla çakışıyor: {0}. Önce bu geçersiz kılmaları değiştirin ya da kaldırın.", families);

        public static ServerMessage FamilyMoveConflict(string keys) =>
            ServerMessage.Of("crm.server.pricing.family-move-conflict", "Ürün ailesi taşınamaz; özellik anahtarları yeni üst ailelerle çakışıyor: {0}.", keys);

        public static ServerMessage FamilyMoveOrphansOverrides(string properties) =>
            ServerMessage.Of("crm.server.pricing.family-move-orphans-overrides", "Ürün ailesi taşınamaz; şu özelliklerin geçersiz kılmaları yeni yerde karşılıksız kalır: {0}. Önce bu geçersiz kılmaları kaldırın.", properties);

        public static ServerMessage FamilyHasProperties =>
            ServerMessage.Of("crm.server.pricing.family-has-properties", "Özelliği ya da özellik geçersiz kılması olan ürün ailesi silinemez; önce özellikleri kaldırın.");

        public static ServerMessage FamilyChoiceDefaultOnCreate =>
            ServerMessage.Of("crm.server.pricing.family-choice-default-on-create", "Seçim özelliği oluşturulurken varsayılan değer verilemez; önce seçenekleri ekleyin.");

        public static ServerMessage FamilyOptionNotChoice =>
            ServerMessage.Of("crm.server.pricing.family-option-not-choice", "Seçenek yalnızca seçim türündeki özelliğe eklenir.");

        public static ServerMessage FamilyOptionInUse =>
            ServerMessage.Of("crm.server.pricing.family-option-in-use", "Özelliğin ya da bir geçersiz kılmanın varsayılan değeri olan seçenek silinemez ya da pasifleştirilemez; önce varsayılan değeri değiştirin.");

        public static ServerMessage FamilyOverrideNotDescendant =>
            ServerMessage.Of("crm.server.pricing.family-override-not-descendant", "Geçersiz kılma yalnızca özelliğin tanımlı olduğu ailenin alt ailelerinde yapılabilir.");

        public static ServerMessage FamilyOverrideExists =>
            ServerMessage.Of("crm.server.pricing.family-override-exists", "Bu aile için bu özellik zaten geçersiz kılınmış.");

        public static ServerMessage FamilyDefinitionUnknownType =>
            ServerMessage.Of("crm.server.pricing.family-definition-unknown-type", "Veri türü geçersiz.");

        public static ServerMessage FamilyDefinitionMinGreaterThanMax =>
            ServerMessage.Of("crm.server.pricing.family-definition-min-greater-than-max", "En küçük değer en büyük değerden büyük olamaz.");

        public static ServerMessage FamilyDefinitionMaxLengthNotAllowed =>
            ServerMessage.Of("crm.server.pricing.family-definition-max-length-not-allowed", "En çok uzunluk yalnızca metin özelliğinde verilir.");

        public static ServerMessage FamilyDefinitionMaxLengthRange =>
            ServerMessage.Of("crm.server.pricing.family-definition-max-length-range", "En çok uzunluk 1 ile 2000 arasında olmalıdır.");

        public static ServerMessage FamilyDefinitionRangeNotAllowed =>
            ServerMessage.Of("crm.server.pricing.family-definition-range-not-allowed", "En küçük ve en büyük değer yalnızca sayı özelliğinde verilir.");

        public static ServerMessage FamilyDefinitionIntegerBoundNotWhole =>
            ServerMessage.Of("crm.server.pricing.family-definition-integer-bound-not-whole", "Tam sayı özelliğinin sınırları tam sayı olmalıdır.");

        public static ServerMessage FamilyValueNotInOptions =>
            ServerMessage.Of("crm.server.pricing.family-value-not-in-options", "Değer etkin seçeneklerden biri olmalıdır.");

        public static ServerMessage FamilyValueTextLength =>
            ServerMessage.Of("crm.server.pricing.family-value-text-length", "Değer izin verilen en çok uzunluğu aşıyor.");

        public static ServerMessage FamilyValueNotInteger =>
            ServerMessage.Of("crm.server.pricing.family-value-not-integer", "Değer tam sayı olmalıdır.");

        public static ServerMessage FamilyValueNotDecimal =>
            ServerMessage.Of("crm.server.pricing.family-value-not-decimal", "Değer sayı olmalıdır.");

        public static ServerMessage FamilyValueTooManyDecimals =>
            ServerMessage.Of("crm.server.pricing.family-value-too-many-decimals", "Değer en çok 4 ondalık basamak içerebilir.");

        public static ServerMessage FamilyValueOutOfRange =>
            ServerMessage.Of("crm.server.pricing.family-value-out-of-range", "Değer izin verilen aralığın dışında.");

        public static ServerMessage FamilyValueNotYesNo =>
            ServerMessage.Of("crm.server.pricing.family-value-not-yes-no", "Değer 'true' ya da 'false' olmalıdır.");

        public static ServerMessage SaleEndBeforeStart => ServerMessage.Of("crm.server.pricing.sale-end-before-start", "Satış bitişi başlangıçtan önce olamaz.");

        public static ServerMessage QuantityPrecision =>
            ServerMessage.Of("crm.server.pricing.quantity-precision", "Miktar hassasiyeti 0 ile 4 arasında olmalıdır.");

        public static ServerMessage RecurringPeriodRequired =>
            ServerMessage.Of("crm.server.pricing.recurring-period-required", "Dönemsel ücret için dönem seçin.");

        public static ServerMessage ServiceDurationServiceOnly =>
            ServerMessage.Of("crm.server.pricing.service-duration-service-only", "Hizmet süresi yalnızca hizmet kartında girilir.");

        public static ServerMessage ProductCodeTaken =>
            ServerMessage.Of("crm.server.pricing.product-code-taken", "Bu ürün kodu bu kuruluşta zaten kullanılıyor.");

        public static ServerMessage StatusTransition(string from, string to) =>
            ServerMessage.Of("crm.server.pricing.status-transition", "'{0}' durumundan '{1}' durumuna geçilemez.", from, to);

        public static ServerMessage ProductDeleteDraftOnly =>
            ServerMessage.Of("crm.server.pricing.product-delete-draft-only",
                "Taslak dışındaki ürün silinmez; pasifleştirin ya da satıştan kaldırın.");

        public static ServerMessage ValidFromRequired => ServerMessage.Of("crm.server.pricing.valid-from-required", "Geçerlilik başlangıcı zorunludur.");

        public static ServerMessage TaxRateOverlap =>
            ServerMessage.Of("crm.server.pricing.tax-rate-overlap", "Bu vergi kodu için geçerlilik aralığı mevcut bir kayıtla çakışıyor.");

        public static ServerMessage TaxRateInUse =>
            ServerMessage.Of("crm.server.pricing.tax-rate-in-use",
                "Ürünlerde kullanılan vergi kodunun oranı silinemez; bitiş tarihi verin ya da pasifleştirin.");

        public static ServerMessage PriceListLocked =>
            ServerMessage.Of("crm.server.pricing.price-list-locked",
                "Yayımlanmış ya da arşivlenmiş fiyat listesi değiştirilemez; yeni liste açın.");

        public static ServerMessage CustomerListCompany =>
            ServerMessage.Of("crm.server.pricing.customer-list-company", "Müşteriye özel liste için firma seçin.");

        public static ServerMessage SegmentRequired =>
            ServerMessage.Of("crm.server.pricing.segment-required", "Müşteri grubu listesi için müşteri grubu seçin.");

        public static ServerMessage PublishNeedsLines => ServerMessage.Of("crm.server.pricing.publish-needs-lines", "Satırı olmayan fiyat listesi yayımlanamaz.");

        public static ServerMessage PublishedDelete =>
            ServerMessage.Of("crm.server.pricing.published-delete", "Yayımlanmış fiyat listesi silinemez; arşive alın.");

        public static ServerMessage ListHasLines =>
            ServerMessage.Of("crm.server.pricing.list-has-lines", "Satırları olan liste silinemez; önce satırları silin.");

        public static ServerMessage PriceListNotFound => ServerMessage.Of("crm.server.pricing.price-list-not-found", "Fiyat listesi bulunamadı.");

        public static ServerMessage ArchivedLinesLocked =>
            ServerMessage.Of("crm.server.pricing.archived-lines-locked", "Arşivlenmiş fiyat listesinin satırı değiştirilemez.");

        public static ServerMessage LineListFixed =>
            ServerMessage.Of("crm.server.pricing.line-list-fixed", "Satır başka fiyat listesine taşınamaz.");

        public static ServerMessage PublishedLastLine =>
            ServerMessage.Of("crm.server.pricing.published-last-line", "Yayımlanmış fiyat listesinin son satırı silinemez; listeyi arşive alın.");

        public static ServerMessage TierGap =>
            ServerMessage.Of("crm.server.pricing.tier-gap", "Kademeli fiyatlamada miktar bantları boşluksuz olmalıdır.");

        public static ServerMessage MaxAboveMin => ServerMessage.Of("crm.server.pricing.max-above-min", "Üst sınır, alt sınırdan büyük olmalıdır.");

        public static ServerMessage PackageSelf => ServerMessage.Of("crm.server.pricing.package-self", "Paket kendisini bileşen olarak içeremez.");

        public static ServerMessage ComponentExists =>
            ServerMessage.Of("crm.server.pricing.component-exists", "Bu bileşen pakette zaten var; miktarını güncelleyin.");

        public static ServerMessage AutoApplyNeedsGroup =>
            ServerMessage.Of("crm.server.pricing.auto-apply-needs-group", "Kendiliğinden uygulama yalnız müşteri grubu seçiliyken işaretlenebilir.");

        public static ServerMessage PercentOrAmount => ServerMessage.Of("crm.server.pricing.percent-or-amount", "Yüzde ya da tutardan tam birini girin.");

        public static ServerMessage PercentPositive => ServerMessage.Of("crm.server.pricing.percent-positive", "Yüzde sıfırdan büyük olmalıdır.");

        public static ServerMessage AmountPositive => ServerMessage.Of("crm.server.pricing.amount-positive", "Tutar sıfırdan büyük olmalıdır.");

        public static ServerMessage AmountCurrency => ServerMessage.Of("crm.server.pricing.amount-currency", "Tutar indirimi için para birimi seçin.");
    }

    /// <summary>Satış hedefi, tahmin ve satış analizi iletileri.</summary>
    public static class Planning
    {
        public static ServerMessage TargetPositive => ServerMessage.Of("crm.server.planning.target-positive", "Hedef sıfırdan büyük olmalıdır.");

        public static ServerMessage CountWhole => ServerMessage.Of("crm.server.planning.count-whole", "Adet hedefi tam sayı olmalıdır.");

        public static ServerMessage TargetOverlap =>
            ServerMessage.Of("crm.server.planning.target-overlap", "Bu kapsam, metrik ve para birimi için dönem mevcut bir hedefle çakışıyor.");

        public static ServerMessage PeriodRequired => ServerMessage.Of("crm.server.planning.period-required", "Dönem başı ve sonu zorunludur.");

        public static ServerMessage PeriodOrder => ServerMessage.Of("crm.server.planning.period-order", "Dönem sonu başından önce olamaz.");

        public static ServerMessage PeriodMaxDays(int days) =>
            ServerMessage.Of("crm.server.planning.period-max-days", "Hedef dönemi en fazla {0} gün olabilir.", days);

        public static ServerMessage UserTargetUser => ServerMessage.Of("crm.server.planning.user-target-user", "Kullanıcı hedefinde kullanıcı zorunludur.");

        public static ServerMessage TenantTargetNoUser => ServerMessage.Of("crm.server.planning.tenant-target-no-user", "Tenant hedefinde kullanıcı verilmez.");

        public static ServerMessage TeamTargetTeam => ServerMessage.Of("crm.server.planning.team-target-team", "Ekip hedefinde ekip zorunludur.");

        public static ServerMessage TeamTargetNoUser => ServerMessage.Of("crm.server.planning.team-target-no-user", "Ekip hedefinde kullanıcı verilmez.");

        public static ServerMessage TeamIdOnlyForTeam => ServerMessage.Of("crm.server.planning.team-id-only-for-team", "Ekip yalnızca ekip hedefinde verilir.");

        public static ServerMessage TeamTargetUnknownTeam => ServerMessage.Of("crm.server.planning.team-target-unknown-team", "Ekip bu firmada bulunamadı.");

        public static ServerMessage AmountCurrency => ServerMessage.Of("crm.server.planning.amount-currency", "Tutar hedefinde para birimi zorunludur.");

        public static ServerMessage CountNoCurrency => ServerMessage.Of("crm.server.planning.count-no-currency", "Adet hedefinde para birimi olmaz.");

        public static ServerMessage ForecastByWorkflow =>
            ServerMessage.Of("crm.server.planning.forecast-by-workflow", "Tahmin yalnızca tahmin ekranından (iş akışıyla) oluşturulur.");

        public static ServerMessage NoteDraftOnly => ServerMessage.Of("crm.server.planning.note-draft-only", "Not yalnızca taslak tahminde değiştirilir.");

        public static ServerMessage DeleteDraftOnly =>
            ServerMessage.Of("crm.server.planning.delete-draft-only", "Yalnızca taslak tahmin silinebilir; sunulan ve kilitli tahmin korunur.");

        public static ServerMessage ReasonRequired => ServerMessage.Of("crm.server.planning.reason-required", "Gerekçe zorunludur.");

        public static ServerMessage ReasonMaxLength(int max) =>
            ServerMessage.Of("crm.server.planning.reason-max-length", "Gerekçe en fazla {0} karakter olabilir.", max);

        public static ServerMessage UserForecastUser =>
            ServerMessage.Of("crm.server.planning.user-forecast-user",
                "Kullanıcı tahmininde kullanıcı zorunludur ve bu kuruluşun etkin üyesi olmalıdır.");

        public static ServerMessage TenantForecastNoUser =>
            ServerMessage.Of("crm.server.planning.tenant-forecast-no-user", "Tenant tahmininde kullanıcı verilmez.");

        public static ServerMessage ForecastExists =>
            ServerMessage.Of("crm.server.planning.forecast-exists",
                "Bu dönem, kapsam ve para birimi için tahmin zaten var; kilitliyse gerekçeyle yeniden açın.");

        public static ServerMessage RefreshDraftOnly => ServerMessage.Of("crm.server.planning.refresh-draft-only", "Yalnızca taslak tahmin yenilenir.");

        public static ServerMessage LineNotFound => ServerMessage.Of("crm.server.planning.line-not-found", "Tahmin satırı bulunamadı.");

        public static ServerMessage CategoryOneOf(string allowed) =>
            ServerMessage.Of("crm.server.planning.category-one-of", "Kategori şunlardan biri olmalıdır: {0}.", allowed);

        public static ServerMessage CategoryUnchanged => ServerMessage.Of("crm.server.planning.category-unchanged", "Kategori zaten bu değerde.");

        public static ServerMessage AmountNotAdjustable =>
            ServerMessage.Of("crm.server.planning.amount-not-adjustable",
                "Tutarı ya da kuru olmayan satırın tutarı düzeltilemez; önce fırsat tutarını/kuru tamamlayıp yenileyin.");

        public static ServerMessage AdjustmentFormat =>
            ServerMessage.Of("crm.server.planning.adjustment-format",
                "Düzeltme, en fazla iki ondalıklı bir sayı (delta) olmalıdır; boş bırakmak düzeltmeyi kaldırır.");

        public static ServerMessage AdjustedNegative =>
            ServerMessage.Of("crm.server.planning.adjusted-negative", "Düzeltme sonrası nihai tutar negatif olamaz.");

        public static ServerMessage ProbabilityFormat =>
            ServerMessage.Of("crm.server.planning.probability-format",
                "Olasılık 0-100 arası tam sayı olmalıdır; boş bırakmak düzeltmeyi kaldırır.");

        public static ServerMessage NoteMaxLength(int max) =>
            ServerMessage.Of("crm.server.planning.note-max-length", "Not en fazla {0} karakter olabilir.", max);

        public static ServerMessage ReopenLockedOnly => ServerMessage.Of("crm.server.planning.reopen-locked-only", "Yalnızca kilitli tahmin yeniden açılır.");

        public static ServerMessage OpenVersionExists =>
            ServerMessage.Of("crm.server.planning.open-version-exists",
                "Bu dönem için zaten açık bir sürüm var; önce onu kilitleyin ya da silin.");

        public static ServerMessage StatusTransition(string from, string to) =>
            ServerMessage.Of("crm.server.planning.status-transition", "Tahmin '{0}' durumundan '{1}' durumuna geçirilemez.", from, to);

        public static ServerMessage ForecastPermission(string permission) =>
            ServerMessage.Of("crm.server.planning.forecast-permission", "Tahmin için '{0}' izni gerekir.", permission);

        public static ServerMessage AnalysisPermission(string permission) =>
            ServerMessage.Of("crm.server.planning.analysis-permission", "Bu analiz için '{0}' izni gerekir.", permission);
    }

    /// <summary>Teklif paylaşımı ve müşteri belgesi.</summary>
    public static class Sharing
    {
        public static ServerMessage DraftNoDocument =>
            ServerMessage.Of("crm.server.sharing.draft-no-document", "Taslak teklif için müşteri belgesi üretilemez; önce müşteriye sunun.");

        public static ServerMessage DocumentRace =>
            ServerMessage.Of("crm.server.sharing.document-race", "Belge başka bir istekte üretildi; sayfayı yenileyin.");

        public static ServerMessage LinkRevoked =>
            ServerMessage.Of("crm.server.sharing.link-revoked", "Bağlantı zaten iptal edilmiş.");
    }

    /// <summary>Satış tahmini sürümleri.</summary>
    public static class Forecast
    {
        public static ServerMessage CompareNoPrevious =>
            ServerMessage.Of("crm.server.forecast.compare-no-previous", "Karşılaştırılacak önceki sürüm yok; bir sürüm seçin.");

        public static ServerMessage CompareMismatch =>
            ServerMessage.Of("crm.server.forecast.compare-mismatch", "Yalnızca aynı dönem, kapsam ve para birimindeki sürümler karşılaştırılır.");

        public static ServerMessage LinesNeedPermission =>
            ServerMessage.Of("crm.server.forecast.lines-need-permission", "Satırları görmek için fırsat ve tutar izni gerekir.");

        public static ServerMessage ScopeExceeds =>
            ServerMessage.Of("crm.server.forecast.scope-exceeds", "Bu tahminin kapsamı veri kapsamınızı aşıyor; anlık görüntü eksik kalacağından işlem yapılamaz.");
    }

    /// <summary>Uç noktalar.</summary>
    public static class Endpoint
    {
        public static ServerMessage BodyTooLarge =>
            ServerMessage.Of("crm.server.endpoint.body-too-large", "Gövde çok büyük.");

        public static ServerMessage JsonRequired =>
            ServerMessage.Of("crm.server.endpoint.json-required", "JSON gönderin.");

        public static ServerMessage InvalidBody =>
            ServerMessage.Of("crm.server.endpoint.invalid-body", "Geçersiz istek gövdesi.");

        public static ServerMessage FormNotFound =>
            ServerMessage.Of("crm.server.endpoint.form-not-found", "Form bulunamadı.");

        public static ServerMessage SubmissionRejected =>
            ServerMessage.Of("crm.server.endpoint.submission-rejected", "Gönderim kabul edilmedi.");

        public static ServerMessage LinkInvalid =>
            ServerMessage.Of("crm.server.endpoint.link-invalid", "Bağlantı geçersiz.");

        public static ServerMessage QuoteStateChanged =>
            ServerMessage.Of("crm.server.endpoint.quote-state-changed", "Teklif durumu değişti.");

        public static ServerMessage OneOf(string values) =>
            ServerMessage.Of("crm.server.endpoint.one-of", "Şunlardan biri olmalıdır: {0}.", values);

        public static ServerMessage ExportFormat =>
            ServerMessage.Of("crm.server.endpoint.export-format", "Biçim csv ya da xlsx olmalıdır.");

        public static ServerMessage TimelineTake(int max) =>
            ServerMessage.Of("crm.server.endpoint.timeline-take", "Satır sayısı 1 ile {0} arasında olmalıdır.", max);

        public static ServerMessage UnknownSource(string source) =>
            ServerMessage.Of("crm.server.endpoint.unknown-source", "Tanınmayan kaynak: {0}.", source);

        public static ServerMessage DecisionInvalid =>
            ServerMessage.Of("crm.server.endpoint.decision-invalid", "Karar 'accept' ya da 'reject' olmalıdır.");

        public static ServerMessage FormNotSubmitted =>
            ServerMessage.Of("crm.server.endpoint.form-not-submitted", "Form gönderilemedi.");
    }

    /// <summary>Takvim eşitleme (harici hesap bağlantısı).</summary>
    public static class CalendarSync
    {
        public static ServerMessage ViaService =>
            ServerMessage.Of("crm.server.calendar-sync.via-service", "Takvim bağlantısı yalnızca takvim eşitleme eylemleriyle kurulur ya da kesilir.");

        public static ServerMessage Disabled =>
            ServerMessage.Of("crm.server.calendar-sync.disabled", "Takvim eşitleme firma ayarlarından kapalı.");

        public static ServerMessage NotConfigured =>
            ServerMessage.Of("crm.server.calendar-sync.not-configured", "Takvim eşitleme bu kurulumda yapılandırılmamış.");

        public static ServerMessage NotMember =>
            ServerMessage.Of("crm.server.calendar-sync.not-member", "Takvim hesabını yalnızca firmanın etkin üyeleri bağlayabilir.");

        public static ServerMessage StateInvalid =>
            ServerMessage.Of("crm.server.calendar-sync.state-invalid", "Bağlanma isteği geçersiz ya da süresi dolmuş. Bağlanmayı yeniden başlatın.");

        public static ServerMessage StateUsed =>
            ServerMessage.Of("crm.server.calendar-sync.state-used", "Bu bağlanma isteği daha önce kullanılmış. Bağlanmayı yeniden başlatın.");

        public static ServerMessage AlreadyConnected =>
            ServerMessage.Of("crm.server.calendar-sync.already-connected", "Zaten bağlı bir takvim hesabınız var. Önce mevcut bağlantıyı kesin.");

        public static ServerMessage ProviderRejected =>
            ServerMessage.Of("crm.server.calendar-sync.provider-rejected", "Takvim sağlayıcısı bağlanma isteğini kabul etmedi. Yeniden deneyin.");

        public static ServerMessage ConsentIncomplete =>
            ServerMessage.Of("crm.server.calendar-sync.consent-incomplete", "Takvim izni eksik verildi. Yeniden bağlanıp istenen izinlerin tümünü onaylayın.");
    }

    /// <summary>Takvim aboneliği (ICS).</summary>
    public static class CalendarFeed
    {
        public static ServerMessage ViaService =>
            ServerMessage.Of("crm.server.calendar-feed.via-service", "Takvim aboneliği yalnızca takvim aboneliği eylemleriyle üretilir ya da iptal edilir.");

        public static ServerMessage Disabled =>
            ServerMessage.Of("crm.server.calendar-feed.disabled", "Takvim aboneliği firma ayarlarından kapatılmış.");

        public static ServerMessage Conflict =>
            ServerMessage.Of("crm.server.calendar-feed.conflict", "Takvim aboneliği aynı anda başka bir istekle değiştirildi; yeniden deneyin.");
    }

    /// <summary>E-posta eşitleme (BCC).</summary>
    public static class EmailBcc
    {
        public static ServerMessage ViaService =>
            ServerMessage.Of("crm.server.email-bcc.via-service", "BCC e-postaları yalnızca e-posta eşitleme akışıyla yazılır; genel kayıt uçlarından değiştirilemez.");

        public static ServerMessage Disabled =>
            ServerMessage.Of("crm.server.email-bcc.disabled", "BCC ile e-posta kaydı firma ayarlarından kapalı.");

        public static ServerMessage NoMailbox =>
            ServerMessage.Of("crm.server.email-bcc.no-mailbox", "BCC adresi için gelen posta kutusu tanımlı değil; firma ayarlarında BCC e-posta kutusunu girin.");

        public static ServerMessage NotMember =>
            ServerMessage.Of("crm.server.email-bcc.not-member", "BCC adresi yalnızca etkin üyelik için üretilir.");

        public static ServerMessage AddressExists =>
            ServerMessage.Of("crm.server.email-bcc.address-exists", "Zaten etkin bir BCC adresiniz var; yenileyin ya da iptal edin.");

        public static ServerMessage AddressNotFound =>
            ServerMessage.Of("crm.server.email-bcc.address-not-found", "Etkin bir BCC adresiniz yok.");

        public static ServerMessage AddressConflict =>
            ServerMessage.Of("crm.server.email-bcc.address-conflict", "BCC adresi aynı anda başka bir istekle değiştirildi; yeniden deneyin.");

        public static ServerMessage MessageNotFound =>
            ServerMessage.Of("crm.server.email-bcc.message-not-found", "Eşleşmeyen e-posta bulunamadı.");

        public static ServerMessage TargetRequired =>
            ServerMessage.Of("crm.server.email-bcc.target-required", "Atama için yalnızca bir firma ya da bir kişi seçin.");

        public static ServerMessage TargetNotFound =>
            ServerMessage.Of("crm.server.email-bcc.target-not-found", "Seçilen firma ya da kişi bulunamadı.");
    }

    /// <summary>Mükerrer algılama kuralları: tanım, koşul ve yayın kuralları (ADR-0013 eki).</summary>
    public static class DuplicateRules
    {
        public static ServerMessage NameTaken =>
            ServerMessage.Of("crm.server.duplicate-rule.name-taken", "Bu adla bu kayıt türü için bir mükerrer kuralı zaten kayıtlı.");

        public static ServerMessage RuleNotFound =>
            ServerMessage.Of("crm.server.duplicate-rule.not-found", "Mükerrer kuralı bulunamadı.");

        public static ServerMessage PublishedReadOnly =>
            ServerMessage.Of("crm.server.duplicate-rule.published-read-only", "Yayındaki kural değiştirilemez ya da silinemez; önce yayından kaldırın.");

        public static ServerMessage FieldNotAllowed =>
            ServerMessage.Of("crm.server.duplicate-rule.field-not-allowed", "Bu alan bu kayıt türünün mükerrer kuralında kullanılamaz.");

        public static ServerMessage SimilarNotAllowed =>
            ServerMessage.Of("crm.server.duplicate-rule.similar-not-allowed", "Benzer eşleşmesi yalnızca firma unvanında ve kişi ad/soyadında kullanılabilir.");

        public static ServerMessage ConditionCount(int max) =>
            ServerMessage.Of("crm.server.duplicate-rule.condition-count", "Kuralın 1 ile {0} arasında koşulu olmalıdır.", max);

        public static ServerMessage ContactExactOnly =>
            ServerMessage.Of("crm.server.duplicate-rule.contact-exact-only", "Firma ve kişi kurallarında e-posta ve telefon yalnızca tam eşleşme olarak kullanılabilir.");

        public static ServerMessage ContactSingle =>
            ServerMessage.Of("crm.server.duplicate-rule.contact-single", "Bir kuralda en çok bir e-posta ya da telefon koşulu olabilir.");

        public static ServerMessage StatusActionOnly =>
            ServerMessage.Of("crm.server.duplicate-rule.status-action-only", "Kuralın durumu yalnızca yayınlama ve yayından kaldırma işlemleriyle değişir.");

        public static ServerMessage PublishLimit(int max) =>
            ServerMessage.Of("crm.server.duplicate-rule.publish-limit", "Bir kayıt türünde en çok {0} yayında kural olabilir.", max);
    }

    /// <summary>Toplu mükerrer taraması (ADR-0013 eki): başlatma, sonuç ve "mükerrer değil" işaretleri.</summary>
    public static class DuplicateScans
    {
        public static ServerMessage InvalidType =>
            ServerMessage.Of("crm.server.duplicate-scan.invalid-type", "Geçersiz kayıt türü.");

        public static ServerMessage NoPublishedRule =>
            ServerMessage.Of("crm.server.duplicate-scan.no-published-rule", "Bu kayıt türü için yayında mükerrer kuralı yok; taramadan önce bir kural yayınlayın.");

        public static ServerMessage AlreadyRunning =>
            ServerMessage.Of("crm.server.duplicate-scan.already-running", "Bu kayıt türü için bir tarama zaten çalışıyor.");

        public static ServerMessage NotFound =>
            ServerMessage.Of("crm.server.duplicate-scan.not-found", "Tarama bulunamadı.");

        public static ServerMessage GroupNotFound =>
            ServerMessage.Of("crm.server.duplicate-scan.group-not-found", "Mükerrer grubu bulunamadı.");

        public static ServerMessage DismissalNotFound =>
            ServerMessage.Of("crm.server.duplicate-scan.dismissal-not-found", "Mükerrer değil işareti bulunamadı.");

        public static ServerMessage Failed =>
            ServerMessage.Of("crm.server.duplicate-scan.failed", "Tarama tamamlanamadı.");
    }

    /// <summary>Toplu silme: ölçüt doğrulaması, onay ve iş durumu iletileri.</summary>
    public static class BulkDeletes
    {
        public static ServerMessage InvalidType =>
            ServerMessage.Of("crm.server.bulk-delete.invalid-type", "Geçersiz kayıt türü; aktivite ya da müşteri adayı olmalıdır.");

        public static ServerMessage CriteriaEmpty =>
            ServerMessage.Of("crm.server.bulk-delete.criteria-empty", "Ölçüt boş olamaz; en az bir süzgeç ya da yaş verin.");

        public static ServerMessage CriteriaTooLong(int max) =>
            ServerMessage.Of("crm.server.bulk-delete.criteria-too-long", "Ölçüt en fazla {0} karakter olabilir.", max);

        public static ServerMessage TooManyFilters(int max) =>
            ServerMessage.Of("crm.server.bulk-delete.too-many-filters", "En çok {0} süzgeç kullanılabilir.", max);

        public static ServerMessage MalformedCriteria =>
            ServerMessage.Of("crm.server.bulk-delete.malformed-criteria", "Ölçüt 'anahtar=değer;' biçiminde olmalıdır.");

        public static ServerMessage UnknownFilter(string key) =>
            ServerMessage.Of("crm.server.bulk-delete.unknown-filter", "Bu kayıt türü için '{0}' süzgeci desteklenmiyor.", key);

        public static ServerMessage DuplicateFilter(string key) =>
            ServerMessage.Of("crm.server.bulk-delete.duplicate-filter", "'{0}' süzgeci birden fazla verilmiş.", key);

        public static ServerMessage InvalidFilterValue(string key) =>
            ServerMessage.Of("crm.server.bulk-delete.invalid-filter-value", "'{0}' süzgecinin değeri geçersiz.", key);

        public static ServerMessage InvalidAge(int max) =>
            ServerMessage.Of("crm.server.bulk-delete.invalid-age", "Yaş 1 ile {0} ay arasında olmalıdır.", max);

        public static ServerMessage AgeConflict(string key) =>
            ServerMessage.Of("crm.server.bulk-delete.age-conflict", "Yaş verildiğinde '{0}' süzgeci ayrıca kullanılamaz.", key);

        public static ServerMessage InvalidMaxPerRun(int min, int max) =>
            ServerMessage.Of("crm.server.bulk-delete.invalid-max-per-run", "Çalışma başına kayıt sınırı {0} ile {1} arasında olmalıdır.", min, max);

        public static ServerMessage HashMismatch =>
            ServerMessage.Of("crm.server.bulk-delete.hash-mismatch", "Ölçüt önizlemeden sonra değişti; önizlemeyi yenileyin.");

        public static ServerMessage CountMismatch(int count) =>
            ServerMessage.Of("crm.server.bulk-delete.count-mismatch", "Yazdığınız kayıt sayısı silinecek kayıt sayısıyla ({0}) eşleşmiyor.", count);

        public static ServerMessage NothingToDelete =>
            ServerMessage.Of("crm.server.bulk-delete.nothing-to-delete", "Ölçüte uyan silinebilir kayıt yok.");

        public static ServerMessage Failed =>
            ServerMessage.Of("crm.server.bulk-delete.failed", "Toplu silme tamamlanamadı.");

        public static ServerMessage TooManyRecords(int max) =>
            ServerMessage.Of("crm.server.bulk-delete.too-many-records", "Ölçüte uyan kayıt sayısı {0} sınırını aşıyor; ölçütü daraltın.", max);

        public static ServerMessage NotFound =>
            ServerMessage.Of("crm.server.bulk-delete.not-found", "Toplu silme işi bulunamadı.");

        public static ServerMessage AlreadyRunning =>
            ServerMessage.Of("crm.server.bulk-delete.already-running", "Bu firmada bir toplu silme zaten çalışıyor.");

        public static ServerMessage NotRunnable =>
            ServerMessage.Of("crm.server.bulk-delete.not-runnable", "Bu iş şu durumda çalıştırılamaz.");

        public static ServerMessage NotStoppable =>
            ServerMessage.Of("crm.server.bulk-delete.not-stoppable", "Bu iş şu durumda durdurulamaz.");

        public static ServerMessage RunningCannotDelete =>
            ServerMessage.Of("crm.server.bulk-delete.running-cannot-delete", "Çalışan iş silinemez; önce durdurun.");

        public static ServerMessage OwnerOnly =>
            ServerMessage.Of("crm.server.bulk-delete.owner-only", "İşi yalnızca sahibi çalıştırabilir.");

        public static ServerMessage InvalidMode =>
            ServerMessage.Of("crm.server.bulk-delete.invalid-mode", "Kip Now ya da Scheduled olmalıdır.");

        public static ServerMessage InvalidRecurrence =>
            ServerMessage.Of("crm.server.bulk-delete.invalid-recurrence", "Yineleme None, Daily, Weekly ya da Monthly olmalıdır.");

        public static ServerMessage RecurrenceNeedsSchedule =>
            ServerMessage.Of("crm.server.bulk-delete.recurrence-needs-schedule", "Yineleme yalnızca zamanlı işte kullanılabilir.");

        public static ServerMessage FirstRunRequired =>
            ServerMessage.Of("crm.server.bulk-delete.first-run-required", "Zamanlı işte ilk çalışma zamanı verilmelidir.");

        public static ServerMessage FirstRunNotAllowed =>
            ServerMessage.Of("crm.server.bulk-delete.first-run-not-allowed", "İlk çalışma zamanı yalnızca zamanlı işte verilir.");

        public static ServerMessage FirstRunTooSoon(int minutes) =>
            ServerMessage.Of("crm.server.bulk-delete.first-run-too-soon", "İlk çalışma en az {0} dakika sonra olmalıdır (iş durdurulabilsin).", minutes);

        public static ServerMessage FirstRunTooFar(int days) =>
            ServerMessage.Of("crm.server.bulk-delete.first-run-too-far", "İlk çalışma en çok {0} gün sonra olabilir.", days);

        public static ServerMessage CapMismatch(int cap) =>
            ServerMessage.Of("crm.server.bulk-delete.cap-mismatch", "Zamanlı ve yinelenen işte çalışma başına sınırı ({0}) yazarak onaylayın.", cap);
    }

    /// <summary>Müşteri adayı atama kuralları: tanım ve havuz kuralları.</summary>
    public static class AssignmentRule
    {
        public static ServerMessage NameTaken =>
            ServerMessage.Of("crm.server.assignment-rule.name-taken", "Bu adla bir atama kuralı zaten kayıtlı.");

        public static ServerMessage RuleNotFound =>
            ServerMessage.Of("crm.server.assignment-rule.not-found", "Atama kuralı bulunamadı.");

        public static ServerMessage UserNotMember =>
            ServerMessage.Of("crm.server.assignment-rule.user-not-member", "Kullanıcı bu firmanın etkin üyesi değil.");

        public static ServerMessage MemberExists =>
            ServerMessage.Of("crm.server.assignment-rule.member-exists", "Bu kullanıcı kuralın havuzunda zaten var.");

        public static ServerMessage MemberLimit(int max) =>
            ServerMessage.Of("crm.server.assignment-rule.member-limit", "Bir kuralın havuzunda en fazla {0} satır (kullanıcı ve ekip) olabilir.", max);

        public static ServerMessage TeamNotFound =>
            ServerMessage.Of("crm.server.assignment-rule.team-not-found", "Ekip bulunamadı ya da bu havuza eklenemez.");

        public static ServerMessage TeamExists =>
            ServerMessage.Of("crm.server.assignment-rule.team-exists", "Bu ekip kuralın havuzunda zaten var.");
    }

    /// <summary>Hızlı kampanya: çalıştırma doğrulamaları.</summary>
    public static class QuickCampaign
    {
        public static ServerMessage InvalidType =>
            ServerMessage.Of("crm.server.quick-campaign.invalid-type", "Aktivite türü call, task, meeting ya da email olmalıdır.");

        public static ServerMessage InvalidOwnerMode =>
            ServerMessage.Of("crm.server.quick-campaign.invalid-owner-mode", "Sorumlu kipi me, record-owner ya da user olmalıdır.");

        public static ServerMessage InvalidTargetType =>
            ServerMessage.Of("crm.server.quick-campaign.invalid-target-type", "Hedef türü firma, kişi ya da müşteri adayı olmalıdır.");

        public static ServerMessage NoTargets =>
            ServerMessage.Of("crm.server.quick-campaign.no-targets", "En az bir hedef seçilmelidir.");

        public static ServerMessage TooManyTargets(int max) =>
            ServerMessage.Of("crm.server.quick-campaign.too-many-targets", "Bir kampanyada en fazla {0} hedef olabilir.", max);

        public static ServerMessage OwnerRequired =>
            ServerMessage.Of("crm.server.quick-campaign.owner-required", "Belirli kullanıcı seçildiğinde sorumlu kullanıcı verilmelidir.");

        public static ServerMessage OwnerNotMember =>
            ServerMessage.Of("crm.server.quick-campaign.owner-not-member", "Kullanıcı bu firmanın etkin üyesi değil.");
    }

    /// <summary>Satış sıraları: tanım, adım ve bağlantı kuralları.</summary>
    public static class Sequence
    {
        public static ServerMessage TemplateOnlyEmail =>
            ServerMessage.Of("crm.server.sequence.template-only-email", "E-posta şablonu yalnızca e-posta adımında seçilebilir.");

        public static ServerMessage NoTemplateStep =>
            ServerMessage.Of("crm.server.sequence.no-template-step", "Sıradaki adım şablonlu bir e-posta adımı değil.");

        public static ServerMessage NoRecipient =>
            ServerMessage.Of("crm.server.sequence.no-recipient", "Kayıtta kullanılabilir bir e-posta adresi yok; adımı elle tamamlayabilirsiniz.");

        public static ServerMessage ConsentBlocked =>
            ServerMessage.Of("crm.server.sequence.consent-blocked", "Alıcının açık e-posta izni yok ya da adres engelli veya geçersiz. İzin kaydını İletişim tercihleri ekranından girin (yetkiniz yoksa yöneticinizden isteyin) ya da adımı atlayın.");

        public static ServerMessage UnsubscribeUnavailable =>
            ServerMessage.Of("crm.server.sequence.unsubscribe-unavailable", "Ret bağlantısı üretilemediği için e-posta gönderilemiyor; uygulamanın genel adresi ayarlanmalıdır.");

        public static ServerMessage BodyTooLong =>
            ServerMessage.Of("crm.server.sequence.body-too-long", "İleti, ret bağlantısıyla birlikte çok uzun; metni kısaltın.");

        public static ServerMessage VersionChanged =>
            ServerMessage.Of("crm.server.sequence.version-changed", "Sıra bağlantısı bu arada değişti; yenileyip tekrar deneyin.");

        public static ServerMessage NameTaken =>
            ServerMessage.Of("crm.server.sequence.name-taken", "Bu adla bir satış sırası zaten kayıtlı.");

        public static ServerMessage NeedsSteps =>
            ServerMessage.Of("crm.server.sequence.needs-steps", "Adımı olmayan sıra etkinleştirilemez.");

        public static ServerMessage InUse =>
            ServerMessage.Of("crm.server.sequence.in-use", "Kayıtlara bağlanmış sıra silinemez; devre dışı bırakın.");

        public static ServerMessage TargetTypeLocked =>
            ServerMessage.Of("crm.server.sequence.target-type-locked", "Kayıtlara bağlanmış sırada hedef tür değiştirilemez.");

        public static ServerMessage StepsLocked =>
            ServerMessage.Of("crm.server.sequence.steps-locked", "Etkin sıranın adımları kayıtlara bağlıyken değiştirilemez; sırayı kopyalayın.");

        public static ServerMessage StepLimit(int max) =>
            ServerMessage.Of("crm.server.sequence.step-limit", "Bir sırada en fazla {0} adım olabilir.", max);

        public static ServerMessage SequenceNotFound =>
            ServerMessage.Of("crm.server.sequence.not-found", "Satış sırası bulunamadı.");

        public static ServerMessage PositionTaken =>
            ServerMessage.Of("crm.server.sequence.position-taken", "Bu sırada başka bir adım var.");

        public static ServerMessage WaitDaysRange(int max) =>
            ServerMessage.Of("crm.server.sequence.wait-days-range", "Bekleme günü 0 ile {0} arasında olmalıdır.", max);

        public static ServerMessage OutcomeOnlyForCall =>
            ServerMessage.Of("crm.server.sequence.outcome-only-call", "Sonuç zorunluluğu yalnızca arama adımında olur.");

        public static ServerMessage SequenceNotActive =>
            ServerMessage.Of("crm.server.sequence.not-active", "Yalnızca etkin sıra bir kayda bağlanabilir.");

        public static ServerMessage TargetMismatch =>
            ServerMessage.Of("crm.server.sequence.target-mismatch", "Sıranın hedef türü bu kayıtla uyuşmuyor.");

        public static ServerMessage TargetRequired =>
            ServerMessage.Of("crm.server.sequence.target-required", "Müşteri adayı ya da fırsattan tam biri verilmelidir.");

        public static ServerMessage TargetNotFound =>
            ServerMessage.Of("crm.server.sequence.target-not-found", "Bağlanacak kayıt bulunamadı.");

        public static ServerMessage TargetHasNoOwner =>
            ServerMessage.Of("crm.server.sequence.target-no-owner", "Sorumlusu olmayan kayda sıra bağlanamaz; önce sorumlu atayın.");

        public static ServerMessage TargetClosed =>
            ServerMessage.Of("crm.server.sequence.target-closed", "Kapanmış kayda sıra bağlanamaz.");

        public static ServerMessage AlreadyEnrolled =>
            ServerMessage.Of("crm.server.sequence.already-enrolled", "Bu kayıt zaten etkin bir satış sırasına bağlı.");

        public static ServerMessage EnrollmentLocked =>
            ServerMessage.Of("crm.server.sequence.enrollment-locked", "Bağlantı yalnızca çıkarılabilir; değiştirilemez.");

        public static ServerMessage NotActive =>
            ServerMessage.Of("crm.server.sequence.enrollment-not-active", "Bağlantı etkin değil.");

        public static ServerMessage OutcomeRequired =>
            ServerMessage.Of("crm.server.sequence.outcome-required", "Bu adımı tamamlarken arama sonucunu girmelisiniz.");

        public static ServerMessage SnoozeRange(int max) =>
            ServerMessage.Of("crm.server.sequence.snooze-range", "Erteleme 1 ile {0} gün arasında olmalıdır.", max);

        public static ServerMessage StepMissing =>
            ServerMessage.Of("crm.server.sequence.step-missing", "Sıranın bu adımı bulunamadı.");
    }
}
