namespace Modulix.Shared.Crm;

// Satış sıraları: tanım, adım ve kayda bağlantı. Hedef tür "lead" ya da "opportunity"; durum Draft | Active | Inactive;
// gün sayımı Calendar | Weekdays; adım türü call | email | task. Bağlantı durumu Active | Completed | Ended | Removed.

public sealed record SalesSequenceDto(
    Guid Id, long Version, string Name, string TargetType, string Status, string DayMode, string? Description);

public sealed record SaveSalesSequenceRequest(
    string Name, string TargetType = "lead", string Status = "Draft", string DayMode = "Calendar", string? Description = null, long? Version = null);

public sealed record SalesSequenceStepDto(
    Guid Id, long Version, Guid SequenceId, int Position, string Kind, string Title, string? Instructions, int WaitDays, bool RequireOutcome);

/// <summary>Adım isteği. <paramref name="Position"/> verilmezse (0) adım sona eklenir; <paramref name="SequenceId"/> yalnızca oluştururken kullanılır.</summary>
public sealed record SaveSalesSequenceStepRequest(
    Guid SequenceId, string Kind, string Title, int Position = 0, string? Instructions = null, int WaitDays = 0, bool RequireOutcome = false,
    long? Version = null);

public sealed record SalesSequenceEnrollmentDto(
    Guid Id, long Version, Guid SequenceId, Guid? LeadId, Guid? OpportunityId, string Status, string? EndReason,
    int CurrentPosition, DateOnly? CurrentDueAt, DateTimeOffset StartedAt, DateTimeOffset? EndedAt);

/// <summary>Sırayı kayda bağlar: müşteri adayı ya da fırsattan tam biri verilir.</summary>
public sealed record EnrollSequenceRequest(Guid SequenceId, Guid? LeadId = null, Guid? OpportunityId = null);

/// <summary>Bağlantıyı çıkarır; sürüm eşzamanlılık denetimi içindir.</summary>
public sealed record RemoveSequenceEnrollmentRequest(long? Version = null);

/// <summary>Adımı tamamlar; arama adımında sonuç (Reached | NoAnswer) girilir, sonuç zorunlu adımda boş bırakılamaz.</summary>
public sealed record CompleteSequenceStepRequest(long Version, string? Outcome = null, string? Notes = null);

public sealed record SkipSequenceStepRequest(long Version, string? Reason = null);

/// <summary>Vadeyi 1 ile 14 gün öteler.</summary>
public sealed record SnoozeSequenceRequest(long Version, int Days);

/// <summary>İlerletme sonucu: bağlantının yeni hali ve (yalnız tamamlamada) oluşan aktivitenin kimliği.</summary>
public sealed record SequenceAdvanceDto(SalesSequenceEnrollmentDto Enrollment, Guid? ActivityId);

/// <summary>Sıradaki adım özeti: <paramref name="Position"/> / <paramref name="Total"/>.</summary>
public sealed record SequenceStepSummaryDto(int Position, int Total, string Kind, string Title, string? Instructions, bool RequireOutcome);

/// <summary>Kayıt kartındaki "Sıradaki adım" paneli: sıra adı ve mevcut adım (adım yoksa boş).</summary>
public sealed record SequenceEnrollmentSummaryDto(Guid EnrollmentId, long Version, string Status, string SequenceName, DateOnly? DueOn, SequenceStepSummaryDto? Step);

/// <summary>İş listesi öğesi: hedef türü "lead" | "opportunity"; tutar taşımaz.</summary>
public sealed record MyWorkItemDto(
    Guid EnrollmentId, long Version, string SequenceName, string TargetType, Guid TargetId, string TargetName, SequenceStepSummaryDto Step, DateOnly DueOn);

/// <summary>"İş listem": oturum kullanıcısının sahibi olduğu kayıtların etkin sıra adımları, vadeye göre gruplu.</summary>
public sealed record MyWorkDto(
    DateOnly Today, bool LeadsAvailable, bool OpportunitiesAvailable,
    IReadOnlyList<MyWorkItemDto> Overdue, IReadOnlyList<MyWorkItemDto> DueToday, IReadOnlyList<MyWorkItemDto> Tomorrow, IReadOnlyList<MyWorkItemDto> Later);
