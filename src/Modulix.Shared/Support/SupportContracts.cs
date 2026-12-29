namespace Modulix.Shared.Support;

// Destek modülü API sözleşmeleri (ADR-0024). Durum, sorumlu, kuyruk, öncelik, çözüm ve zaman damgaları sunucu tarafından yazılır; genel
// kayıt isteğinde gönderilse bile yok sayılır. Bu alanlar yalnızca eylem uç noktalarıyla (atama, geçiş, çözüm) değişir.

public sealed record TicketDto(
    Guid Id,
    long Version,
    string Number,
    string Subject,
    string? Description,
    string TypeKey,
    string Channel,
    Guid? PartyId,
    Guid? PersonId,
    string? CustomerName,
    string? ReporterName,
    string? ReporterEmail,
    string? ReporterPhone,
    Guid? CategoryId,
    string Impact,
    string Urgency,
    string Priority,
    bool PriorityOverridden,
    string? PriorityReason,
    string Status,
    string? StatusReason,
    Guid? QueueId,
    Guid? OwnerId,
    Guid? ParentTicketId,
    Guid? MergedIntoId,
    string? ClientKey,
    DateOnly? EventDate,
    string? ExpectedOutcome,
    string? ResolutionCode,
    string? ResolutionNote,
    DateTimeOffset? ResolvedAt,
    Guid? ResolvedBy,
    string? RootCause,
    string? CorrectiveAction,
    DateTimeOffset? ClosedAt,
    int ReopenCount,
    DateTimeOffset? FirstResponseAt,
    DateTimeOffset? FirstResponseDueAt,
    DateTimeOffset? ResolutionDueAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy,
    Guid? UpdatedBy,
    System.Text.Json.Nodes.JsonObject? Custom = null);

/// <summary>
/// Talep oluşturma / düzenleme isteği. Müşteri seçilmediyse başvuran adı verilir (gereksiz müşteri kaydı açılmaz). Sorumlu ve kuyruk yalnızca
/// oluştururken ve yalnızca atama yetkisiyle verilebilir; sonradan atama eylemleriyle değişir. <paramref name="ClientKey"/>: tekrar koruması;
/// aynı anahtarla ikinci oluşturma isteği 409 alır ve yeni talep açmaz.
/// </summary>
public sealed record SaveTicketRequest(
    long Version = 0,
    string? Subject = null,
    string? Description = null,
    string? TypeKey = null,
    string? Channel = null,
    Guid? PartyId = null,
    Guid? PersonId = null,
    string? ReporterName = null,
    string? ReporterEmail = null,
    string? ReporterPhone = null,
    Guid? CategoryId = null,
    string? Impact = null,
    string? Urgency = null,
    Guid? OwnerId = null,
    Guid? QueueId = null,
    Guid? ParentTicketId = null,
    string? ClientKey = null,
    DateOnly? EventDate = null,
    string? ExpectedOutcome = null,
    System.Text.Json.Nodes.JsonObject? Custom = null);

public sealed record QueueDto(Guid Id, long Version, string Name, string? Description, bool IsDefault, bool IsActive, Guid? CreatedBy, Guid? UpdatedBy);

public sealed record SaveQueueRequest(long Version = 0, string? Name = null, string? Description = null, bool IsDefault = false, bool IsActive = true);

public sealed record CategoryDto(
    Guid Id, long Version, string Name, Guid? ParentId, Guid? DefaultQueueId, bool IsActive, int Position, string? RequiredFields, Guid? CreatedBy, Guid? UpdatedBy);

public sealed record SaveCategoryRequest(
    long Version = 0, string? Name = null, Guid? ParentId = null, Guid? DefaultQueueId = null, bool IsActive = true, int Position = 0, string? RequiredFields = null);

/// <summary>Eylem isteği: kaydın sürümü zorunlu (eşzamanlı çakışmada 409); gerekçe ve diğer alanlar eylemin türüne göre zorunludur.</summary>
public sealed record TicketActionRequest(
    long Version,
    string? Reason = null,
    Guid? OwnerId = null,
    Guid? QueueId = null,
    string? ResolutionCode = null,
    string? ResolutionNote = null,
    string? RootCause = null,
    string? CorrectiveAction = null,
    string? Priority = null);

