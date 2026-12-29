using Modulix.Core.Contracts.Reporting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Hosting;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Modules.Marketing.Endpoints;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Marketing.Audiences;
using Modulix.Modules.Marketing.Delivery;
using Modulix.Modules.Marketing.Journeys;
using Modulix.Modules.Marketing.Records;
using Modulix.Modules.Marketing.Responses;
using Modulix.Modules.Marketing.Reports;
using Modulix.Modules.Marketing.Runs;
using Modulix.Modules.Marketing.Segments;

namespace Modulix.Modules.Marketing;

/// <summary>
/// Pazarlama: segment ve (sonraki dilimlerde) kampanya yönetimi (EPIC 12, ADR-0025). Sektörden ve CRM'den bağımsızdır; müşteri ve kişiler ortak
/// kayıttır, başka modüllerin alanları yalnızca <see cref="Modulix.Modules.Marketing.Contracts.ISegmentFieldSource"/> sözleşmesiyle kullanılır. İzin ve
/// engel kararı çekirdeğin <see cref="Core.Contracts.Communication.ICommunicationPreferences"/> sözleşmesindedir; bu modül tercihin sahibi değildir.
/// </summary>
public sealed class MarketingModule : IModule, IModuleEndpoints, IModulePublicEndpoints
{
    public const string ModuleKey = "marketing";

    public static class Permissions
    {
        /// <summary>Segmentleri, sürümleri ve üye kayıtlarını görüntüler; koşul önizlemesinde sayı alır.</summary>
        public const string SegmentsRead = "marketing.segments.read";

        /// <summary>Segment oluşturur, taslağı düzenler, üye ekler/çıkarır, kopyalar.</summary>
        public const string SegmentsWrite = "marketing.segments.write";

        /// <summary>Segmenti yayımlar, yeniler, arşivler ve geri alır.</summary>
        public const string SegmentsPublish = "marketing.segments.publish";

        /// <summary>Hedef listesinde alıcıları (ad, kimlik) görür. Sayı görmek için gerekmez; ortak firma/kişi kaydını okumayı da sağlar.</summary>
        public const string RecipientsRead = "marketing.recipients.read";

        /// <summary>Kampanyaları ve hedef kitle girdilerini görüntürler; hedef kitle önizlemesinde sayı alır.</summary>
        public const string CampaignsRead = "marketing.campaigns.read";

        /// <summary>Kampanya bütçesini ve gerçekleşen maliyeti görür (hassas alan; siparişteki finans izni gibi).</summary>
        public const string FinancialsRead = "marketing.financials.read";

        /// <summary>Kampanya oluşturur, düzenler, hedef kitle girdisi (segment, hedef) ekler/çıkarır.</summary>
        public const string CampaignsWrite = "marketing.campaigns.write";

        /// <summary>Hedef kitleyi dondurur (anlık görüntü) ve kampanyayı arşivler/geri alır. Alıcıları görmek ayrıca <see cref="RecipientsRead"/> ister.</summary>
        public const string CampaignsAudience = "marketing.campaigns.audience";

        /// <summary>Onaya gönderilen çalıştırmayı onaylar ya da reddeder; hazırlayan kendi çalıştırmasını onaylayamaz.</summary>
        public const string CampaignsApprove = "marketing.campaigns.approve";

        /// <summary>Onaylı çalıştırmayı başlatır, işler, duraklatır, sürdürür ve iptal eder.</summary>
        public const string CampaignsSend = "marketing.campaigns.send";

        /// <summary>Kampanya yanıtlarını ve kaynak/UTM bilgisini görüntüler. Kapsam yanıtın sorumlusuna göredir.</summary>
        public const string ResponsesRead = "marketing.responses.read";

        /// <summary>Yanıt kaydeder; yanıtı üstlenir, kapatır, yanıttan lead ve aktivite açar, "iletişim istemiyorum" yanıtının çıkışını uygular. Lead ve aktivite için ayrıca ilgili CRM izni gerekir.</summary>
        public const string ResponsesWrite = "marketing.responses.write";

        /// <summary>Kampanya raporunu (gönderim, yanıt, lead, ilk/son dokunuş, maliyet) ve bir firma/kişinin pazarlama geçmişini görüntüler. Kapsam kampanyanın sorumlusuna göredir.</summary>
        public const string ReportsRead = "marketing.reports.read";

        /// <summary>Müşteri yolculuklarını ve kayıtlarını görüntüler (ADR-0056). Kapsam yolculuğun sorumlusuna göredir.</summary>
        public const string JourneysRead = "marketing.journeys.read";

        /// <summary>Müşteri yolculuğu oluşturur ve düzenler.</summary>
        public const string JourneysWrite = "marketing.journeys.write";

        /// <summary>Müşteri yolculuğunu yayımlar, duraklatır, sürdürür ve arşivler (ADR-0056).</summary>
        public const string JourneysPublish = "marketing.journeys.publish";

        /// <summary>Kampanya planlama görevlerini görüntüler. Kapsam kampanyanın sorumlusuna göredir.</summary>
        public const string CampaignTasksRead = "marketing.campaign-tasks.read";

        /// <summary>Kampanya planlama görevi oluşturur, düzenler ve siler.</summary>
        public const string CampaignTasksWrite = "marketing.campaign-tasks.write";

