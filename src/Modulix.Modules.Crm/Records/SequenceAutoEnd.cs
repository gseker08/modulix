using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Hedef kayıt kapanınca (müşteri adayı elendi/dönüştü; fırsat kazanıldı/kaybedildi/iptal) etkin sıra bağlantısını bitirir
/// (neden = kapanış durumu), kayıt silinince bağlantıları kaldırır. Değişiklikler kaydın kendi işleminde kalır (OpportunityLineTotals kalıbı).
/// </summary>
internal static class SequenceAutoEnd
{
    public static async Task EndAsync(IModuleData data, string targetType, Guid targetId, string status, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool lead = targetType == SalesSequenceTarget.Lead;
        var active = await data.Set<SalesSequenceEnrollment>()
            .Where(e => e.Status == SequenceEnrollmentStatus.Active && (lead ? e.LeadId == targetId : e.OpportunityId == targetId))
            .ToListAsync(cancellationToken);
        foreach (var enrollment in active)
        {
            enrollment.Status = SequenceEnrollmentStatus.Ended;
            enrollment.EndReason = status;
            enrollment.EndedAt = now;
            enrollment.CurrentDueAt = null;
            enrollment.Touch();
        }
    }

    public static async Task RemoveAsync(IModuleData data, string targetType, Guid targetId, CancellationToken cancellationToken)
    {
        bool lead = targetType == SalesSequenceTarget.Lead;
        var enrollments = await data.Set<SalesSequenceEnrollment>()
            .Where(e => lead ? e.LeadId == targetId : e.OpportunityId == targetId).ToListAsync(cancellationToken);
        if (enrollments.Count == 0)
        {
            return;
        }

        // Adımdan doğan aktiviteler kalır (geçmiş korunur); yalnızca silinen bağlantıya işaretleri kalkar.
        var ids = enrollments.Select(e => (Guid?)e.Id).ToList();
        foreach (var activity in await data.Set<Activity>().Where(a => ids.Contains(a.SequenceEnrollmentId)).ToListAsync(cancellationToken))
        {
            activity.SequenceEnrollmentId = null;
            activity.SequenceStepPosition = null;
        }

        data.Set<SalesSequenceEnrollment>().RemoveRange(enrollments);
    }
}