public sealed record TicketActionDto(string Action, bool Allowed, string? Code, string? Message, bool RequiresReason);

/// <param name="Kind">reply (müşteriye görünen yanıt), customer-message (müşteriden gelen mesajın kaydı) ya da note (iç not).</param>
public sealed record AddTicketMessageRequest(string Kind, string? Body);

public sealed record TicketMessageDto(
    Guid Id, string Visibility, string Direction, string Body, Guid? AuthorId, string DeliveryStatus, bool IsAutomatic, DateTimeOffset CreatedAt, Guid? SourceTicketId = null, string? Channel = null);

public sealed record TicketHistoryDto(
    Guid Id, string Kind, DateTimeOffset At, Guid? ActorId, string? FromStatus, string? ToStatus, Guid? FromOwnerId, Guid? ToOwnerId,
    Guid? FromQueueId, Guid? ToQueueId, string? Reason);

public sealed record TicketSummaryDto(int Mine, int Unassigned, int AwaitingFirstResponse, int WaitingCustomer, int Reopened, int Resolved, int Open, int SlaAtRisk = 0, int SlaBreached = 0);

/// <summary>Arayüzün izin ve modül anahtarları (sunucudaki <c>SupportModule</c> ile aynıdır).</summary>
public static class SupportAccess
{
    public const string ModuleKey = "support";
    public const string TicketsRead = "support.tickets.read";
    public const string TicketReportersRead = "support.ticket-reporters.read";
    public const string TicketsCreate = "support.tickets.create";
    public const string TicketsWrite = "support.tickets.write";
    public const string TicketsAssign = "support.tickets.assign";
    public const string TicketsTake = "support.tickets.take";
    public const string TicketsResolve = "support.tickets.resolve";
    public const string TicketsClose = "support.tickets.close";
    public const string TicketsReopen = "support.tickets.reopen";
    public const string TicketsCancel = "support.tickets.cancel";
    public const string PriorityOverride = "support.tickets.priority";
    public const string MessagesReply = "support.messages.reply";
    public const string NotesWrite = "support.notes.write";
    public const string InternalRead = "support.internal.read";
    public const string SettingsManage = "support.settings.manage";
    public const string TicketsMerge = "support.tickets.merge";
    public const string TicketsExport = "support.tickets.export";
    public const string InboundIngest = "support.inbound.ingest";
    public const string ReportsRead = "support.reports.read";
    public const string ComplaintsManage = "support.complaints.manage";
    public const string SlaManage = "support.sla.manage";
    public const string SlaRecalculate = "support.sla.recalculate";

    public const string TicketEntityKey = "support.ticket";
    public const string QueueEntityKey = "support.queue";
    public const string CategoryEntityKey = "support.category";
    public const string SlaCalendarEntityKey = "support.sla-calendar";
    public const string SlaPolicyEntityKey = "support.sla-policy";
    public const string PriorityMatrixEntityKey = "support.priority-matrix";
    public const string RoutingRuleEntityKey = "support.routing-rule";
}

// ---- Dilim 2: SLA, iş takvimi ve eskalasyon (ADR-0024). Hesap backend'dedir; arayüz sayacı yalnızca gösterimdir.

/// <param name="UseTenantHolidays">Firmanın resmî tatil listesi (Core) de uygulanır mı (ADR-0049 dilim 6b); takvimin kendi tatili aynı günde önceliklidir.</param>
public sealed record SlaCalendarDto(
    Guid Id, long Version, string Name, string TimeZoneId, bool IsAlwaysOpen, string? WeeklyHours, string? Holidays, bool IsActive, Guid? CreatedBy, Guid? UpdatedBy,
    bool UseTenantHolidays = false);

/// <param name="WeeklyHours">JSON: <c>[{"day":1,"start":"09:00","end":"18:00"}]</c> (0=Pazar … 6=Cumartesi).</param>
/// <param name="Holidays">JSON: <c>[{"date":"2026-10-29","name":"…","start":null,"end":null}]</c>; start/end verilirse yarım gün.</param>
public sealed record SaveSlaCalendarRequest(
    long Version = 0, string? Name = null, string? TimeZoneId = "Europe/Istanbul", bool IsAlwaysOpen = false, string? WeeklyHours = null, string? Holidays = null, bool IsActive = true,
    bool UseTenantHolidays = true);

