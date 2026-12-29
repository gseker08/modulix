using Modulix.Core.Contracts.Localization;

namespace Modulix.Core.Hosting;

/// <summary>
/// Host uç noktalarının sunucu iletileri (ADR-0034 §6, aşama 4 dilim 28a): kayıt boru hattının dışında kalan "bulunamadı", doğrulama ve
/// kimlik iletileri. Anahtarlar <c>host.server.*</c>; Türkçe metin <c>tr.json</c>'daki kalıpla aynıdır (birim testle denetlenir) ve
/// HTTP sınırında <see cref="LocalizedProblems"/> ile isteğin diline çevrilir. Ortak iletiler (<see cref="ServerMessages"/>) burada yinelenmez.
/// </summary>
public static class HostMessages
{
    /// <summary>Kullanıcı, rol, ekip ve departman uçları.</summary>
    public static class User
    {
        public static ServerMessage NotFound => ServerMessage.Of("host.server.user.not-found", "Kullanıcı bulunamadı.");

        public static ServerMessage BodyUnreadable => ServerMessage.Of("host.server.user.body-unreadable", "İstek gövdesi okunamadı.");

        public static ServerMessage FixFields => ServerMessage.Of("host.server.user.fix-fields", "Lütfen işaretli alanları düzeltin.");

        public static ServerMessage UnitNotFound => ServerMessage.Of("host.server.user.unit-not-found", "Departman bulunamadı.");

        public static ServerMessage TeamNotFound => ServerMessage.Of("host.server.user.team-not-found", "Ekip bulunamadı.");

        public static ServerMessage RoleNotFound => ServerMessage.Of("host.server.user.role-not-found", "Rol bulunamadı.");

        public static ServerMessage MembershipNotFound => ServerMessage.Of("host.server.user.membership-not-found", "Üyelik bulunamadı.");

        public static ServerMessage ExportLimit(int limit) =>
            ServerMessage.Of("host.server.user.export-limit", "Dışa aktarma en çok {0} kayıt içerebilir; süzgeci daraltın.", limit);

        public static ServerMessage ManagerNotFound => ServerMessage.Of("host.server.user.manager-not-found", "Yönetici bulunamadı.");

        public static ServerMessage ManagerSelf => ServerMessage.Of("host.server.user.manager-self", "Kullanıcı kendi yöneticisi olamaz.");

        public static ServerMessage ManagerCycle => ServerMessage.Of("host.server.user.manager-cycle", "Bu seçim yönetici zincirinde döngü oluşturur.");

        public static ServerMessage ManagerInactive => ServerMessage.Of("host.server.user.manager-inactive", "Yönetici etkin bir kullanıcı olmalıdır.");

        public static ServerMessage ManagerElevation =>
            ServerMessage.Of("host.server.user.manager-elevation", "Kendinizi ya da altınızdaki zinciri başkasının kayıtlarını okumak için yönetici yapamazsınız.");

        public static ServerMessage ManagerConflict =>
            ServerMessage.Of("host.server.user.manager-conflict", "Yönetici ataması başka bir değişiklikle çakıştı; yeniden deneyin.");

        public static ServerMessage ManagerSubjectInactive =>
            ServerMessage.Of("host.server.user.manager-subject-inactive", "Yalnızca etkin bir kullanıcıya yönetici atanabilir.");
    }

    /// <summary>Pozisyon uçları (ADR-0071).</summary>
    public static class Position
    {
        public static ServerMessage NotFound => ServerMessage.Of("host.server.position.not-found", "Pozisyon bulunamadı.");

        public static ServerMessage ParentNotFound => ServerMessage.Of("host.server.position.parent-not-found", "Üst pozisyon bulunamadı.");

        public static ServerMessage SelfParent => ServerMessage.Of("host.server.position.self-parent", "Pozisyon kendi üstü olamaz.");

        public static ServerMessage Cycle => ServerMessage.Of("host.server.position.cycle", "Bu seçim pozisyon ağacında döngü oluşturur.");

        public static ServerMessage InvalidName => ServerMessage.Of("host.server.position.invalid-name", "Pozisyon adı boş olamaz ve en çok 200 karakter olabilir.");

        public static ServerMessage Limit => ServerMessage.Of("host.server.position.limit", "Bir firmada en çok 2000 pozisyon olabilir.");

        public static ServerMessage NameConflict => ServerMessage.Of("host.server.position.name-conflict", "Bu üst pozisyonun altında aynı adlı bir pozisyon var.");

        public static ServerMessage VersionConflict => ServerMessage.Of("host.server.position.version-conflict", "Pozisyon başka biri tarafından değiştirildi; sayfayı yenileyip yeniden deneyin.");

        public static ServerMessage NonEmpty => ServerMessage.Of("host.server.position.non-empty", "Alt pozisyonu ya da üyesi olan pozisyon silinemez.");

