namespace Modulix.Modules.Marketing.Domain;

// Kampanya yanıtı (ADR-0025, dilim 7): kampanyaya gelen yanıtın çalışma kaydı. Yanıt ya gönderilmiş bir iletiye (teslimat satırı) bağlanır ya da elle, yanıt veren seçilerek
// eklenir; yalnızca kayıtsız (yeni) kişide girilen iletişim bilgisi burada saklanır. Durum yalnızca eylemlerle değişir; lead, aktivite ve çıkış uygulaması yanıttan başlatılır.

public static class ResponseKinds
{
    public const string Interested = "Interested";
    public const string Question = "Question";
    public const string MeetingRequest = "MeetingRequest";
    public const string NotInterested = "NotInterested";

    /// <summary>"Bir daha yazmayın": pazarlama iznini reddeder (yanıttan çıkış uygulanır).</summary>
    public const string OptOut = "OptOut";

    public const string Complaint = "Complaint";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Interested, Question, MeetingRequest, NotInterested, OptOut, Complaint, Other];

    /// <summary>Yolculuk kaydına işlenebilen türler: çıkış ve şikâyet yanıtı iletişim tercihlerinden uygulanır (adres gerekir), yolculuk işaretiyle kaydedilmez.</summary>
    public static IReadOnlyList<string> JourneyKinds { get; } = [Interested, Question, MeetingRequest, NotInterested, Other];
}

/// <summary>Elle eklenen yanıtta yanıt verenin türü. İletiye bağlı yanıtta boştur.</summary>
public static class ResponderKinds
{
    public const string Company = "Company";
    public const string Person = "Person";
    public const string Lead = "Lead";

    /// <summary>Kayıtsız kişi: bilgileri yanıtta tutulur, CRM kaydı kendiliğinden açılmaz.</summary>
    public const string New = "New";

    public static IReadOnlyList<string> All { get; } = [Company, Person, Lead, New];
}

/// <summary>Yanıtın alındığı kanal (kampanya etkinliği kanallarıyla aynı adlar). Elle yanıtta zorunludur.</summary>
public static class ResponseChannels
{
    public const string Phone = "Phone";
    public const string Appointment = "Appointment";
    public const string Letter = "Letter";
    public const string Email = "Email";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Phone, Appointment, Letter, Email, Other];
}

public static class ResponseStatuses
{
    public const string New = "New";
    public const string InProgress = "InProgress";

    /// <summary>Yanıttan bir lead açıldı ya da bağlandı.</summary>
    public const string Converted = "Converted";

    public const string Closed = "Closed";

    public static IReadOnlyList<string> All { get; } = [New, InProgress, Converted, Closed];
}

/// <summary>
/// Kampanya yanıtı. İletiye bağlı yanıtta kampanya, çalıştırma, teslimat ve hedef kimlikleri gönderim kaydından kopyalanır (istemci veremez). Elle yanıtta teslimat kimliği
/// <see cref="Guid.Empty"/>, hedef yanıt verenin kimliğidir (firma: taraf, kişi, lead; kayıtsız kişide boş). Lead ve aktivite başka bir modülün
/// kaydıdır, yalnızca kimlikle tutulur (yabancı anahtar yok). Sorumlusu kaydı açan kullanıcıdır; "üstlen" eylemiyle devredilir.
/// </summary>
public sealed class CampaignResponse : MarketingEntity, IOwnedEntity
{
    public const int NoteMaxLength = 2000;
    public const int ReasonMaxLength = 500;

    // Kayıtsız kişi alanları CRM müşteri adayı sınırlarını aşmaz (adaya dönüşümde kırpılmaz).
    public const int GuestNameMaxLength = 100;
    public const int GuestCompanyNameMaxLength = 200;
    public const int GuestEmailMaxLength = 254;
    public const int GuestPhoneMaxLength = 40;

    /// <summary>Yanıt bir iletiye bağlı mı? Teslimatı okuyan her yol bunu sorar.</summary>
    public static bool HasDelivery(Guid deliveryId) => deliveryId != Guid.Empty;

    public Guid CampaignId { get; internal set; }

    public Guid? RunId { get; internal set; }

    public Guid DeliveryId { get; internal set; }

    public Guid TargetId { get; internal set; }

    public Guid? PersonId { get; internal set; }

    public string Kind { get; internal set; } = ResponseKinds.Other;

    public string? Note { get; internal set; }

    public DateTimeOffset ReceivedAt { get; internal set; }

    public string Status { get; internal set; } = ResponseStatuses.New;

    public Guid? OwnerId { get; internal set; }

    public Guid? LeadId { get; internal set; }

    public Guid? ActivityId { get; internal set; }

    public DateTimeOffset? OptOutAppliedAt { get; internal set; }

    public string? ClosedReason { get; internal set; }

    public Guid? CreatedBy { get; internal set; }

    public Guid? UpdatedBy { get; internal set; }

    public string? ResponderKind { get; internal set; }

    public string? Channel { get; internal set; }

    public string? PromotionCode { get; internal set; }

    /// <summary>Kaynak kampanya etkinliği (yabancı anahtar yok).</summary>
    public Guid? SourceActivityId { get; internal set; }

    public Guid? OpportunityId { get; internal set; }

    public string? GuestFirstName { get; internal set; }

    public string? GuestLastName { get; internal set; }

    public string? GuestCompanyName { get; internal set; }

    public string? GuestEmail { get; internal set; }

    public string? GuestPhone { get; internal set; }
}
