using System.Text.Json.Nodes;

namespace Modulix.Shared.Marketing;

// Pazarlama modülü API sözleşmeleri (/api/marketing, ADR-0025). Durum, yayın sürümü ve hesaplama özeti sunucu tarafından yazılır; genel kayıt isteğinde
// gönderilse bile yok sayılır. Hedef türü: Company, Person, Lead. Tür: Static, Dynamic. Durum: Draft, Active, Archived. Üye türü: Include, Exclude.

public sealed record SegmentDto(
    Guid Id,
    long Version,
    string Code,
    string Name,
    string? Description,
    string Target,
    string Kind,
    string? Purpose,
    Guid? OwnerId,
    string Status,
    string? Draft,
    int PublishedVersion,
    DateTimeOffset? LastComputedAt,
    int? LastMemberCount,
    int? LastComputeMs,
    string? LastError,
    Guid? CreatedBy,
    Guid? UpdatedBy);

/// <summary>Kod, hedef türü ve tür oluşturulduktan sonra değiştirilemez (PUT'ta aynı değerler gönderilir). <c>Draft</c> koşul ağacının JSON metnidir.</summary>
public sealed record SaveSegmentRequest(
    long Version = 0,
    string? Code = null,
    string? Name = null,
    string? Description = null,
    string? Target = null,
    string? Kind = null,
    string? Purpose = null,
    Guid? OwnerId = null,
    string? Draft = null);

public sealed record SegmentMemberDto(Guid Id, long Version, Guid SegmentId, Guid TargetId, string Kind, string? Reason, Guid? AddedBy);

public sealed record SaveSegmentMemberRequest(long Version = 0, Guid? SegmentId = null, Guid? TargetId = null, string? Kind = null, string? Reason = null);

public sealed record SegmentVersionDto(Guid Id, long Version, Guid SegmentId, int VersionNo, string Definition, DateTimeOffset PublishedAt, Guid? PublishedBy);

/// <summary>Yayımlanmış sürüm yalnızca yayım eylemiyle oluşur; bu istek biçimi genel uçların gövdesidir ve kabul edilmez.</summary>
public sealed record SaveSegmentVersionRequest(long Version = 0);

public sealed record SegmentFieldDto(
    string Key,
    string Label,
    string Group,
    string Target,
    string Type,
    IReadOnlyList<string> Operators,
    IReadOnlyDictionary<string, string> Options,
    string? Hint);

public sealed record UnavailableSegmentFieldDto(string Key, string Label, string Reason);

/// <summary>Çağıranın kullanabildiği alanlar ve kullanamadıkları (modül kapalı ya da okuma yetkisi yok).</summary>
public sealed record SegmentFieldsResponse(IReadOnlyList<SegmentFieldDto> Fields, IReadOnlyList<UnavailableSegmentFieldDto> Unavailable);

/// <summary>
/// Önizleme: <c>Condition</c> koşul ağacı nesnesidir — grup <c>{"op":"and|or","items":[…]}</c>, koşul <c>{"field","operator","values":[…]}</c>.
/// Operatörler: eq, ne, contains, in, between, empty, notempty, lastdays, nextdays, before, after, exists, notexists.
/// </summary>
public sealed record PreviewSegmentRequest(string Target, JsonObject? Condition, int Page = 1, int PageSize = 25);

public sealed record SegmentRowDto(Guid Id, string? Label);

/// <summary><c>RowsHidden</c>: satırlar alıcı görüntüleme yetkisi olmadığı için gizlendi (sayı yine verilir).</summary>
public sealed record SegmentEvaluationDto(int Count, IReadOnlyList<SegmentRowDto> Rows, bool RowsHidden, int DurationMs);

/// <summary>Eylem isteği: kaydın sürümü verilirse eşzamanlılık denetlenir (409).</summary>
public sealed record SegmentActionRequest(long? Version = null);

/// <summary>Yolculuk durum geçişi isteği (ADR-0056): okunan kaydın sürümü (eşzamanlılık denetimi).</summary>
public sealed record JourneyActionRequest(long? Version = null);

public sealed record CopySegmentRequest(string Code, string Name);

/// <summary>Arayüz menüsünün ve ekran denetimlerinin baktığı izin anahtarları; <c>MarketingModule.Permissions</c> ile aynı olmalıdır (mimari testle denetlenir).</summary>
/// <summary>Müşteri yolculuğu (ADR-0056). Durum sunucu tarafından yazılır; kod ve hedef türü oluşturulduktan sonra değişmez. Durum: Draft, Active, Paused, Archived. Yeniden giriş: Never, AfterExit, AfterCompletion.</summary>
public sealed record JourneyDto(
    Guid Id,
    long Version,
    string Code,
    string Name,
    string? Description,
    string Target,
    Guid SegmentId,
    string ReentryPolicy,
    string? ExitCondition,
    Guid? OwnerId,
    string Status,
    Guid? CreatedBy,
    Guid? UpdatedBy);

public sealed record SaveJourneyRequest(
    long Version = 0,
    string? Code = null,
    string? Name = null,
    string? Description = null,
    string? Target = null,
    Guid? SegmentId = null,
    string? ReentryPolicy = null,
    string? ExitCondition = null,
    Guid? OwnerId = null);