        public static ServerMessage Conflict => ServerMessage.Of("host.server.position.conflict", "Pozisyon değişikliği başka bir değişiklikle çakıştı; yeniden deneyin.");

        public static ServerMessage Elevation => ServerMessage.Of("host.server.position.elevation", "Kendinizi ya da altınızdaki zinciri başkasının kayıtlarını okumak için bir pozisyonun altına koyamazsınız.");

        public static ServerMessage SubjectInactive => ServerMessage.Of("host.server.position.subject-inactive", "Yalnızca etkin bir kullanıcıya pozisyon atanabilir.");

        public static ServerMessage SupportMembership => ServerMessage.Of("host.server.position.support-membership", "Destek erişimi üyeliğine pozisyon atanamaz.");

        public static ServerMessage PositionInactive => ServerMessage.Of("host.server.position.position-inactive", "Kapalı pozisyona yeni atama yapılamaz.");
    }

    /// <summary>Şirket ve şube uçları.</summary>
    public static class Organization
    {
        public static ServerMessage CompanyNotFound => ServerMessage.Of("host.server.organization.company-not-found", "Şirket bulunamadı.");

        public static ServerMessage BranchNotFound => ServerMessage.Of("host.server.organization.branch-not-found", "Şube bulunamadı.");

        public static ServerMessage TenantCompanyNotFound => ServerMessage.Of("host.server.organization.tenant-not-found", "Firma bulunamadı.");
    }

    /// <summary>Tenant uçları.</summary>
    public static class Tenancy
    {
        public static ServerMessage EntityKeyRequired =>
            ServerMessage.Of("host.server.tenancy.entity-key-required", "Atanabilir üyeler için kayıt türü anahtarı gerekir.");
    }

    /// <summary>Otomasyon uçları.</summary>
    public static class Automation
    {
        public static ServerMessage TemplateNotFound => ServerMessage.Of("host.server.automation.template-not-found", "Şablon bulunamadı.");

        public static ServerMessage RuleNotFound => ServerMessage.Of("host.server.automation.rule-not-found", "Kural bulunamadı.");

        public static ServerMessage RunNotFound => ServerMessage.Of("host.server.automation.run-not-found", "Çalışma bulunamadı.");

        public static ServerMessage SortKeys(string keys) =>
            ServerMessage.Of("host.server.automation.sort-keys", "Sıralama anahtarı şunlardan biri olmalı: {0} (başına - azalan).", keys);

        public static ServerMessage RuleStatus =>
            ServerMessage.Of("host.server.automation.rule-status", "Durum Draft, Active ya da Inactive olmalı.");

        public static ServerMessage RunStatus =>
            ServerMessage.Of("host.server.automation.run-status", "Durum Pending, Running, Succeeded, Failed, Cancelled ya da NotMatched olmalı.");

        public static ServerMessage FixRule => ServerMessage.Of("host.server.automation.fix-rule", "Lütfen kural bilgilerini düzeltin.");
    }

    /// <summary>Rapor ve pano uçları.</summary>
    public static class Reports
    {
        public static ServerMessage ReportNotFound => ServerMessage.Of("host.server.reports.report-not-found", "Rapor bulunamadı.");

        public static ServerMessage ScheduleNotFound => ServerMessage.Of("host.server.reports.schedule-not-found", "Zamanlama bulunamadı.");

        public static ServerMessage FileNotFound => ServerMessage.Of("host.server.reports.file-not-found", "Dosya bulunamadı.");

        public static ServerMessage DashboardNotFound => ServerMessage.Of("host.server.reports.dashboard-not-found", "Pano bulunamadı.");

        public static ServerMessage ScopeInvalid =>
            ServerMessage.Of("host.server.reports.scope-invalid", "Kapsam all, mine, shared ya da favorites olmalı.");

        public static ServerMessage SortInvalid =>
            ServerMessage.Of("host.server.reports.sort-invalid", "Sıralama name, name_desc, updated ya da updated_desc olmalı.");

        public static ServerMessage VisibilityInvalid =>
            ServerMessage.Of("host.server.reports.visibility-invalid", "Paylaşım private, users ya da tenant olmalı.");

        public static ServerMessage GroupsInvalid =>
            ServerMessage.Of("host.server.reports.groups-invalid", "Paylaşım grubu rol, ekip ya da iş birimi olmalı.");

        public static ServerMessage SpecRequired => ServerMessage.Of("host.server.reports.spec-required", "Rapor tanımı gerekli.");

        public static ServerMessage FormatInvalid => ServerMessage.Of("host.server.reports.format-invalid", "Biçim csv ya da xlsx olmalıdır.");

        public static ServerMessage SpecUnreadable =>
            ServerMessage.Of("host.server.reports.spec-unreadable", "Rapor tanımı okunamadı: bilinmeyen işleç, toplama ya da değer.");

