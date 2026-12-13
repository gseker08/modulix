using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Sequences;

/// <summary>Satış sırası doğrulama kuralları (saf): adım biçimi ve erteleme sınırı. İletiler <see cref="CrmMessages.Sequence"/>'tadır.</summary>
public static class SequenceRules
{
    /// <summary>Ertele en fazla bugünden bu kadar gün sonrasına olabilir.</summary>
    public const int MaxSnoozeDays = 14;

    /// <summary>Adım alanı hatası (alan adı, ileti); geçerliyse boş.</summary>
    internal static IReadOnlyList<(string Field, ServerMessage Message)> ValidateStep(string kind, int waitDays, bool requireOutcome)
    {
        var errors = new List<(string, ServerMessage)>();
        if (waitDays < 0 || waitDays > SalesSequenceStep.MaxWaitDays)
        {
            errors.Add(("waitDays", CrmMessages.Sequence.WaitDaysRange(SalesSequenceStep.MaxWaitDays)));
        }

        if (requireOutcome && kind != SalesSequenceStepKind.Call)
        {
            errors.Add(("requireOutcome", CrmMessages.Sequence.OutcomeOnlyForCall));
        }

        return errors;
    }

    /// <summary>Erteleme tarihi bugünden geçmiş olamaz ve en fazla <see cref="MaxSnoozeDays"/> gün sonrası olabilir.</summary>
    public static bool IsValidSnooze(DateOnly today, DateOnly until) => until >= today && until <= today.AddDays(MaxSnoozeDays);

    /// <summary>Kapanışa geçen kaydın bağlantısı için bitiş nedeni anahtarı (Lead ya da fırsat durumu).</summary>
    public static bool ClosesEnrollment(string targetType, string status) => targetType == SalesSequenceTarget.Lead
        ? !LeadStatus.IsOpen(status)
        : OpportunityStatus.IsClosed(status);
}