public sealed record SlaPolicyDto(
    Guid Id, long Version, string Name, string? Description, bool IsActive, bool IsDefault, int Precedence, string? TypeKey, Guid? CategoryId, string? Priority, Guid? PartyId,
    int? FirstResponseMinutes, int? ResolutionMinutes, Guid? CalendarId, bool PauseOnWaitingCustomer, bool PauseOnWaitingInternal, string? EscalationRules, int Revision,
    Guid? CreatedBy, Guid? UpdatedBy, Guid? ContractId = null);

/// <param name="EscalationRules">JSON: <c>[{"id":"warn","metric":"Resolution","percent":75,"action":"NotifyOwner","userId":null,"queueId":null}]</c>.</param>
public sealed record SaveSlaPolicyRequest(
    long Version = 0, string? Name = null, string? Description = null, bool IsActive = true, bool IsDefault = false, int Precedence = 100, string? TypeKey = null,
    Guid? CategoryId = null, string? Priority = null, Guid? PartyId = null, int? FirstResponseMinutes = null, int? ResolutionMinutes = null, Guid? CalendarId = null,
    bool PauseOnWaitingCustomer = true, bool PauseOnWaitingInternal = false, string? EscalationRules = null, Guid? ContractId = null);

public sealed record SlaPauseDto(DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string Reason);

public sealed record SlaEscalationDto(string RuleId, int Percent, string Action, DateTimeOffset ThresholdAt, DateTimeOffset ExecutedAt, string? Outcome);

/// <param name="State">Running | Paused | Breached | Met | Missed | Cancelled.</param>
public sealed record SlaInstanceDto(
    Guid Id, int Cycle, string Metric, string Status, string State, string PolicyName, int PolicyRevision, DateTimeOffset StartedAt, int TargetMinutes, DateTimeOffset? DueAt,
    DateTimeOffset? WarningAt, int WorkedMinutes, int RemainingMinutes, DateTimeOffset? CompletedAt, DateTimeOffset? BreachedAt, string? CalendarName, bool AlwaysOpen,
    DateTimeOffset ComputedAt, IReadOnlyList<SlaPauseDto> Pauses, IReadOnlyList<SlaEscalationDto> Escalations);

public sealed record SlaRecalculateRequest(long Version, string? Reason = null);

public sealed record SlaPreviewRequest(string TypeKey, string Priority, Guid? CategoryId = null, Guid? PartyId = null, DateTimeOffset? StartAt = null, Guid? ContractId = null);

// ---- Dilim 5: entegrasyonlar (ADR-0024)

public sealed record TicketLinkDto(Guid Id, string EntityKey, Guid RecordId, string Label, Guid? CreatedBy, DateTimeOffset CreatedAt);

public sealed record AddTicketLinkRequest(string EntityKey, Guid RecordId);

public sealed record SlaPreviewMetricDto(string Metric, int TargetMinutes, DateTimeOffset DueAt, DateTimeOffset? WarningAt);

public sealed record SlaRuleDto(string Id, string Metric, int Percent, string Action, Guid? UserId, Guid? QueueId);

public sealed record SlaPreviewDto(
    bool Matched, Guid? PolicyId, string? PolicyName, int PolicyRevision, string? CalendarName, bool AlwaysOpen, bool PauseOnWaitingCustomer, bool PauseOnWaitingInternal,
    IReadOnlyList<SlaPreviewMetricDto> Metrics, IReadOnlyList<SlaRuleDto> Rules);

// ---- Dilim 3: yönetilebilir öncelik matrisi, yönlendirme kuralları, kategori alan kuralları, mükerrer, birleştirme ve alt işler (ADR-0024)

public sealed record PriorityCellDto(string Impact, string Urgency, string Priority);

/// <summary>Matris hücreleri (eksik hücre yerleşik değerle tamamlanır). Matris yalnızca sonradan açılan ya da etki/aciliyeti düzenlenen talepleri etkiler.</summary>
public sealed record SavePriorityMatrixRequest(IReadOnlyList<PriorityCellDto> Cells);