        public static ServerMessage FixSpec => ServerMessage.Of("host.server.reports.fix-spec", "Lütfen rapor tanımını düzeltin.");
    }

    /// <summary>Onay uçları.</summary>
    public static class Approvals
    {
        public static ServerMessage ViewInvalid => ServerMessage.Of("host.server.approvals.view-invalid", "Görünüm Waiting, Mine ya da All olmalı.");

        public static ServerMessage StatusInvalid =>
            ServerMessage.Of("host.server.approvals.status-invalid", "Durum Pending, Approved, Rejected ya da Withdrawn olmalı.");
    }

    /// <summary>Bildirim uçları.</summary>
    public static class Notifications
    {
        public static ServerMessage NotFound => ServerMessage.Of("host.server.notifications.not-found", "Bildirim bulunamadı.");
    }

    /// <summary>Özelleştirme uçları.</summary>
    public static class Customization
    {
        public static ServerMessage ChoiceListNotFound => ServerMessage.Of("host.server.customization.choice-list-not-found", "Liste bulunamadı.");

        public static ServerMessage SubProfileTemplateNotFound =>
            ServerMessage.Of("host.server.customization.sub-profile-template-not-found", "Hazır alt profil bulunamadı.");

        public static ServerMessage SubProfileNotFound =>
            ServerMessage.Of("host.server.customization.sub-profile-not-found", "Alt profil ya da seçenek bulunamadı.");

        public static ServerMessage SectorProfileNotFound =>
            ServerMessage.Of("host.server.customization.sector-profile-not-found", "Sektör profili bulunamadı.");

        public static ServerMessage FieldNotFound => ServerMessage.Of("host.server.customization.field-not-found", "Alan bulunamadı.");
    }

    /// <summary>Kimlik doğrulama uçları.</summary>
    public static class Auth
    {
        public static ServerMessage CredentialsRequired => ServerMessage.Of("host.server.auth.credentials-required", "E-posta ve şifre zorunludur.");

        public static ServerMessage SessionExpired =>
            ServerMessage.Of("host.server.auth.session-expired", "Girişin süresi doldu. E-posta ve şifrenizle yeniden giriş yapın.");

        public static ServerMessage CodeInvalid =>
            ServerMessage.Of("host.server.auth.code-invalid", "Kod doğru değil. Uygulamadaki güncel kodu veya bir kurtarma kodunu girin.");

        public static ServerMessage TenantDenied => ServerMessage.Of("host.server.auth.tenant-denied", "Bu tenant'a erişiminiz yok.");

        public static ServerMessage TooManyRequests =>
            ServerMessage.Of("host.server.auth.too-many-requests", "Çok sayıda istek yapıldı. Bir süre sonra tekrar deneyin.");

        public static ServerMessage InvitationInvalid =>
            ServerMessage.Of("host.server.auth.invitation-invalid", "Davet bağlantısı geçersiz veya süresi dolmuş. Kuruluşunuzun yöneticisinden yeni davet isteyin.");

        public static ServerMessage ResetLinkInvalid =>
            ServerMessage.Of("host.server.auth.reset-link-invalid", "Şifre sıfırlama bağlantısı geçersiz, kullanılmış veya süresi dolmuş. Giriş sayfasındaki \"Şifremi unuttum\" ile yeni bağlantı isteyin.");

        public static ServerMessage EmailUnavailable =>
            ServerMessage.Of("host.server.auth.email-unavailable", "Bu e-posta adresi kullanılamıyor. Hesabınızın e-postası değişmedi.");

        public static ServerMessage ConfirmLinkInvalid =>
            ServerMessage.Of("host.server.auth.confirm-link-invalid", "Onay bağlantısı geçersiz, kullanılmış veya süresi dolmuş. Hesabım sayfasından yeniden isteyin.");

        public static ServerMessage WeakPassword => ServerMessage.Of("host.server.auth.weak-password", "Şifre kurallara uymuyor.");

        public static ServerMessage PasswordTooShort(int length) =>
            ServerMessage.Of("host.server.auth.password.too-short", "Şifre en az {0} karakter olmalı.", length);

        public static ServerMessage PasswordRequiresNonAlphanumeric =>
            ServerMessage.Of("host.server.auth.password.requires-symbol", "Şifrede en az bir sembol (ör. . ! @) olmalı.");

        public static ServerMessage PasswordRequiresDigit =>
            ServerMessage.Of("host.server.auth.password.requires-digit", "Şifrede en az bir rakam olmalı.");

        public static ServerMessage PasswordRequiresLower =>
            ServerMessage.Of("host.server.auth.password.requires-lower", "Şifrede en az bir küçük harf olmalı.");

