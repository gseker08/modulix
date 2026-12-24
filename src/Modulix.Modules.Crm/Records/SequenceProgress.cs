using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Sıra adımının iş akışı için özeti.</summary>
internal sealed record SequenceStepInfo(int Position, string Kind, string Title, string? Instructions, int WaitDays, bool RequireOutcome, Guid? EmailTemplateId);

/// <summary>
/// Bağlantının ilerleme durumu: bağlantı, sıra, mevcut ve sonraki adım ile hedef kaydın sahibi. Yalnızca okur; yazma kayıt boru
/// hattıyla yapılır (<c>SequenceWorkflow</c>).
/// </summary>
internal sealed record SequenceProgressState(
    Guid EnrollmentId, long Version, string Status, Guid SequenceId, string SequenceName, string DayMode, Guid? LeadId, Guid? OpportunityId,
    int CurrentPosition, int TotalSteps, SequenceStepInfo? Current, SequenceStepInfo? Next, Guid? TargetOwnerId);

/// <summary>Kayıt kartı ve iş listesi için bağlantı özeti: sıra adı, hedef adı ve mevcut adım.</summary>
internal sealed record SequenceEnrollmentSummary(
    Guid EnrollmentId, string SequenceName, string TargetName, int TotalSteps, SequenceStepInfo? Current);

/// <summary>
/// Satış sırası ilerleme okuyucusu (veri erişimi yalnızca Records klasöründedir). Çağıran, bağlantıyı önce kayıt boru hattından
/// okuyarak izin ve veri kapsamını doğrulamış olmalıdır; bu sınıf yetki denetimi yapmaz.
/// </summary>
internal sealed class SequenceProgress(IModuleData data)
{
    public async Task<SequenceProgressState?> LoadAsync(Guid enrollmentId, CancellationToken cancellationToken)
    {
        var enrollment = await data.Set<SalesSequenceEnrollment>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == enrollmentId, cancellationToken);
        if (enrollment is null)
        {
            return null;
        }

        var sequence = await data.Set<SalesSequence>().AsNoTracking().SingleAsync(s => s.Id == enrollment.SequenceId, cancellationToken);
        var steps = await data.Set<SalesSequenceStep>().AsNoTracking().Where(s => s.SequenceId == sequence.Id).OrderBy(s => s.Position).ToListAsync(cancellationToken);
        var current = steps.FirstOrDefault(s => s.Position == enrollment.CurrentPosition);
        var next = steps.FirstOrDefault(s => s.Position > enrollment.CurrentPosition);

        Guid? owner = enrollment.LeadId is { } leadId
            ? await data.Set<Lead>().AsNoTracking().Where(l => l.Id == leadId).Select(l => l.OwnerId).SingleOrDefaultAsync(cancellationToken)
            : await data.Set<Opportunity>().AsNoTracking().Where(o => o.Id == enrollment.OpportunityId).Select(o => o.OwnerId).SingleOrDefaultAsync(cancellationToken);

        return new SequenceProgressState(
            enrollment.Id, enrollment.Version, enrollment.Status, sequence.Id, sequence.Name, sequence.DayMode, enrollment.LeadId, enrollment.OpportunityId,
            enrollment.CurrentPosition, steps.Count, Info(current), Info(next), owner);
    }

    /// <summary>Verilen bağlantıların özetleri (sıra adı, hedef adı, mevcut adım); kimlik kümesi çağıranca zaten yetkilendirilmiştir.</summary>
    public async Task<IReadOnlyDictionary<Guid, SequenceEnrollmentSummary>> SummarizeAsync(
        IReadOnlyCollection<Guid> enrollmentIds, CancellationToken cancellationToken)
    {
        if (enrollmentIds.Count == 0)
        {
            return new Dictionary<Guid, SequenceEnrollmentSummary>();
        }

        var enrollments = await data.Set<SalesSequenceEnrollment>().AsNoTracking().Where(e => enrollmentIds.Contains(e.Id)).ToListAsync(cancellationToken);
        var sequenceIds = enrollments.Select(e => e.SequenceId).Distinct().ToList();
        var sequences = await data.Set<SalesSequence>().AsNoTracking().Where(s => sequenceIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
        var steps = (await data.Set<SalesSequenceStep>().AsNoTracking().Where(s => sequenceIds.Contains(s.SequenceId)).ToListAsync(cancellationToken))
            .GroupBy(s => s.SequenceId).ToDictionary(g => g.Key, g => g.ToList());
        var leadIds = enrollments.Where(e => e.LeadId != null).Select(e => e.LeadId!.Value).ToList();
        var opportunityIds = enrollments.Where(e => e.OpportunityId != null).Select(e => e.OpportunityId!.Value).ToList();
        var leads = await data.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id))
            .Select(l => new { l.Id, l.FirstName, l.LastName, l.Subject, l.CompanyName }).ToDictionaryAsync(l => l.Id, cancellationToken);
        var opportunities = await data.Set<Opportunity>().AsNoTracking().Where(o => opportunityIds.Contains(o.Id))
            .Select(o => new { o.Id, o.Title }).ToDictionaryAsync(o => o.Id, cancellationToken);

        var result = new Dictionary<Guid, SequenceEnrollmentSummary>();
        foreach (var enrollment in enrollments)
        {
            var list = steps.GetValueOrDefault(enrollment.SequenceId) ?? [];
            string target;
            if (enrollment.LeadId is { } leadId && leads.TryGetValue(leadId, out var lead))
            {
                string person = string.Join(' ', new[] { lead.FirstName, lead.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                target = person.Length > 0 ? person : !string.IsNullOrWhiteSpace(lead.Subject) ? lead.Subject : lead.CompanyName ?? string.Empty;
            }
            else
            {
                target = enrollment.OpportunityId is { } opportunityId && opportunities.TryGetValue(opportunityId, out var opportunity) ? opportunity.Title : string.Empty;
            }

            result[enrollment.Id] = new SequenceEnrollmentSummary(
                enrollment.Id, sequences.TryGetValue(enrollment.SequenceId, out var sequence) ? sequence.Name : string.Empty, target, list.Count,
                Info(list.FirstOrDefault(s => s.Position == enrollment.CurrentPosition)));
        }

        return result;
    }

    private static SequenceStepInfo? Info(SalesSequenceStep? step) =>
        step is null ? null : new SequenceStepInfo(step.Position, step.Kind, step.Title, step.Instructions, step.WaitDays, step.RequireOutcome, step.EmailTemplateId);
}
