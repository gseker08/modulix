namespace Modulix.Modules.Crm.Domain;

/// <summary>Hızlı kampanyanın oluşturduğu aktivitenin türü.</summary>
public static class QuickCampaignActivityType
{
    public const string Call = "call";
    public const string Task = "task";
    public const string Meeting = "meeting";
    public const string Email = "email";

    public static IReadOnlyList<string> All { get; } = [Call, Task, Meeting, Email];

    /// <summary>Aktivite seçim listesindeki (<c>crm.activity-type</c>) karşılığı.</summary>
    public static string? ToActivityType(string type) => type switch
    {
        Call => "Call",
        Task => "Task",
        Meeting => "Meeting",
        Email => "Email",
        _ => null,
    };
}

/// <summary>Aktivitelerin sorumlusu nasıl belirlenir: çalıştıran, hedef kaydın sahibi ya da belirli bir kullanıcı.</summary>
public static class QuickCampaignOwnerMode
{
    public const string Me = "me";
    public const string RecordOwner = "record-owner";
    public const string User = "user";

    public static IReadOnlyList<string> All { get; } = [Me, RecordOwner, User];
}

/// <summary>Kampanyanın hedef türü (liste seçimi tek türden olur).</summary>
public static class QuickCampaignTargetType
{
    public const string Company = "company";
    public const string Contact = "contact";
    public const string Lead = "lead";

    public static IReadOnlyList<string> All { get; } = [Company, Contact, Lead];
}

/// <summary>Kampanya durumu: hedeflerin hepsi için aktivite açıldıysa Completed, değilse Partial.</summary>
public static class QuickCampaignStatus
{
    public const string Completed = "Completed";
    public const string Partial = "Partial";

    public static IReadOnlyList<string> All { get; } = [Completed, Partial];
}

/// <summary>Hedef satırının sonucu.</summary>
public static class QuickCampaignTargetStatus
{
    public const string Created = "Created";
    public const string Skipped = "Skipped";
    public const string Failed = "Failed";

    public static IReadOnlyList<string> All { get; } = [Created, Skipped, Failed];
}

/// <summary>Hedef satırının kısa neden kodları (arayüz çevirir).</summary>
public static class QuickCampaignReason
{
    /// <summary>Hedef yok ya da çalıştıranın kapsamı dışında.</summary>
    public const string NotFound = "not-found";

    /// <summary>Aktivite oluşturulamadı (doğrulama ya da yetki).</summary>
    public const string ActivityFailed = "activity-failed";
}

/// <summary>
/// Hızlı kampanya: liste seçimindeki firma/kişi/müşteri adayları için tek adımda açılan aktivitelerin çalıştırma kaydı. Sunucu çalıştırırken yazar
/// (genel uçtan yazılamaz) ve silinmez; okuma <c>crm.quick-campaigns.read</c>, çalıştırma <c>crm.quick-campaigns.run</c> izniyledir. Çalıştıran
/// kullanıcı ve zaman, taban alanlardaki oluşturan ve oluşturulma anıdır (<see cref="RunBy"/> kayıt boru hattı dışında okunabilsin diye ayrıca durur).
/// </summary>
public sealed class QuickCampaign : CrmEntity
{
    public const int NameMaxLength = 120;
    public const int SubjectMaxLength = 200;
    public const int BodyMaxLength = 2000;

    /// <summary>Tek çalıştırmada en çok hedef sayısı (eşzamanlı çalışır, arka plan işi yoktur).</summary>
    public const int MaxTargets = 200;

    public string Name { get; internal set; } = string.Empty;

    /// <summary><see cref="QuickCampaignActivityType"/>.</summary>
    public string ActivityType { get; internal set; } = QuickCampaignActivityType.Task;

    /// <summary><see cref="QuickCampaignOwnerMode"/>.</summary>
    public string OwnerMode { get; internal set; } = QuickCampaignOwnerMode.Me;

    /// <summary>Yalnız <see cref="QuickCampaignOwnerMode.User"/> kipinde seçilen kullanıcı.</summary>
    public Guid? OwnerUserId { get; internal set; }

    public string Subject { get; internal set; } = string.Empty;

    public string? Body { get; internal set; }

    public DateTimeOffset? DueAt { get; internal set; }

    /// <summary><see cref="QuickCampaignTargetType"/>.</summary>
    public string TargetType { get; internal set; } = QuickCampaignTargetType.Company;

    /// <summary><see cref="QuickCampaignStatus"/>.</summary>
    public string Status { get; internal set; } = QuickCampaignStatus.Partial;

    public int TotalCount { get; internal set; }

    public int CreatedCount { get; internal set; }

    public int SkippedCount { get; internal set; }

    public int FailedCount { get; internal set; }

    /// <summary>Kampanyayı çalıştıran kullanıcı.</summary>
    public Guid? RunBy { get; internal set; }
}

/// <summary>
/// Hızlı kampanyanın bir hedefi. Hedef adı anlık görüntüdür (kayıt sonradan silinse ya da adı değişse de sonuç okunur); kayıt kimliği yabancı
/// anahtarsızdır. Aynı kampanyada aynı hedef bir kez bulunur.
/// </summary>
public sealed class QuickCampaignTarget : CrmEntity
{
    public const int TargetNameMaxLength = 200;
    public const int ReasonMaxLength = 50;

    public Guid QuickCampaignId { get; internal set; }

    public string TargetType { get; internal set; } = QuickCampaignTargetType.Company;

    public Guid TargetId { get; internal set; }

    public string TargetName { get; internal set; } = string.Empty;

    /// <summary><see cref="QuickCampaignTargetStatus"/>.</summary>
    public string Status { get; internal set; } = QuickCampaignTargetStatus.Created;

    /// <summary><see cref="QuickCampaignReason"/>; yalnız atlanan ve başarısız satırda.</summary>
    public string? Reason { get; internal set; }

    /// <summary>Oluşan aktivite; aktivite silinebileceğinden yabancı anahtar yoktur.</summary>
    public Guid? ActivityId { get; internal set; }
}