        public static ServerMessage PasswordRequiresUpper =>
            ServerMessage.Of("host.server.auth.password.requires-upper", "Şifrede en az bir büyük harf olmalı.");

        public static ServerMessage PasswordRequiresUniqueChars(int uniqueChars) =>
            ServerMessage.Of("host.server.auth.password.requires-unique-chars", "Şifrede en az {0} farklı karakter olmalı.", uniqueChars);

        public static ServerMessage UserAlreadyHasPassword =>
            ServerMessage.Of("host.server.auth.password.already-set", "Bu hesabın şifresi zaten belirlenmiş.");

        public static ServerMessage LockedTitle => ServerMessage.Of("host.server.auth.locked.title", "Hesap geçici olarak kilitlendi.");

        public static ServerMessage LockedDetail =>
            ServerMessage.Of("host.server.auth.locked.detail", "Çok sayıda hatalı deneme yapıldı. 15 dakika sonra tekrar deneyin.");

        public static ServerMessage InvalidCredentials => ServerMessage.Of("host.server.auth.invalid-credentials", "E-posta veya şifre hatalı.");
    }

    /// <summary>Sistem duyurusu uçları (ADR-0073).</summary>
    public static class SystemAnnouncements
    {
        public static ServerMessage NotFound => ServerMessage.Of("host.server.system-announcement.not-found", "Sistem duyurusu bulunamadı.");

        public static ServerMessage VersionConflict =>
            ServerMessage.Of("host.server.system-announcement.version-conflict", "Duyuru başka biri tarafından değiştirildi; sayfayı yenileyip yeniden deneyin.");

        public static ServerMessage NotDraft =>
            ServerMessage.Of("host.server.system-announcement.not-draft", "Bu işlem yalnızca taslak duyuruda yapılabilir.");

        public static ServerMessage NotPublished =>
            ServerMessage.Of("host.server.system-announcement.not-published", "Yalnızca yayındaki duyuru geri çekilebilir.");

        public static ServerMessage Withdrawn => ServerMessage.Of("host.server.system-announcement.withdrawn", "Geri çekilen duyuru düzenlenemez.");

        public static ServerMessage NotDismissible => ServerMessage.Of("host.server.system-announcement.not-dismissible", "Bu duyuru kapatılamaz.");

        public static ServerMessage TitleRequired => ServerMessage.Of("host.server.system-announcement.title-required", "Başlık zorunludur.");

        public static ServerMessage TitleTooLong => ServerMessage.Of("host.server.system-announcement.title-too-long", "Başlık en çok 200 karakter olabilir.");

        public static ServerMessage TitleInvalid => ServerMessage.Of("host.server.system-announcement.title-invalid", "Başlık satır sonu gibi denetim karakteri içeremez.");

        public static ServerMessage BodyRequired => ServerMessage.Of("host.server.system-announcement.body-required", "Duyuru metni zorunludur.");

        public static ServerMessage BodyTooLong => ServerMessage.Of("host.server.system-announcement.body-too-long", "Duyuru metni en çok 4000 karakter olabilir.");

        public static ServerMessage KindInvalid => ServerMessage.Of("host.server.system-announcement.kind-invalid", "Geçerli bir duyuru türü seçin.");

        public static ServerMessage TargetKindInvalid => ServerMessage.Of("host.server.system-announcement.target-kind-invalid", "Geçerli bir hedef seçin.");

        public static ServerMessage AudienceInvalid => ServerMessage.Of("host.server.system-announcement.audience-invalid", "Bandı kimin göreceğini seçin.");

        public static ServerMessage ModuleRequired => ServerMessage.Of("host.server.system-announcement.module-required", "Hedef modülü seçin.");

        public static ServerMessage ModuleUnknown => ServerMessage.Of("host.server.system-announcement.module-unknown", "Bu modül hedef olarak seçilemez.");

        public static ServerMessage TargetsRequired => ServerMessage.Of("host.server.system-announcement.targets-required", "En az bir firma seçin.");

        public static ServerMessage TargetsUnknown => ServerMessage.Of("host.server.system-announcement.targets-unknown", "Seçilen firmalardan bazıları bulunamadı.");

        public static ServerMessage EndsBeforeStart => ServerMessage.Of("host.server.system-announcement.ends-before-start", "Bitiş, başlangıçtan sonra olmalıdır.");

        public static ServerMessage EndsInPast => ServerMessage.Of("host.server.system-announcement.ends-in-past", "Bitişi geçmiş duyuru yayınlanamaz.");

        public static ServerMessage Locked => ServerMessage.Of("host.server.system-announcement.locked", "Yayınlanan duyuruda bu alan değiştirilemez.");

        public static ServerMessage VersionRequired => ServerMessage.Of("host.server.system-announcement.version-required", "Sürüm bilgisi zorunludur.");
    }

