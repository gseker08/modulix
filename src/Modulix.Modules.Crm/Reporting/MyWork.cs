using System.Globalization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Reporting;

public sealed record MyWorkStep(int Position, int Total, string Kind, string Title, string? Instructions, bool RequireOutcome, Guid? EmailTemplateId);

public sealed record MyWorkItem(
    Guid EnrollmentId, long Version, string SequenceName, string TargetType, Guid TargetId, string TargetName, MyWorkStep Step, DateOnly DueOn);

/// <summary>"İş listem": gruplar vade gününe göre (gecikmiş, bugün, yarın, sonrası); tutar içermez.</summary>
public sealed record MyWorkResult(
    DateOnly Today, bool LeadsAvailable, bool OpportunitiesAvailable,
    IReadOnlyList<MyWorkItem> Overdue, IReadOnlyList<MyWorkItem> DueToday, IReadOnlyList<MyWorkItem> Tomorrow, IReadOnlyList<MyWorkItem> Later);

/// <summary>Kayıt kartı paneli: bağlantının sıra adı ve sıradaki adımı.</summary>
public sealed record EnrollmentStepSummary(Guid EnrollmentId, long Version, string Status, string SequenceName, DateOnly? DueOn, MyWorkStep? Step);

public interface IMyWork
{
    Task<RecordResult<MyWorkResult>> BuildAsync(CancellationToken cancellationToken);

    /// <summary>Bağlantının "Sıradaki adım" özeti; bağlantıyı çağıran göremiyorsa "bulunamadı".</summary>
    Task<RecordResult<EnrollmentStepSummary>> SummaryAsync(Guid enrollmentId, CancellationToken cancellationToken);
}

/// <summary>
/// "İş listem" (<see cref="MyDay"/> kalıbı): yalnızca oturumdaki kullanıcının sahibi olduğu müşteri adayı ve fırsatların etkin sıra bağlantıları okunur
/// (<c>ownerId=me</c>); okuma kayıt boru hattından geçtiğinden izin (müşteri adayı bölümü leads.read, fırsat bölümü opportunities.read) ve veri kapsamı
/// uygulanır. Adım ve ad zenginleştirmesi yalnızca bu yetkili kimlik kümesi için yapılır.
/// </summary>
internal sealed class MyWork(IRecordPipeline pipeline, SequenceProgress progress, ICurrentAccess access, TimeProvider time) : IMyWork
{
    private const int MaxPages = 5;

    public async Task<RecordResult<MyWorkResult>> BuildAsync(CancellationToken cancellationToken)
    {
        DateOnly today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        bool leads = await access.HasPermissionAsync(CrmModule.Permissions.LeadsRead, cancellationToken);
        bool opportunities = await access.HasPermissionAsync(CrmModule.Permissions.OpportunitiesRead, cancellationToken);

        var rows = new List<RecordData>();
        if (leads || opportunities)
        {
            var filters = new Dictionary<string, string> { ["status"] = SequenceEnrollmentStatus.Active, ["ownerId"] = "me" };
            for (int page = 1; page <= MaxPages; page++)
            {
                var result = await pipeline.QueryAsync(
                    new RecordQuery(CrmModule.Entities.SalesSequenceEnrollment, page, RecordQuery.MaxPageSize, null, filters), cancellationToken);
                if (!result.IsSuccess)
                {
                    return RecordResult<MyWorkResult>.Fail(result.Error!);
                }

                rows.AddRange(result.Value!.Items);
                if (rows.Count >= result.Value.TotalCount)
                {
                    break;
                }
            }
        }

        var summaries = await progress.SummarizeAsync([.. rows.Select(r => r.Id)], cancellationToken);
        var items = new List<MyWorkItem>();
        foreach (var row in rows)
        {
            if (!summaries.TryGetValue(row.Id, out var summary) || summary.Current is not { } step || DueOn(row) is not { } due)
            {
                continue;
            }

            bool isLead = Guid.TryParse(row.Values["leadId"]?.GetValue<string>(), out var leadId);
            Guid targetId = isLead ? leadId : Guid.TryParse(row.Values["opportunityId"]?.GetValue<string>(), out var opportunityId) ? opportunityId : Guid.Empty;
            items.Add(new MyWorkItem(
                row.Id, row.Version, summary.SequenceName, isLead ? SalesSequenceTarget.Lead : SalesSequenceTarget.Opportunity, targetId, summary.TargetName,
                ToStep(step, summary.TotalSteps), due));
        }

        var ordered = items.OrderBy(i => i.DueOn).ThenBy(i => i.TargetName, StringComparer.CurrentCulture).ToList();
        return RecordResult<MyWorkResult>.Ok(new MyWorkResult(
            today, leads, opportunities,
            [.. ordered.Where(i => i.DueOn < today)],
            [.. ordered.Where(i => i.DueOn == today)],
            [.. ordered.Where(i => i.DueOn == today.AddDays(1))],
            [.. ordered.Where(i => i.DueOn > today.AddDays(1))]));
    }

    public async Task<RecordResult<EnrollmentStepSummary>> SummaryAsync(Guid enrollmentId, CancellationToken cancellationToken)
    {
        var read = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.SalesSequenceEnrollment, enrollmentId), cancellationToken);
        if (!read.IsSuccess)
        {
            return RecordResult<EnrollmentStepSummary>.Fail(read.Error!);
        }

        var summaries = await progress.SummarizeAsync([enrollmentId], cancellationToken);
        if (!summaries.TryGetValue(enrollmentId, out var summary))
        {
            return RecordResult<EnrollmentStepSummary>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        string status = read.Value!.Values["status"]?.GetValue<string>() ?? string.Empty;
        bool active = status == SequenceEnrollmentStatus.Active;
        return RecordResult<EnrollmentStepSummary>.Ok(new EnrollmentStepSummary(
            enrollmentId, read.Value.Version, status, summary.SequenceName, active ? DueOn(read.Value) : null,
            active && summary.Current is { } step ? ToStep(step, summary.TotalSteps) : null));
    }

    private static DateOnly? DueOn(RecordData row) =>
        DateOnly.TryParseExact(row.Values["currentDueAt"]?.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) ? due : null;

    private static MyWorkStep ToStep(SequenceStepInfo step, int total) =>
        new(step.Position, total, step.Kind, step.Title, step.Instructions, step.RequireOutcome, step.EmailTemplateId);
}