        /// <summary>Kampanya etkinliklerini görüntüler (bütçe ve maliyet ayrıca financials.read ister).</summary>
        public const string CampaignActivitiesRead = "marketing.campaign-activities.read";

        /// <summary>Kampanya etkinliği oluşturur, düzenler ve siler.</summary>
        public const string CampaignActivitiesWrite = "marketing.campaign-activities.write";
    }

    public static class Events
    {
        /// <summary>Bir hedef yolculuğa girdi (ADR-0056). Kayıt: yolculuk kaydı; <c>target</c> türetilmiş alandır (hedef türü).</summary>
        public const string JourneyEntered = "marketing.journey.entered";

        public static IReadOnlyList<string> JourneyEnteredFields { get; } = ["journeyId", "targetId", "enteredAt", "target"];
    }

    public static class SettingKeys
    {
        public const string Provider = "marketing.provider";
        public const string DailyLimit = "marketing.frequency.daily-limit";
        public const string ApprovalRequired = "marketing.approval.required";
    }

    public static class Entities
    {
        public const string Segment = "marketing.segment";
        public const string SegmentMember = "marketing.segment-member";
        public const string SegmentVersion = "marketing.segment-version";
        public const string Campaign = "marketing.campaign";
        public const string CampaignAudience = "marketing.campaign-audience";
        public const string CampaignProduct = "marketing.campaign-product";
        public const string CampaignDocument = "marketing.campaign-document";
        public const string CampaignTask = "marketing.campaign-task";
        public const string CampaignActivity = "marketing.campaign-activity";
        public const string AudienceSnapshot = "marketing.audience-snapshot";
        public const string CampaignContent = "marketing.campaign-content";
        public const string CampaignRun = "marketing.campaign-run";
        public const string CampaignResponse = "marketing.campaign-response";
        public const string Journey = "marketing.journey";
        public const string JourneyEnrollment = "marketing.journey-enrollment";
    }

    /// <summary>Başka modüllerin kayıt anahtarları (yalnızca kayıt boru hattıyla okunur; modül başvurusu yok).</summary>
    public static class ExternalEntities
    {
        public const string Lead = "crm.lead";
    }

    public string Key => ModuleKey;

    public string DisplayName => "Pazarlama";

    /// <summary>Alıcıları ve segment alanlarını bugün yalnızca CRM sağlar; CRM olmadan Pazarlama açılamaz (ADR-0051).</summary>
    public IReadOnlyList<ModuleDependency> Dependencies { get; } =
    [
        new ModuleDependency("crm", ModuleDependencyKind.Required, "Kampanya alıcıları, segment alanları ve yanıttan müşteri adayı"),
    ];