    /// <summary>Platform uçları.</summary>
    public static class Platform
    {
        public static ServerMessage TwoFactorTitle =>
            ServerMessage.Of("host.server.platform.two-factor.title", "Platform işlemleri için iki adımlı doğrulama zorunludur.");

        public static ServerMessage TwoFactorDetail =>
            ServerMessage.Of("host.server.platform.two-factor.detail", "Hesabım sayfasından iki adımlı doğrulamayı açın.");

        public static ServerMessage AdminOnly => ServerMessage.Of("host.server.platform.admin-only", "Bu alan platform yöneticilerine açıktır.");

        public static ServerMessage RoleRequired(string roles) =>
            ServerMessage.Of("host.server.platform.role-required", "Bu işlem için şu platform rollerinden biri gerekir: {0}.", roles);

        public static ServerMessage AccountNotFound => ServerMessage.Of("host.server.platform.account-not-found", "Bu e-postayla kayıtlı hesap yok.");

        public static ServerMessage BodyInvalid => ServerMessage.Of("host.server.platform.body-invalid", "İstek gövdesi geçersiz.");

        public static ServerMessage SelectDelivery => ServerMessage.Of("host.server.platform.select-delivery", "Teslim seçin veya süzgeç verin.");
    }

    /// <summary>İçe aktarma uçları.</summary>
    public static class Imports
    {
        public static ServerMessage UnsupportedFile =>
            ServerMessage.Of("host.server.imports.unsupported-file", "Yalnızca .xlsx (Excel çalışma kitabı) ve .csv dosyası yüklenebilir; eski .xls dosyasını Excel'de .xlsx olarak kaydedin.");

        public static ServerMessage AlreadyRunning =>
            ServerMessage.Of("host.server.imports.already-running", "Bu firmada başka bir içe aktarma sürüyor; bitince yeniden deneyin.");

        public static ServerMessage NotFound => ServerMessage.Of("host.server.imports.not-found", "İçe aktarma bulunamadı.");

        public static ServerMessage ReportExpired =>
            ServerMessage.Of("host.server.imports.report-expired", "Hata raporunun süresi doldu; dosyayı yeniden yükleyerek yeni rapor alın.");

        public static ServerMessage EntityNotImportable =>
            ServerMessage.Of("host.server.imports.entity-not-importable", "Bu kayıt türü içe aktarılamıyor.");

        public static ServerMessage StatusInvalid => ServerMessage.Of("host.server.imports.status-invalid", "Durum geçersiz.");

        public static ServerMessage ModeInvalid => ServerMessage.Of("host.server.imports.mode-invalid", "Mod DryRun ya da Apply olmalı.");

        public static ServerMessage SeverityInvalid => ServerMessage.Of("host.server.imports.severity-invalid", "Önem Error ya da Warning olmalı.");

        public static ServerMessage CodeInvalid => ServerMessage.Of("host.server.imports.code-invalid", "Hata kodu geçersiz.");

        public static ServerMessage FileTooLarge(long megabytes) =>
            ServerMessage.Of("host.server.imports.file-too-large", "Dosya en fazla {0} MB olabilir.", megabytes);

        public static ServerMessage DuplicateRule(string rule) =>
            ServerMessage.Of("host.server.imports.duplicate-rule", "Mükerrer kural: {0}; yine de alınır.", rule);

        public static ServerMessage DuplicateRuleWithRecord(string rule, string record) =>
            ServerMessage.Of("host.server.imports.duplicate-rule-record", "Mükerrer kural: {0} (eşleşen kayıt: {1}); yine de alınır.", rule, record);

        public static ServerMessage DryRunNotWritten =>
            ServerMessage.Of("host.server.imports.dry-run-not-written", "Kuru çalışma: yazılmadı.");

        public static ServerMessage Interrupted =>
            ServerMessage.Of("host.server.imports.interrupted", "Uygulama yeniden başladığı için yarıda kaldı; alınan satırları kontrol edip kalanları yükleyin.");

        public static ServerMessage FileRepeated(string appliedAt) =>
            ServerMessage.Of("host.server.imports.file-repeated", "Bu dosyanın aynısı {0} (UTC) tarihinde bu kayıt türüne uygulandı; yeniden uygulamak mükerrer kayıt üretebilir.", appliedAt);

        public static ServerMessage UnknownColumnIgnored(string header) =>
            ServerMessage.Of("host.server.imports.unknown-column-ignored", "Tanınmayan sütun yok sayıldı: {0}.", header);

        public static ServerMessage RehearsalRequired =>
            ServerMessage.Of("host.server.imports.rehearsal-required", "Bu kayıt türü \"hepsi ya da hiç\" ile içe aktarılıyor: önce aynı dosyayla hatasız bir kuru çalışma yapın (son 24 saat içinde).");