public sealed record RoutingRuleDto(
    Guid Id, long Version, string Name, int Order, bool IsActive, string? Channel, string? TypeKey, Guid? CategoryId, string? Priority, Guid? PartyId, Guid? QueueId, Guid? OwnerId,
    Guid? CreatedBy, Guid? UpdatedBy);

public sealed record SaveRoutingRuleRequest(
    long Version = 0, string? Name = null, int Order = 100, bool IsActive = true, string? Channel = null, string? TypeKey = null, Guid? CategoryId = null, string? Priority = null,
    Guid? PartyId = null, Guid? QueueId = null, Guid? OwnerId = null);

public sealed record RoutingPreviewRequest(string Channel, string TypeKey, string Priority, Guid? CategoryId = null, Guid? PartyId = null);

public sealed record RoutingPreviewDto(bool RuleMatched, Guid? RuleId, string? RuleName, int? RuleOrder, Guid? QueueId, Guid? OwnerId, string Source);

public sealed record TicketDuplicateDto(Guid Id, string Number, string Subject, string Status, DateTimeOffset CreatedAt, double Score, string Reason);

/// <param name="TargetId">Talebin birleştirileceği hedef talep. Kaynak talep (yoldaki) son durum <c>Merged</c> olur.</param>
public sealed record MergeTicketRequest(Guid TargetId, long Version, string? Reason = null);

public sealed record TicketTaskDto(Guid Id, string Title, Guid? AssigneeId, bool IsBlocking, bool IsDone, DateTimeOffset? DoneAt, Guid? DoneBy, Guid? CreatedBy, DateTimeOffset CreatedAt);

public sealed record AddTicketTaskRequest(string? Title, Guid? AssigneeId = null, bool IsBlocking = false);

// ---- Dilim 4: kanal, ek, memnuniyet, toplu işlem (ADR-0024)

public sealed record AttachmentDto(
    Guid Id, Guid MessageId, string FileName, string ContentType, int SizeBytes, string Sha256, string ScanStatus, bool IsInternal, Guid? CreatedBy, DateTimeOffset CreatedAt);

/// <summary>Kanal adaptörünün normalize ettiği gelen mesaj. <c>ExternalMessageId</c> tekrar korumasının anahtarıdır.</summary>
public sealed record InboundMessageRequest(
    string Channel,
    string ExternalMessageId,
    string? InReplyTo = null,
    IReadOnlyList<string>? References = null,
    string? FromAddress = null,
    string? FromName = null,
    string? Subject = null,
    string? Body = null,
    string? AutoSubmitted = null,
    string? Precedence = null,
    bool SuppressAutoResponse = false,
    bool NullReturnPath = false);

public sealed record InboundResultDto(string Outcome, Guid? TicketId, Guid? MessageId, string? TicketNumber);

public sealed record SurveyDto(
    Guid Id, int Cycle, string State, DateTimeOffset? QueuedAt, DateTimeOffset ExpiresAt, DateTimeOffset? AnsweredAt, int? Rating, string? Comment, DateTimeOffset CreatedAt,
    DateTimeOffset? ReminderQueuedAt = null);

public sealed record PublicSurveyTokenRequest(string Token);

public sealed record PublicSurveyAnswerRequest(string Token, int Rating, string? Comment = null);

/// <summary>Herkese açık anket; <c>Language</c> müşterinin dilidir (talebin kişisi → firması → tenant varsayılanı; ADR-0034 §6).</summary>
public sealed record PublicSurveyView(
    string State, bool CanAnswer, string? Message, string TicketNumber, string Subject, DateTimeOffset ExpiresAt, int? Rating, string Language = "tr");

public sealed record BulkTicketsRequest(string Action, IReadOnlyList<Guid> Ids, string? Reason = null, Guid? OwnerId = null, Guid? QueueId = null);

public sealed record BulkTicketResultDto(Guid Id, string? Number, bool Succeeded, string? Code, string? Message);

// ---- Dilim 6: raporlar ve şikâyet inceleme (ADR-0024)

public sealed record CorrectiveActionDto(
    Guid Id, string Title, Guid OwnerId, DateOnly DueDate, string Status, bool IsOverdue, int DaysOverdue, string? Note, DateTimeOffset? ClosedAt, Guid? ClosedBy, Guid? CreatedBy, DateTimeOffset CreatedAt);