    /// <summary>Dış yapay zekâ asistanına okunabilir Pazarlama kayıt türleri (ADR-0047 Ek A).</summary>
    IReadOnlyList<AiReadableRecord> IModule.AiReadableRecords { get; } =
    [
        new(Entities.Campaign, "Kampanya: hedef kitleye yönelik pazarlama çalışması"),
    ];

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.SegmentsRead, "Segmentleri ve sürümlerini görüntüler; koşul önizlemesinde sayı alır", "Segmentler"),
        new(Permissions.SegmentsWrite, "Segment oluşturur, taslak koşulu ve üyeleri düzenler", "Segmentler"),
        new(Permissions.SegmentsPublish, "Segmenti yayımlar, yeniler, arşivler ve geri alır", "Segmentler"),
        new(Permissions.RecipientsRead, "Segment üyelerini (firma/kişi adlarını) görüntüler", "Alıcılar"),
        new(Permissions.CampaignsRead, "Kampanyaları ve hedef kitle girdilerini görüntüler; hedef kitle sayılarını alır", "Kampanyalar"),
        new(Permissions.FinancialsRead, "Kampanya bütçesini, maliyetini ve beklenen geliri görür", "Kampanya bütçesi"),
        new(Permissions.CampaignsWrite, "Kampanya oluşturur, düzenler; hedef kitle girdisi ekler ve çıkarır", "Kampanyalar"),
        new(Permissions.CampaignsAudience, "Hedef kitleyi dondurur; kampanyayı arşivler ve geri alır", "Kampanyalar"),
        new(Permissions.CampaignsApprove, "Çalıştırmayı onaylar ya da reddeder (hazırlayan kendi çalıştırmasını onaylayamaz)", "Kampanyalar"),
        new(Permissions.CampaignsSend, "Onaylı çalıştırmayı başlatır, işler, duraklatır, sürdürür ve iptal eder", "Kampanyalar"),
        new(Permissions.ResponsesRead, "Kampanya yanıtlarını görüntüler", "Yanıtlar"),
        new(Permissions.ResponsesWrite, "Yanıt kaydeder, üstlenir, kapatır; yanıttan müşteri adayı ve aktivite açar; çıkış yanıtını uygular", "Yanıtlar"),
        new(Permissions.ReportsRead, "Kampanya raporunu ve firma/kişi pazarlama geçmişini görüntüler", "Raporlar"),
        new(Permissions.JourneysRead, "Müşteri yolculuklarını ve yolculuk kayıtlarını görüntüler", "Yolculuklar"),
        new(Permissions.JourneysWrite, "Müşteri yolculuğu oluşturur ve düzenler", "Yolculuklar"),
        new(Permissions.JourneysPublish, "Müşteri yolculuğunu yayımlar, duraklatır, sürdürür ve arşivler", "Yolculuklar"),
        new(Permissions.CampaignTasksRead, "Kampanya planlama görevlerini görüntüler", "Kampanya planlaması"),
        new(Permissions.CampaignTasksWrite, "Kampanya planlama görevi oluşturur, düzenler ve siler", "Kampanya planlaması"),
        new(Permissions.CampaignActivitiesRead, "Kampanya etkinliklerini görüntüler", "Kampanya etkinlikleri"),
        new(Permissions.CampaignActivitiesWrite, "Kampanya etkinliği oluşturur, düzenler ve siler", "Kampanya etkinlikleri"),
    ];

    /// <summary>Devre dışı bırakılan kişinin segmentleri devredilir (ADR-0004).</summary>
    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.Segment, "segment") { Path = "pazarlama/segmentler/{id}" },
    ];

    IReadOnlyList<RoleTemplate> IModule.RoleTemplates { get; } =
    [
        new(
            "marketing.specialist",
            "Pazarlama uzmanı",
            "Segmentleri görüntüler, oluşturur ve düzenler; alıcıları görür. Yayımlayamaz. Kendi ve ekibinin segmentlerini görür.",
            [Permissions.SegmentsRead, Permissions.SegmentsWrite, Permissions.RecipientsRead, Permissions.CampaignsRead, Permissions.FinancialsRead, Permissions.CampaignsWrite, Permissions.CampaignsAudience, Permissions.ResponsesRead, Permissions.ResponsesWrite, Permissions.ReportsRead, Permissions.JourneysRead, Permissions.JourneysWrite, Permissions.CampaignTasksRead, Permissions.CampaignTasksWrite, Permissions.CampaignActivitiesRead, Permissions.CampaignActivitiesWrite])
        {
            Scope = RecordScope.Team,
        },
        new(
            "marketing.manager",
            "Pazarlama yöneticisi",
            "Bütün segmentleri yönetir, yayımlar ve arşivler.",
            [Permissions.SegmentsRead, Permissions.SegmentsWrite, Permissions.SegmentsPublish, Permissions.RecipientsRead, Permissions.CampaignsRead, Permissions.FinancialsRead, Permissions.CampaignsWrite, Permissions.CampaignsAudience, Permissions.CampaignsApprove, Permissions.CampaignsSend, Permissions.ResponsesRead, Permissions.ResponsesWrite, Permissions.ReportsRead, Permissions.JourneysRead, Permissions.JourneysWrite, Permissions.JourneysPublish, Permissions.CampaignTasksRead, Permissions.CampaignTasksWrite, Permissions.CampaignActivitiesRead, Permissions.CampaignActivitiesWrite])
        {
            Scope = RecordScope.All,
        },
        new(
            "marketing.viewer",
            "Pazarlama izleyici",
            "Segmentleri ve sayılarını görüntüler; alıcı listesini görmez.",
            [Permissions.SegmentsRead, Permissions.CampaignsRead, Permissions.FinancialsRead, Permissions.ResponsesRead, Permissions.ReportsRead, Permissions.JourneysRead, Permissions.CampaignTasksRead, Permissions.CampaignActivitiesRead])
        {
            Scope = RecordScope.All,
        },
    ];

    /// <summary>Hassas alanlar (Y8b): kampanya bütçesi, maliyetleri ve beklenen geliri izinsiz okuyana gönderilmez, yazılamaz, süzülemez ve sıralanamaz; para birimi hassas değildir.</summary>
    IReadOnlyList<SensitiveFields> IModule.SensitiveFields { get; } =
    [
        new(Entities.Campaign, Permissions.FinancialsRead, ["budget", "actualCost", "miscCost", "expectedRevenue"]),
        new(Entities.CampaignActivity, Permissions.FinancialsRead, ["budget", "actualCost"]),
        // Kayıtsız kişinin iletişim bilgisi (KVKK): alıcıları görme izni olmayana gönderilmez.
        new(Entities.CampaignResponse, Permissions.RecipientsRead, ["guestEmail", "guestPhone"]),
    ];

    IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
    [
        new(Entities.Segment, "Segment", Permissions.SegmentsRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["description"] = "Açıklama", ["target"] = "Hedef türü", ["kind"] = "Tür", ["purpose"] = "Amaç",
            ["ownerId"] = "Sorumlu", ["status"] = "Durum", ["draft"] = "Taslak koşul", ["publishedVersion"] = "Yayın sürümü",
            ["lastComputedAt"] = "Son hesaplama", ["lastMemberCount"] = "Son üye sayısı", ["lastComputeMs"] = "Hesaplama süresi (ms)", ["lastError"] = "Son hata",
        }, "name")
        {
            UserFields = ["ownerId", "createdBy", "updatedBy"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["target"] = new Dictionary<string, string> { ["Company"] = "Firma", ["Person"] = "Kişi", ["Lead"] = "Müşteri adayı" },
                ["kind"] = new Dictionary<string, string> { ["Static"] = "Statik", ["Dynamic"] = "Dinamik" },
                ["status"] = new Dictionary<string, string> { ["Draft"] = "Taslak", ["Active"] = "Etkin", ["Archived"] = "Arşiv" },
            },
        },
        new(Entities.SegmentMember, "Segment üyesi", Permissions.SegmentsRead, new Dictionary<string, string>
        {
            ["segmentId"] = "Segment", ["targetId"] = "Hedef", ["kind"] = "Tür", ["reason"] = "Gerekçe",
        })
        {
            UserFields = ["addedBy"],
            References = new Dictionary<string, string> { ["segmentId"] = Entities.Segment },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["kind"] = new Dictionary<string, string> { ["Include"] = "Dahil", ["Exclude"] = "Hariç" },
            },
        },
        new(Entities.SegmentVersion, "Segment sürümü", Permissions.SegmentsRead, new Dictionary<string, string>
        {
            ["segmentId"] = "Segment", ["versionNo"] = "Sürüm", ["definition"] = "Koşul", ["publishedAt"] = "Yayın zamanı",
        })
        {
            UserFields = ["publishedBy"],
            References = new Dictionary<string, string> { ["segmentId"] = Entities.Segment },
        },
        new(Entities.Campaign, "Kampanya", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["description"] = "Açıklama", ["type"] = "Kampanya türü", ["offer"] = "Teklif", ["message"] = "Mesaj", ["promotionCode"] = "Promosyon kodu", ["target"] = "Hedef türü", ["channel"] = "Kanal",
            ["recipientRule"] = "Kişi seçme kuralı", ["recipientRole"] = "Aranan rol", ["maxPerTarget"] = "Hedef başına alıcı sınırı",
            ["startsOn"] = "Başlangıç", ["endsOn"] = "Bitiş", ["utmSource"] = "UTM kaynak", ["utmMedium"] = "UTM ortam", ["utmCampaign"] = "UTM kampanya", ["topic"] = "İletişim konusu", ["budget"] = "Bütçe", ["actualCost"] = "Toplam maliyet", ["miscCost"] = "Çeşitli maliyet", ["expectedRevenue"] = "Tahmini gelir", ["costCurrency"] = "Para birimi", ["ownerId"] = "Sorumlu", ["status"] = "Durum",
            ["actualStartsOn"] = "Gerçekleşen başlangıç", ["actualEndsOn"] = "Gerçekleşen bitiş", ["expectedResponsePercent"] = "Beklenen yanıt yüzdesi",
            ["priceListId"] = "Fiyat listesi", ["isTemplate"] = "Şablon", ["sourceCampaignId"] = "Kaynak kampanya",
        }, "name")
        {
            UserFields = ["ownerId", "createdBy", "updatedBy"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["target"] = new Dictionary<string, string> { ["Company"] = "Firma", ["Person"] = "Kişi", ["Lead"] = "Müşteri adayı" },
                ["channel"] = new Dictionary<string, string> { ["Email"] = "E-posta", ["Phone"] = "Telefon", ["Sms"] = "SMS", ["WhatsApp"] = "WhatsApp" },
                ["recipientRule"] = new Dictionary<string, string>
                {
                    ["PrimaryContact"] = "Birincil irtibat", ["DecisionMaker"] = "Karar verici", ["Role"] = "Belirli rol", ["AllContacts"] = "Tüm kişiler", ["CompanyPoints"] = "Firma iletişim noktaları",
                },
                ["type"] = new Dictionary<string, string>
                {
                    ["Advertisement"] = "Reklam", ["DirectMarketing"] = "Doğrudan pazarlama", ["Event"] = "Etkinlik", ["CoBranding"] = "Ortak marka", ["Other"] = "Diğer",
                },
                ["status"] = new Dictionary<string, string>
                {
                    ["Proposed"] = "Önerildi", ["ReadyToLaunch"] = "Başlatmaya hazır", ["Launched"] = "Başlatıldı", ["Completed"] = "Tamamlandı",
                    ["Cancelled"] = "İptal", ["Suspended"] = "Askıda", ["Archived"] = "Arşiv",
                    ["Draft"] = "Taslak", // eski denetim kayıtlarındaki değer
                },
            },
        },
        new(Entities.CampaignAudience, "Kampanya hedef kitle girdisi", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["mode"] = "Tür", ["segmentId"] = "Segment", ["targetId"] = "Hedef", ["reason"] = "Gerekçe",
        })
        {
            UserFields = ["addedBy"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign, ["segmentId"] = Entities.Segment },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["mode"] = new Dictionary<string, string> { ["Include"] = "Dahil", ["Exclude"] = "Hariç" },
            },
        },
        new(Entities.CampaignProduct, "Kampanya hedef ürünü", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["productId"] = "Ürün",
        })
        {
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
        },
        new(Entities.CampaignDocument, "Kampanya satış belgesi", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["salesDocumentId"] = "Satış belgesi",
        })
        {
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
        },
        new(Entities.CampaignTask, "Kampanya planlama görevi", Permissions.CampaignTasksRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["subject"] = "Konu", ["description"] = "Açıklama", ["assigneeId"] = "Sorumlu", ["dueOn"] = "Son tarih", ["status"] = "Durum", ["completedAt"] = "Tamamlanma zamanı",
        }, "subject")
        {
            UserFields = ["assigneeId"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Open"] = "Açık", ["InProgress"] = "Sürüyor", ["Done"] = "Tamamlandı", ["Cancelled"] = "İptal edildi" },
            },
        },
        new(Entities.CampaignActivity, "Kampanya etkinliği", Permissions.CampaignActivitiesRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["subject"] = "Konu", ["type"] = "Tür", ["plannedStart"] = "Planlanan başlangıç", ["plannedEnd"] = "Planlanan bitiş",
            ["budget"] = "Bütçe", ["actualCost"] = "Gerçekleşen maliyet", ["ownerId"] = "Sorumlu", ["status"] = "Durum", ["notes"] = "Notlar",
            ["distributedAt"] = "Dağıtım zamanı", ["distributedCount"] = "Dağıtılan aktivite sayısı",
            ["channel"] = "Kanal", ["activityType"] = "Etkinlik türü", ["priority"] = "Öncelik", ["actualStart"] = "Gerçek başlangıç",
            ["actualEnd"] = "Gerçek bitiş", ["excludeContactedWithinDays"] = "Son günlerde ulaşılanları hariç tutma (gün)",
        }, "subject")
        {
            UserFields = ["ownerId"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["type"] = new Dictionary<string, string> { ["PhoneRound"] = "Telefon turu", ["Event"] = "Etkinlik", ["Mail"] = "Posta", ["Other"] = "Diğer" },
                ["channel"] = new Dictionary<string, string> { ["Phone"] = "Telefon", ["Appointment"] = "Randevu", ["Letter"] = "Mektup", ["Email"] = "E-posta", ["Other"] = "Diğer" },
                ["activityType"] = new Dictionary<string, string>
                {
                    ["Research"] = "Araştırma",
                    ["ContentPreparation"] = "İçerik hazırlığı",
                    ["TargetListCreation"] = "Hedef listesi oluşturma",
                    ["LeadQualification"] = "Müşteri adayı nitelendirme",
                    ["ContentDistribution"] = "İçerik dağıtımı",
                    ["DirectInitialContact"] = "Doğrudan ilk temas",
                    ["DirectFollowUpContact"] = "Doğrudan takip teması",
                    ["ReminderDistribution"] = "Hatırlatma dağıtımı",
                },
                ["priority"] = new Dictionary<string, string> { ["Low"] = "Düşük", ["Normal"] = "Normal", ["High"] = "Yüksek" },
                ["status"] = new Dictionary<string, string> { ["Proposed"] = "Önerildi", ["Pending"] = "Bekliyor", ["InProgress"] = "Sürüyor", ["Done"] = "Tamamlandı", ["Cancelled"] = "İptal edildi" },
            },
        },
        new(Entities.AudienceSnapshot, "Dondurulmuş hedef kitle", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["target"] = "Hedef türü", ["channel"] = "Kanal", ["takenAt"] = "Dondurma zamanı", ["targetCount"] = "Hedef sayısı",
            ["resolvedTargetCount"] = "Alıcısı bulunan hedef", ["personCount"] = "Çözümlenen kişi", ["uniqueAddressCount"] = "Benzersiz iletişim noktası",
            ["eligibleCount"] = "Uygun alıcı", ["excludedCount"] = "Elenen alıcı", ["exclusions"] = "Elenme nedenleri", ["unresolved"] = "Alıcısı bulunamayan hedefler",
            ["sources"] = "Kaynaklar",
        })
        {
            UserFields = ["takenBy"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
        },
        new(Entities.CampaignContent, "Kampanya içeriği", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["versionNo"] = "Sürüm", ["subject"] = "Konu", ["body"] = "Metin",
        })
        {
            UserFields = ["createdBy"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
        },
        new(Entities.CampaignRun, "Kampanya çalıştırması", Permissions.CampaignsRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["snapshotId"] = "Hedef kitle", ["contentId"] = "İçerik", ["scheduledAt"] = "Planlanan zaman", ["status"] = "Durum",
            ["note"] = "Gerekçe", ["ownerId"] = "Sorumlu", ["submittedBy"] = "Onaya gönderen", ["submittedAt"] = "Onaya gönderme zamanı", ["approvedBy"] = "Onaylayan",
            ["approvedAt"] = "Onay zamanı", ["approvedSnapshotId"] = "Onaylanan hedef kitle", ["approvedContentId"] = "Onaylanan içerik", ["startedAt"] = "Başlangıç",
            ["completedAt"] = "Bitiş",
        })
        {
            UserFields = ["ownerId", "submittedBy", "approvedBy", "createdBy", "updatedBy"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign, ["snapshotId"] = Entities.AudienceSnapshot, ["contentId"] = Entities.CampaignContent },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string>
                {
                    ["Draft"] = "Taslak", ["PendingApproval"] = "Onay bekliyor", ["Approved"] = "Onaylandı", ["Running"] = "Çalışıyor", ["Paused"] = "Duraklatıldı",
                    ["Completed"] = "Tamamlandı", ["Cancelled"] = "İptal edildi",
                },
            },
        },
        new(Entities.Journey, "Müşteri yolculuğu", Permissions.JourneysRead, new Dictionary<string, string>
        {
            ["code"] = "Kod", ["name"] = "Ad", ["description"] = "Açıklama", ["target"] = "Hedef türü", ["segmentId"] = "Giriş segmenti",
            ["reentryPolicy"] = "Yeniden giriş", ["exitCondition"] = "Çıkış koşulu", ["ownerId"] = "Sorumlu", ["status"] = "Durum",
        }, "name")
        {
            UserFields = ["ownerId", "createdBy", "updatedBy"],
            References = new Dictionary<string, string> { ["segmentId"] = Entities.Segment },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["target"] = new Dictionary<string, string> { ["Company"] = "Firma", ["Person"] = "Kişi", ["Lead"] = "Müşteri adayı" },
                ["reentryPolicy"] = new Dictionary<string, string> { ["Never"] = "Hiç", ["AfterExit"] = "Çıkıştan sonra", ["AfterCompletion"] = "Tamamlandıktan sonra" },
                ["status"] = new Dictionary<string, string> { ["Draft"] = "Taslak", ["Active"] = "Etkin", ["Paused"] = "Duraklatıldı", ["Archived"] = "Arşiv" },
            },
        },
        new(Entities.JourneyEnrollment, "Yolculuk kaydı", Permissions.JourneysRead, new Dictionary<string, string>
        {
            ["journeyId"] = "Yolculuk", ["targetId"] = "Hedef", ["status"] = "Durum", ["enteredAt"] = "Giriş zamanı", ["exitedAt"] = "Çıkış zamanı", ["exitReason"] = "Çıkış nedeni", ["segmentLeftAt"] = "Segmentten ayrılma zamanı",
            ["lastResponseKind"] = "Son yanıt türü", ["lastResponseAt"] = "Son yanıt zamanı",
        })
        {
            References = new Dictionary<string, string> { ["journeyId"] = Entities.Journey },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = new Dictionary<string, string> { ["Active"] = "Etkin", ["Completed"] = "Tamamlandı", ["Exited"] = "Çıktı" },
                ["lastResponseKind"] = new Dictionary<string, string>
                {
                    ["Interested"] = "İlgileniyor", ["Question"] = "Soru", ["MeetingRequest"] = "Görüşme talebi", ["NotInterested"] = "İlgilenmiyor", ["Other"] = "Diğer",
                },
            },
        },
        new(Entities.CampaignResponse, "Kampanya yanıtı", Permissions.ResponsesRead, new Dictionary<string, string>
        {
            ["campaignId"] = "Kampanya", ["runId"] = "Çalıştırma", ["deliveryId"] = "İleti", ["targetId"] = "Hedef", ["personId"] = "Kişi", ["kind"] = "Tür", ["note"] = "Not",
            ["receivedAt"] = "Alındığı zaman", ["status"] = "Durum", ["ownerId"] = "Sorumlu", ["leadId"] = "Müşteri adayı", ["activityId"] = "Aktivite",
            ["optOutAppliedAt"] = "Çıkış uygulama zamanı", ["closedReason"] = "Kapanış gerekçesi",
            ["responderKind"] = "Yanıt veren türü", ["channel"] = "Kanal", ["promotionCode"] = "Promosyon kodu", ["sourceActivityId"] = "Kaynak etkinlik", ["opportunityId"] = "Fırsat",
            ["guestFirstName"] = "Ad", ["guestLastName"] = "Soyad", ["guestCompanyName"] = "Firma adı", ["guestEmail"] = "E-posta", ["guestPhone"] = "Telefon",
        })
        {
            UserFields = ["ownerId", "createdBy", "updatedBy"],
            References = new Dictionary<string, string> { ["campaignId"] = Entities.Campaign },
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["kind"] = new Dictionary<string, string>
                {
                    ["Interested"] = "İlgilendi", ["Question"] = "Soru", ["MeetingRequest"] = "Görüşme talebi", ["NotInterested"] = "İlgilenmiyor", ["OptOut"] = "İletişim istemiyor",
                    ["Complaint"] = "Şikâyet", ["Other"] = "Diğer",
                },
                ["status"] = new Dictionary<string, string> { ["New"] = "Yeni", ["InProgress"] = "İşlemde", ["Converted"] = "Dönüştürüldü", ["Closed"] = "Kapalı" },
                ["responderKind"] = new Dictionary<string, string> { ["Company"] = "Firma", ["Person"] = "Kişi", ["Lead"] = "Müşteri adayı", ["New"] = "Yeni kişi" },
                ["channel"] = new Dictionary<string, string> { ["Phone"] = "Telefon", ["Appointment"] = "Randevu", ["Letter"] = "Mektup", ["Email"] = "E-posta", ["Other"] = "Diğer" },
            },
        },
    ];

    IReadOnlyList<SettingDefinition> IModule.Settings { get; } =
    [
        new(SettingKeys.Provider, "Pazarlama: gönderim sağlayıcısı", "Pazarlama", SettingType.Choice, MarketingPolicy.NoProvider)
        {
            Description = "Varsayılan: sağlayıcı yok, gerçek gönderim bloklu. 'Test sağlayıcısı' iletiyi hiçbir yere göndermez; yalnızca deneme ve geliştirme içindir. Gerçek e-posta/SMS sağlayıcıları bu sürümde yoktur.",
            Options = [new SettingOption(MarketingPolicy.NoProvider, "Yok (gönderim bloklu)"), new SettingOption(MarketingPolicy.FakeProvider, "Test sağlayıcısı (ileti göndermez)")],
        },
        new(SettingKeys.DailyLimit, "Pazarlama: adres başına günlük ileti sınırı", "Pazarlama", SettingType.Text, "1")
        {
            Description = "Bir iletişim noktasına bir günde (firma saat diliminde) gidebilecek pazarlama iletisi sayısı; kampanyalar arasında ortak sayılır. 0 sınırı kapatır.",
            Pattern = @"^[0-9]{1,3}$",
            PatternMessage = "0-999 arası tam sayı girin.",
            MaxLength = 3,
        },
        new(SettingKeys.ApprovalRequired, "Pazarlama: çalıştırma onayı zorunlu", "Pazarlama", SettingType.Choice, "true")
        {
            Description = "Evet seçilirse onaya gönderilen çalıştırmayı hazırlayandan başka, onay yetkisi olan biri onaylar (görev ayrılığı). Hayır seçilirse gönderim doğrudan onaylı sayılır.",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
    ];

    IReadOnlyList<CustomizableEntity> IModule.CustomizableEntities { get; } =
    [
        new(Entities.Segment, "Segment"),
    ];

    /// <summary>
    /// Ortak kayıtlar (ADR-0006): segment üyesi eklemek ve üye adlarını görmek için firma/kişi okunur; izin alıcı görüntüleme iznidir
    /// ("sayı görmek" için gerekmez). Pazarlama modülü ortak kayıt oluşturmaz.
    /// </summary>
    IReadOnlyList<SharedRecordAccess> IModule.SharedRecordAccess { get; } =
    [
        new(SharedEntities.Party, Permissions.RecipientsRead),
        new(SharedEntities.Person, Permissions.RecipientsRead),
    ];

    /// <summary>Yanıt ve teslimatlardaki kişi bağı birleştirmede taşınır (ADR-0013); gönderim izi olduğu için kişiyi silmeyi engellemez.</summary>
    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Person, Entities.CampaignResponse, "personId", "pazarlama gönderim/yanıtı", BlocksDelete: false),
    ];

    /// <summary>
    /// Sistem kimliği (oturumsuz çağıran, dilim 10): gönderim işçisi bu kimlikle, kendi tenant kapsamında ve yalnızca bildirilen izinlerle çalışır. Onay ve başlatma
    /// izinleri yoktur: işçi çalıştırmayı başlatmaz, onaylamaz; yalnızca bir kullanıcının zaten başlattığı çalıştırmanın sıradaki satırlarını gönderir.
    /// </summary>
    IReadOnlyList<EventSubscription> IModule.EventSubscriptions { get; } =
    [
        EventSubscription.For<MarketingSenderAnchor>(
            MarketingSendJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.CampaignRun],
            [Permissions.CampaignsRead, Permissions.CampaignsWrite, Permissions.CampaignsSend, Permissions.RecipientsRead]),
        EventSubscription.For<JourneyEntryAnchor>(
            JourneyEntryJob.Identity,
            [DomainEventTypes.RecordDeleted],
            [Entities.JourneyEnrollment],
            [Permissions.SegmentsRead, Permissions.JourneysRead, Permissions.JourneysWrite]),
        // Sağlayıcı teslim olayı webhook'unun (oturumsuz) sistem kimliği: izin gerektirmez, engeli çekirdek yazar (ADR-0060).
        EventSubscription.For<MarketingDeliveryAnchor>(DeliveryWebhookEndpoints.WebhookIdentity, [DomainEventTypes.RecordDeleted], [], []),
    ];

    /// <summary>İş olayları (ADR-0039): yolculuğa giriş. Otomasyon kuralları bu olayla çalışabilir.</summary>
    IReadOnlyList<BusinessEventDefinition> IModule.BusinessEvents { get; } =
    [
        new(Events.JourneyEntered, 1, Entities.JourneyEnrollment, "Yolculuğa girildi", Events.JourneyEnteredFields),
    ];

    /// <summary>Rapor merkezine katkı (ADR-0054, dilim 4b): kampanyalar veri kümesi.</summary>
    ModuleReporting IModule.Reports => Reporting.MarketingReportDatasets.Reporting;

    /// <summary>
    /// Gönderim işi (ADR-0046 kuyruk modu): host'taki tek zamanlayıcı, iş yokken 15 sn, satır işlendiyse 2 sn sonra yeniden çalıştırır.
    /// Yapılandırma <c>Jobs:marketing.send</c>; eski <c>MarketingSend</c> bölümü okunmaya devam eder.
    /// </summary>
    IReadOnlyList<ModuleJobDefinition> IModule.Jobs { get; } =
    [
        ModuleJobDefinition.For<MarketingSendJob>(MarketingSendJob.JobKey, TimeSpan.FromSeconds(15), MarketingSendJob.Identity)
            with { LegacySection = "MarketingSend", BusyInterval = TimeSpan.FromSeconds(2) },
        ModuleJobDefinition.For<JourneyEntryJob>(JourneyEntryJob.JobKey, TimeSpan.FromMinutes(5), JourneyEntryJob.Identity)
            with { BusyInterval = TimeSpan.FromSeconds(5) },
    ];

    /// <summary>Pazarlama uç noktaları (<c>/api/marketing</c>) modüldedir (ADR-0046); grup host tarafından açılır.</summary>
    public void MapEndpoints(IEndpointRouteBuilder routes) => MarketingEndpoints.MapEndpoints(routes);

    /// <summary>Teslim olayı webhook'u (<c>/api/public/marketing/delivery/{provider}/events</c>): HMAC imzası, hız ve gövde sınırıyla korunur (ADR-0060).</summary>
    public void MapPublicEndpoints(IEndpointRouteBuilder routes) => DeliveryWebhookEndpoints.MapPublic(routes);

    /// <summary>Kural altyapısı yetenekleri (ADR-0027, ADR-0056 dilim 2b): yolculuk kaydı üzerinde kural, "yolculuğa girildi" olayı ve "yolculuk iletisi gönder" aksiyonu.</summary>
    AutomationCapabilities IModule.Automation => JourneyAutomation.Capabilities;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<JourneySendAction>();
        services.AddScoped<MarketingSenderAnchor>();
        services.AddScoped<MarketingDeliveryAnchor>();
        services.AddScoped<IDeliveryEvents, DeliveryEvents>();
        services.AddDeliveryWebhookRateLimit();
        services.AddScoped<IMarketingPolicyProvider, MarketingPolicyProvider>();
        services.AddScoped<MarketingSendJob>();
        services.AddSingleton<MarketingSendErrors>();
        services.AddScoped<MarketingStoreContext>();
        services.AddScoped<SegmentWorkflowGate>();
        services.AddScoped<Journeys.IJourneyService, Journeys.JourneyService>();
        services.AddScoped<Journeys.IJourneyEnrollments, Journeys.JourneyEnrollmentService>();
        services.AddScoped<Records.JourneyReportStore>();
        services.AddScoped<Journeys.IJourneyReports, Journeys.JourneyReports>();
        services.AddScoped<Journeys.JourneyCompleteAction>();
        services.AddScoped<JourneyEntryAnchor>();
        services.AddScoped<JourneyEntryJob>();
        services.AddScoped<Records.JourneyEntryStore>();
        services.AddScoped<Journeys.IJourneyEntry, Journeys.JourneyEntry>();
        services.AddScoped<Records.JourneyMessageStore>();
        services.AddScoped<Journeys.IJourneySender, Journeys.JourneySender>();
        services.AddScoped<IRecordStore, SegmentRecordStore>();
        services.AddScoped<IRecordStore, SegmentMemberRecordStore>();
        services.AddScoped<IRecordStore, SegmentVersionRecordStore>();
        services.AddScoped<ISegmentEngine, SegmentEngine>();
        services.AddScoped<ISegmentService, SegmentService>();
        services.AddScoped<SnapshotPayload>();
        services.AddScoped<SnapshotRecipients>();
        services.AddScoped<IRecordStore, CampaignRecordStore>();
        services.AddScoped<IRecordStore, CampaignAudienceRecordStore>();
        services.AddScoped<IRecordStore, CampaignProductRecordStore>();
        services.AddScoped<IRecordStore, CampaignDocumentRecordStore>();
        services.AddScoped<IRecordStore, CampaignTaskRecordStore>();
        services.AddScoped<IRecordStore, CampaignActivityRecordStore>();
        services.AddScoped<IRecordStore, AudienceSnapshotRecordStore>();
        services.AddScoped<ICampaignAudience, CampaignAudienceService>();
        services.AddScoped<Campaigns.ICampaignCopy, Campaigns.CampaignCopyService>();
        services.AddScoped<Records.DistributionSnapshots>();
        services.AddScoped<Records.CampaignActivityResultStore>();
        services.AddScoped<Distribution.CampaignActivityPlanner>();
        services.AddScoped<Distribution.ICampaignActivityDistributor, Distribution.CampaignActivityDistributor>();
        services.AddScoped<Distribution.ICampaignActivityCloser, Distribution.CampaignActivityCloser>();
        services.AddScoped<Distribution.ICampaignActivityResults, Distribution.CampaignActivityResults>();
        services.AddScoped<Segments.ISegmentTargetResolver, Segments.SegmentTargetResolver>();
        services.AddScoped<IRecordStore, CampaignContentRecordStore>();
        services.AddScoped<IRecordStore, CampaignRunRecordStore>();
        services.AddScoped<DeliveryJournal>();
        services.AddScoped<ICampaignRuns, CampaignRuns>();
        services.AddScoped<ICampaignTestSends, CampaignTestSends>();
        services.AddScoped<IRecordStore, CampaignResponseRecordStore>();
        services.AddScoped<IRecordStore, JourneyRecordStore>();
        services.AddScoped<IRecordStore, JourneyEnrollmentRecordStore>();
        services.AddScoped<ICampaignResponses, CampaignResponses>();
        services.AddScoped<ICampaignReports, CampaignReports>();
        // Müşteri zaman çizelgesinin pazarlama kaynağı (ADR-0053); CRM kayıtlı kaynakları birleştirir.
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, CampaignTimelineSource>();
        services.AddScoped<IMessageProvider, FakeMessageProvider>();
    }
}