        public static ServerMessage AllOrNothingFailed(int rowNo) =>
            ServerMessage.Of("host.server.imports.all-or-nothing-failed", "Hepsi ya da hiç: {0}. satır alınamadığı için hiçbir kayıt yazılmadı; satırı düzeltip kuru çalışmayı yineleyin.", rowNo);

        public static ServerMessage AllOrNothingDone(int created) =>
            ServerMessage.Of("host.server.imports.all-or-nothing-done", "Hepsi ya da hiç: {0} kayıt tek işlemde oluşturuldu.", created);

        public static ServerMessage Stopped =>
            ServerMessage.Of("host.server.imports.stopped", "Uygulama kapanırken durdu. Alınan satırlar kaldı; dosyanın kalanını ayrı yükleyin.");

        public static ServerMessage RowUnexpected =>
            ServerMessage.Of("host.server.imports.row-unexpected", "Satır işlenirken beklenmedik bir hata oluştu.");

        public static ServerMessage RunUnexpected =>
            ServerMessage.Of("host.server.imports.run-unexpected", "Beklenmedik bir hata nedeniyle tamamlanamadı; alınan satırları kontrol edin.");

        public static ServerMessage EmptyFile =>
            ServerMessage.Of("host.server.imports.empty-file", "Dosya boş.");

        public static ServerMessage TooManyColumns(int max) =>
            ServerMessage.Of("host.server.imports.too-many-columns", "Dosyada en çok {0} sütun olabilir.", max);

        public static ServerMessage NoKnownColumns =>
            ServerMessage.Of("host.server.imports.no-known-columns", "Dosyada tanınan sütun yok; şablonu indirip başlıkları karşılaştırın.");

        public static ServerMessage NoRows =>
            ServerMessage.Of("host.server.imports.no-rows", "Dosyada başlık dışında satır yok.");

        public static ServerMessage TooManyRows(string max) =>
            ServerMessage.Of("host.server.imports.too-many-rows", "Bir dosyada en çok {0} satır olabilir; dosyayı bölüp yükleyin.", max);

        public static ServerMessage DryRunSummary(int accepted, int failed) =>
            ServerMessage.Of("host.server.imports.dry-run-summary", "Kuru çalışma: {0} satır alınabilir, {1} satır hatalı. Hiçbir kayıt yazılmadı.", accepted, failed);

        public static ServerMessage ApplySummary(int created, int failed) =>
            ServerMessage.Of("host.server.imports.apply-summary", "{0} kayıt oluşturuldu, {1} satır alınmadı.", created, failed);

        public static ServerMessage RepeatedInFile(string label) =>
            ServerMessage.Of("host.server.imports.repeated-in-file", "Aynı {0} dosyada daha önce geçti.", label);

        public static ServerMessage RepeatedInFileRows(string label) =>
            ServerMessage.Of("host.server.imports.repeated-in-file-rows", "Aynı {0} dosyada birden çok satırda var.", label);

        public static ServerMessage ExistingRecord(string label) =>
            ServerMessage.Of("host.server.imports.existing-record", "Aynı {0} ile kayıt var; yine de alınır.", label);

        public static ServerMessage AmbiguousReference(string label) =>
            ServerMessage.Of("host.server.imports.ambiguous-reference", "{0} birden çok kayıtla eşleşti; vergi numarası gibi ayırt edici bir değer yazın.", label);

        public static ServerMessage ReferenceNotFound(string label) =>
            ServerMessage.Of("host.server.imports.reference-not-found", "{0} bulunamadı.", label);

        public static ServerMessage NotActiveMember(string label) =>
            ServerMessage.Of("host.server.imports.not-active-member", "{0} firmanın etkin üyesi değil.", label);

        public static ServerMessage RollbackNotAllowed =>
            ServerMessage.Of("host.server.imports.rollback-not-allowed", "Yalnızca kayıt almış ve bitmiş bir içe aktarma geri alınabilir (kuru çalışma, başarısız ya da zaten geri alınmış koşu değil).");

        public static ServerMessage KeptChanged =>
            ServerMessage.Of("host.server.imports.kept-changed", "İçe aktarmadan sonra değiştirildi.");

        public static ServerMessage KeptPermission =>
            ServerMessage.Of("host.server.imports.kept-permission", "Bu kaydı silme yetkiniz yok.");

        public static ServerMessage KeptLinked =>
            ServerMessage.Of("host.server.imports.kept-linked", "Kayıt başka kayıtlara bağlı ya da bu arada değişti.");

        public static ServerMessage KeptFailed =>
            ServerMessage.Of("host.server.imports.kept-failed", "Kayıt silinemedi.");

        public static ServerMessage RollbackNote(string reason, int removed) =>
            ServerMessage.Of("host.server.imports.rollback-note", "Geri alındı ({0}): {1} kayıt silindi", reason, removed);