/// <summary>Yolculuk kaydı (salt okunur): bir hedefin yolculuktaki durumu. Durum: Active, Completed, Exited.</summary>
public sealed record JourneyEnrollmentDto(
    Guid Id,
    long Version,
    Guid JourneyId,
    Guid TargetId,
    string Status,
    DateTimeOffset EnteredAt,
    DateTimeOffset? ExitedAt,
    string? ExitReason,
    DateTimeOffset? SegmentLeftAt = null,
    string? LastResponseKind = null,
    DateTimeOffset? LastResponseAt = null);

public sealed record SaveJourneyEnrollmentRequest(long Version = 0);

/// <summary>Yolculuk kaydını elle çıkarma isteği (ADR-0056): okunan kaydın sürümü ve zorunlu gerekçe.</summary>
public sealed record JourneyExitReasonDto(string Reason, int Count);

public sealed record JourneySkipReasonDto(string Code, int Count);

public sealed record JourneyMessageTotalsDto(int Total, int Accepted, int Skipped, int Failed, int Unknown, IReadOnlyList<JourneySkipReasonDto> SkipReasons);

public sealed record JourneyContentRowDto(Guid ContentId, string? Subject, int Total, int Accepted, int Skipped, int Failed, int Unknown);

/// <summary>Kuralın bir adımının (okunabilir adım kimliği) bir içerikle sonucu. Adım kimliği kural düzenleyicisindeki kimliktir (ör. <c>adim2</c>).</summary>
public sealed record JourneyStepRowDto(string StepId, Guid ContentId, string? Subject, int Total, int Accepted, int Skipped, int Failed, int Unknown);

/// <summary>Yolculuk raporu (ADR-0056): yalnızca sayılar; kişi, adres ya da hedef kimliği yoktur. <c>Steps</c> yalnızca kural adımı bilinen iletileri kapsar.</summary>
public sealed record JourneyReportDto(
    Guid JourneyId, int Enrolled, int Active, int Completed, int Exited, IReadOnlyList<JourneyExitReasonDto> ExitReasons,
    JourneyMessageTotalsDto Messages, IReadOnlyList<JourneyContentRowDto> Contents, DateTimeOffset GeneratedAt, IReadOnlyList<JourneyStepRowDto>? Steps = null);

public sealed record ExitJourneyEnrollmentRequest(long? Version = null, string? Reason = null);

/// <summary>Yolculuk kaydına yanıt işareti (ADR-0056 dilim 3). Tür: Interested, Question, MeetingRequest, NotInterested, Other.</summary>
public sealed record RegisterJourneyResponseRequest(string Kind, long? Version = null);

public static class MarketingAccess
{
    public const string ModuleKey = "marketing";
    public const string SegmentsRead = "marketing.segments.read";
    public const string SegmentsWrite = "marketing.segments.write";
    public const string SegmentsPublish = "marketing.segments.publish";
    public const string JourneysPublish = "marketing.journeys.publish";
    public const string CampaignTasksRead = "marketing.campaign-tasks.read";
    public const string CampaignTasksWrite = "marketing.campaign-tasks.write";
    public const string CampaignActivitiesRead = "marketing.campaign-activities.read";
    public const string CampaignActivitiesWrite = "marketing.campaign-activities.write";
    public const string RecipientsRead = "marketing.recipients.read";
    public const string CampaignsRead = "marketing.campaigns.read";
    public const string FinancialsRead = "marketing.financials.read";
    public const string CampaignsWrite = "marketing.campaigns.write";
    public const string CampaignsAudience = "marketing.campaigns.audience";
    public const string CampaignsApprove = "marketing.campaigns.approve";
    public const string CampaignsSend = "marketing.campaigns.send";
    public const string ResponsesRead = "marketing.responses.read";
    public const string ResponsesWrite = "marketing.responses.write";
    public const string ReportsRead = "marketing.reports.read";
    public const string JourneysRead = "marketing.journeys.read";
    public const string JourneysWrite = "marketing.journeys.write";
}

/// <summary>Müşteri zaman çizelgesindeki pazarlama satırı türleri (ADR-0053); satırın kayıt kimliği kampanya kimliğidir. İzin anahtarı değildir.</summary>
public static class MarketingTimelineKeys
{
    public const string Delivery = "marketing.campaign-delivery";

    public const string Response = "marketing.campaign-response";
}

/// <summary>Kampanya etkinliğini CRM aktivitelerine dağıtma sonucu (dilim 6b). Atlanan: dondurulmuş hedef kitlede uygun olmayan (elenen/çözülemeyen) satırlar.</summary>
public sealed record DistributeResult(
    int Created, int AlreadyExisted, int Skipped, int Failed, IReadOnlyList<string> Errors, DateTimeOffset SnapshotTakenAt,
    IReadOnlyDictionary<string, int>? SkippedByReason = null);

/// <summary>
/// Segment hedeflerini hızlı kampanya için çözme sonucu. <paramref name="Target"/>: company, contact ya da lead. Kimlikler segment hedef kimlikleridir (firma ve kişide
/// ortak kayıt kimliği). Hedef sayısı <paramref name="Limit"/>'i aşarsa <paramref name="TooMany"/> doludur ve liste boş döner.
/// </summary>
public sealed record ResolveTargetsResult(string Target, IReadOnlyList<Guid> Targets, bool TooMany, int Limit);
