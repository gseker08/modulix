namespace Modulix.Modules.Crm.Domain;

/// <summary>Satış sırasının hedef kayıt türü: bir sıra yalnızca tek türe bağlanır.</summary>
public static class SalesSequenceTarget
{
    public const string Lead = "lead";
    public const string Opportunity = "opportunity";

    public static IReadOnlyList<string> All { get; } = [Lead, Opportunity];
}

/// <summary>Sıra durumu: Taslak (bağlanamaz), Etkin, Devre dışı (yeni bağlama reddedilir, mevcut bağlantılar sürer).</summary>
public static class SalesSequenceStatus
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Inactive = "Inactive";

    public static IReadOnlyList<string> All { get; } = [Draft, Active, Inactive];
}

/// <summary>Bekleme günü sayımı: takvim günü ya da hafta içi (resmi tatil yoktur).</summary>
public static class SalesSequenceDayMode
{
    public const string Calendar = "Calendar";
    public const string Weekdays = "Weekdays";

    public static IReadOnlyList<string> All { get; } = [Calendar, Weekdays];
}

public static class SalesSequenceStepKind
{
    public const string Call = "call";
    public const string Email = "email";
    public const string Task = "task";

    public static IReadOnlyList<string> All { get; } = [Call, Email, Task];
}

public static class SequenceEnrollmentStatus
{
    public const string Active = "Active";
    public const string Completed = "Completed";
    public const string Ended = "Ended";
    public const string Removed = "Removed";

    public static IReadOnlyList<string> All { get; } = [Active, Completed, Ended, Removed];
}

/// <summary>
/// Satış sırası tanımı: kayda (müşteri adayı ya da fırsat) bağlanan sıralı takip adımları. Ad tenant içinde benzersizdir.
/// Rakip kalıbıyla sahipsizdir (kapsam yoktur); okuma <c>crm.sequences.read</c>, yazma <c>crm.sequences.manage</c> izniyledir.
/// </summary>
public sealed class SalesSequence : CrmEntity
{
    public const int NameMaxLength = 120;
    public const int DescriptionMaxLength = 1000;

    public string Name { get; internal set; } = string.Empty;

    public string TargetType { get; internal set; } = SalesSequenceTarget.Lead;

    public string Status { get; internal set; } = SalesSequenceStatus.Draft;

    public string DayMode { get; internal set; } = SalesSequenceDayMode.Calendar;

    public string? Description { get; internal set; }
}

/// <summary>Sıranın adımı. Etkin sıranın adımları, sırada bağlı kayıt varken değişmez (kopyalanarak değiştirilir).</summary>
public sealed class SalesSequenceStep : CrmEntity
{
    public const int TitleMaxLength = 200;
    public const int InstructionsMaxLength = 2000;
    public const int MaxStepsPerSequence = 20;
    public const int MaxWaitDays = 90;

    public Guid SequenceId { get; internal set; }

    public int Position { get; internal set; }

    public string Kind { get; internal set; } = SalesSequenceStepKind.Task;

    public string Title { get; internal set; } = string.Empty;

    public string? Instructions { get; internal set; }

    /// <summary>Önceki adımın tamamlanmasından (ilk adımda bağlamadan) sonra beklenecek gün.</summary>
    public int WaitDays { get; internal set; }

    /// <summary>Tamamlarken sonuç girmek zorunlu mu (yalnızca arama adımı).</summary>
    public bool RequireOutcome { get; internal set; }

    /// <summary>E-posta şablonu (isteğe bağlı, yalnız e-posta adımında). Yabancı anahtar yoktur; geçerliliği gönderimde denetlenir.</summary>
    public Guid? EmailTemplateId { get; internal set; }
}

/// <summary>
/// Sıranın bir kayda bağlanması. Tam bir hedef dolu olur (<see cref="LeadId"/> ya da <see cref="OpportunityId"/>). Kayıt başına tek
/// etkin bağlantı vardır. Bağlantı silinmez: "çıkar" durumu Removed yapar. İlerleme alanlarını yalnızca sunucu yazar.
/// </summary>
public sealed class SalesSequenceEnrollment : CrmEntity
{
    public const int EndReasonMaxLength = 50;

    public Guid SequenceId { get; internal set; }

    public Guid? LeadId { get; internal set; }

    public Guid? OpportunityId { get; internal set; }

    public string Status { get; internal set; } = SequenceEnrollmentStatus.Active;

    /// <summary>Bitiş nedeni (Removed, Completed ya da kaydın kapanış durumu).</summary>
    public string? EndReason { get; internal set; }

    /// <summary>Sıradaki adımın sırası (1'den başlar).</summary>
    public int CurrentPosition { get; internal set; } = 1;

    /// <summary>Sıradaki adımın vade günü; etkin değilse boş.</summary>
    public DateOnly? CurrentDueAt { get; internal set; }

    public DateTimeOffset StartedAt { get; internal set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? EndedAt { get; internal set; }
}