        public static ServerMessage RollbackNoteAlready(int count) =>
            ServerMessage.Of("host.server.imports.rollback-note-already", ", {0} kayıt zaten silinmişti", count);

        public static ServerMessage RollbackNoteKept(int count) =>
            ServerMessage.Of("host.server.imports.rollback-note-kept", ", {0} kayıt korundu (değişmiş, bağlı ya da yetki yok).", count);
    }

    /// <summary>Gelen posta hedeflerinin seçicideki adları; Türkçe metin hedefin <c>Label</c> değeriyle aynıdır.</summary>
    public static class MailTargets
    {
        public static ServerMessage SupportTicket =>
            ServerMessage.Of("host.server.mail-target.support.ticket", "Destek talebi");

        public static ServerMessage CrmEmailBcc =>
            ServerMessage.Of("host.server.mail-target.crm.email-bcc", "BCC ile e-posta eşitleme");

        public static ServerMessage CrmLead =>
            ServerMessage.Of("host.server.mail-target.crm.lead", "Müşteri adayı oluştur");

        /// <summary>Hedef anahtarından ada; burada olmayan hedef kendi Türkçe adıyla gösterilir.</summary>
        public static IReadOnlyDictionary<string, ServerMessage> ByTargetKey { get; } = new Dictionary<string, ServerMessage>(StringComparer.Ordinal)
        {
            ["support.ticket"] = SupportTicket,
            ["crm.email-bcc"] = CrmEmailBcc,
            ["crm.lead"] = CrmLead,
        };
    }

    /// <summary>İletişim tercihi uçları ve herkese açık bağlantılar.</summary>
    public static class Communication
    {
        public static ServerMessage PreferenceNotFound =>
            ServerMessage.Of("host.server.communication.preference-not-found", "İletişim tercihi bulunamadı.");

        public static ServerMessage BlockNotFound => ServerMessage.Of("host.server.communication.block-not-found", "Engel bulunamadı.");

        public static ServerMessage OneClickInvalid =>
            ServerMessage.Of("host.server.communication.one-click-invalid", "Tek tıkla çıkış isteği geçersiz.");

        public static ServerMessage ActionFailed => ServerMessage.Of("host.server.communication.action-failed", "İşlem yapılamadı.");

        public static ServerMessage BodyTooLarge => ServerMessage.Of("host.server.communication.body-too-large", "Gövde çok büyük.");

        public static ServerMessage LinkInvalid => ServerMessage.Of("host.server.communication.link-invalid", "Bağlantı geçersiz.");
    }

    /// <summary>Dosya uçları.</summary>
    public static class Files
    {
        public static ServerMessage MultipartRequired =>
            ServerMessage.Of("host.server.files.multipart-required", "İstek multipart/form-data olmalıdır.");

        public static ServerMessage FieldsRequired =>
            ServerMessage.Of("host.server.files.fields-required", "entityKey, recordId ve file alanları zorunludur.");

        public static ServerMessage TooLarge => ServerMessage.Of("host.server.files.too-large", "Dosya çok büyük.");

        public static ServerMessage MaxSize(long megabytes) =>
            ServerMessage.Of("host.server.files.max-size", "En fazla {0} MB.", megabytes);
    }

    /// <summary>Hesap (oturum) uçları.</summary>
    public static class Account
    {
        public static ServerMessage SessionNotFound =>
            ServerMessage.Of("host.server.account.session-not-found", "Oturum bulunamadı veya zaten kapalı.");

        public static ServerMessage ProposalNotFound =>
            ServerMessage.Of("host.server.account.proposal-not-found", "Öneri bulunamadı.");

        public static ServerMessage ProposalDisabled =>
            ServerMessage.Of("host.server.account.proposal-disabled", "Yapay zekâ önerileri bu firmada kapalı.");

        public static ServerMessage ProposalForbidden =>
            ServerMessage.Of("host.server.account.proposal-forbidden", "Bu öneri işlemi için yetkiniz yok.");

        public static ServerMessage ProposalInvalid =>
            ServerMessage.Of("host.server.account.proposal-invalid", "Öneri uygulanamıyor.");

        public static ServerMessage ProposalLimit =>
            ServerMessage.Of("host.server.account.proposal-limit", "En fazla 20 bekleyen öneri olabilir; önce bekleyenlere karar verin.");

        public static ServerMessage ProposalExpired =>
            ServerMessage.Of("host.server.account.proposal-expired", "Önerinin süresi dolmuş.");

        public static ServerMessage ProposalDecided =>
            ServerMessage.Of("host.server.account.proposal-decided", "Bu öneriye zaten karar verilmiş.");

        public static ServerMessage ProposalChanged =>
            ServerMessage.Of("host.server.account.proposal-changed", "Öneri ya da kayıt değişti; güncel hali görüp yeniden onaylayın.");