public sealed record AddCorrectiveActionRequest(string? Title, Guid? OwnerId, DateOnly? DueDate);

public sealed record SetCorrectiveActionStatusRequest(string? Status, string? Note);

public sealed record ReportMetaDto(DateOnly From, DateOnly To, string Granularity, int TicketCount, bool Truncated, string TimeZone, DateTimeOffset GeneratedAt);

/// <param name="DrillDown">Aynı sayıyı veren talep listesi süzgeci (sorgu dizesi); <c>/api/support/tickets?</c> ve çalışma alanı sayfasıyla kullanılır.</param>
public sealed record ReportCountDto(string Key, int Count, string DrillDown);

public sealed record ReportSeriesPointDto(DateOnly Bucket, int Created, string DrillDown = "");

public sealed record ReportVolumeDto(
    int Total, IReadOnlyList<ReportSeriesPointDto> Series, IReadOnlyList<ReportCountDto> ByStatus, IReadOnlyList<ReportCountDto> ByType, IReadOnlyList<ReportCountDto> ByChannel,
    IReadOnlyList<ReportCountDto> ByPriority, string DrillDown);

public sealed record ReportBacklogBucketDto(string Key, string Label, int Count, string DrillDown);

public sealed record ReportBacklogDto(int Open, int Unassigned, double? OldestDays, IReadOnlyList<ReportBacklogBucketDto> Buckets);

public sealed record ReportDurationDto(int Count, double? Mean, double? Median, double? P90, double? P95, double? Min, double? Max);

public sealed record ReportTimesDto(
    ReportDurationDto FirstResponseCalendar, ReportDurationDto FirstResponseBusiness, ReportDurationDto ResolutionCalendar, ReportDurationDto ResolutionBusiness, int NotYetResponded, int NotYetResolved);

public sealed record ReportSlaCountsDto(int Met, int Missed, int Breached, int InProgress, int Cancelled, int Decided, double? CompliancePercent);

public sealed record ReportSlaDto(string Metric, ReportSlaCountsDto Counts, double? CompliancePercent, string DrillDown);

public sealed record ReportReopenDto(int Resolved, int Reopened, double? RatePercent, int TotalReopens, string DrillDown);

public sealed record ReportCsatDto(
    int Sent, int NotSent, int Answered, double? ResponseRatePercent, double? AverageRating, IReadOnlyList<ReportCountDto> Distribution, int Low, bool SmallSample, string DrillDown);

/// <summary>Seçilen dönemle aynı uzunlukta, hemen önceki dönem. Süreler takvim dakikasıdır; veri yoksa değer boştur.</summary>
public sealed record ReportComparisonDto(
    DateOnly PreviousFrom, DateOnly PreviousTo, int Created, double? FirstResponseMedianMinutes, double? ResolutionMedianMinutes, double? ResolutionCompliancePercent, double? AverageRating);

public sealed record ReportOverviewDto(
    ReportMetaDto Meta, ReportVolumeDto Volume, ReportBacklogDto Backlog, ReportTimesDto Times, IReadOnlyList<ReportSlaDto> Sla, ReportReopenDto Reopen, ReportCsatDto Csat,
    ReportComparisonDto? Comparison = null);

public sealed record RecurringCauseDto(string Cause, int Count, DateTimeOffset FirstAt, DateTimeOffset LastAt, IReadOnlyList<ReportCountDto> Categories, IReadOnlyList<Guid> TicketIds, string DrillDown);

public sealed record OverdueActionDto(Guid Id, Guid TicketId, string TicketNumber, string Title, Guid OwnerId, DateOnly DueDate, int DaysOverdue);

public sealed record ActionSummaryDto(int Open, int Overdue, int Done, int Cancelled, int DueInPeriod, int DoneOnTime, int DoneLate, int OverdueInPeriod, double? OnTimePercent);

public sealed record ComplaintReviewDto(
    ReportMetaDto Meta, int Complaints, int WithRootCause, int MinOccurrences, IReadOnlyList<RecurringCauseDto> Recurring, ActionSummaryDto Actions, IReadOnlyList<OverdueActionDto> OverdueActions);