        public static ServerMessage ProposalKeyRevoked =>
            ServerMessage.Of("host.server.account.proposal-key-revoked", "Bu öneriyi bırakan erişim anahtarı iptal edilmiş. Öneri onaylanamaz; reddedebilirsiniz.");

        public static ServerMessage AccessKeyNotFound =>
            ServerMessage.Of("host.server.account.access-key-not-found", "Erişim anahtarı bulunamadı.");

        public static ServerMessage AccessKeyConnectorDisabled =>
            ServerMessage.Of("host.server.account.access-key-connector-disabled", "Yapay zekâ asistan bağlantısı bu firmada kapalı.");

        public static ServerMessage AccessKeySupport =>
            ServerMessage.Of("host.server.account.access-key-support", "Destek erişimiyle erişim anahtarı üretilemez.");

        public static ServerMessage AccessKeySupportRevoke =>
            ServerMessage.Of("host.server.account.access-key-support-revoke", "Destek erişimiyle erişim anahtarı iptal edilemez.");

        public static ServerMessage AccessKeyInvalidName =>
            ServerMessage.Of("host.server.account.access-key-invalid-name", "Anahtar adı 1-100 karakter olmalı.");

        public static ServerMessage AccessKeyInvalidDays =>
            ServerMessage.Of("host.server.account.access-key-invalid-days", "Geçerlilik süresi 30, 90 ya da 365 gün olmalı.");

        public static ServerMessage AccessKeyInvalidScope =>
            ServerMessage.Of("host.server.account.access-key-invalid-scope", "Anahtar kapsamı geçersiz.");

        public static ServerMessage AccessKeyProposalsDisabled =>
            ServerMessage.Of("host.server.account.access-key-proposals-disabled", "Yapay zekâ önerileri bu firmada kapalı; yalnız okuma anahtarı üretilebilir.");

        public static ServerMessage AccessKeyLimit =>
            ServerMessage.Of("host.server.account.access-key-limit", "En fazla 5 etkin erişim anahtarı olabilir; önce birini iptal edin.");
    }

    /// <summary>Belge numaralandırma uçları.</summary>
    public static class Numbering
    {
        public static ServerMessage SeriesNotFound => ServerMessage.Of("host.server.numbering.series-not-found", "Belge serisi bulunamadı.");

        public static ServerMessage ResetInvalid =>
            ServerMessage.Of("host.server.numbering.reset-invalid", "Sıfırlama \"Never\" ya da \"Yearly\" olmalı.");

        public static ServerMessage Conflict =>
            ServerMessage.Of("host.server.numbering.conflict", "Seri başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");

        public static ServerMessage InvalidConfiguration(int prefixMaxLength, int minDigits, int maxDigits) =>
            ServerMessage.Of(
                "host.server.numbering.invalid-configuration", "Önek 1-{0} büyük harf ya da rakam, basamak sayısı {1}-{2} olmalı.",
                prefixMaxLength, minDigits, maxDigits);

        public static ServerMessage CompanyRequired =>
            ServerMessage.Of("host.server.numbering.company-required", "Şirket başına seride sayacı ileri alınacak şirket seçilmelidir.");

        public static ServerMessage CompanyUnknown => ServerMessage.Of("host.server.numbering.company-unknown", "Şirket bulunamadı.");

        public static ServerMessage CompanyNotAllowed =>
            ServerMessage.Of("host.server.numbering.company-not-allowed", "Bu seride sayaç ortaktır; şirket seçilmez.");

        public static ServerMessage NoNumberYet =>
            ServerMessage.Of(
                "host.server.numbering.no-number-yet", "Bu dönemde henüz numara verilmedi; ilk belge açıldıktan sonra sayaç ileri alınabilir.");

        public static ServerMessage OnlyForward(long next) =>
            ServerMessage.Of("host.server.numbering.only-forward", "Sıradaki numara yalnızca ileri alınabilir; şu anki sıradaki sıra {0}.", next);
    }

    /// <summary>Giden webhook uçları.</summary>
    public static class Webhooks
    {
        public static ServerMessage NotFound => ServerMessage.Of("host.server.webhooks.not-found", "Webhook bulunamadı.");
    }

    /// <summary>Denetim kaydı uçları.</summary>
    public static class Audit
    {
        public static ServerMessage ArchiveNotFound => ServerMessage.Of("host.server.audit.archive-not-found", "Arşiv dosyası bulunamadı.");
    }

    /// <summary>Tipli kaynak (<c>MapResource</c>) uçları.</summary>
    public static class Resource
    {
        public static ServerMessage InvalidRequest => ServerMessage.Of("host.server.resource.invalid-request", "Geçersiz istek.");

        public static ServerMessage BodyMustBeJson => ServerMessage.Of("host.server.resource.body-must-be-json", "Gövde JSON olmalıdır.");
    }
}
