using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Sequences;

/// <summary>Sıra olaylarının nedeni (denetim kaydı ve olay).</summary>
public static class SequenceEventReasons
{
    public const string Completed = "sequence.step-completed";
    public const string Skipped = "sequence.step-skipped";
    public const string Snoozed = "sequence.snoozed";
}

/// <summary>İlerletme sonucu: bağlantının yeni hali ve (yalnız tamamlamada) oluşan aktivite.</summary>
public sealed record SequenceAdvance(RecordData Enrollment, RecordData? Activity);

/// <summary>
/// Satış sırası ilerletme eylemleri. Her eylem kayıt boru hattından geçer (izin, veri kapsamı, denetim, olay): bağlantı durumu kapısı
/// (<c>SequenceWorkflowGate</c>) yalnızca bu serviste açılır. Tamamla aynı işlemde tamamlanmış aktivite açar (adım türüne göre, kaydın sahibine,
/// kayda bağlı); atla aktivite açmaz; ertele yalnızca vadeyi öteler. Eşzamanlı çift tamamlamayı sürüm denetimi ve
/// (bağlantı, adım) benzersiz dizini reddeder (409).
/// </summary>
public interface ISequenceWorkflow
{
    Task<RecordResult<SequenceAdvance>> CompleteAsync(Guid id, string? outcome, string? notes, long version, CancellationToken cancellationToken);

    Task<RecordResult<SequenceAdvance>> SkipAsync(Guid id, string? reason, long version, CancellationToken cancellationToken);

    /// <summary>Vadeyi bugünden değil mevcut vadeden <paramref name="days"/> gün öteler (1..14).</summary>
    Task<RecordResult<RecordData>> SnoozeAsync(Guid id, int days, long version, CancellationToken cancellationToken);
}

internal sealed class SequenceWorkflow(
    IRecordPipeline pipeline, SequenceWorkflowGate gate, ActivityWorkflowGate activityGate, SequenceProgress progress, TimeProvider time) : ISequenceWorkflow
{
    private const string EnrollmentKey = CrmModule.Entities.SalesSequenceEnrollment;
    private const int ReasonMaxLength = 500;

    public async Task<RecordResult<SequenceAdvance>> CompleteAsync(Guid id, string? outcome, string? notes, long version, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.Error is { } error)
        {
            return RecordResult<SequenceAdvance>.Fail(error);
        }

        var state = loaded.State!;
        var step = state.Current;
        if (step is null)
        {
            return Invalid<SequenceAdvance>("currentPosition", CrmMessages.Sequence.StepMissing);
        }

        string? resolved = null;
        if (step.Kind == SalesSequenceStepKind.Call)
        {
            resolved = string.IsNullOrWhiteSpace(outcome) ? null : outcome.Trim();
            if (resolved is null && step.RequireOutcome)
            {
                return Invalid<SequenceAdvance>("outcome", CrmMessages.Sequence.OutcomeRequired);
            }

            resolved ??= CrmModule.ActivityOutcomes.Reached;
            if (resolved is not (CrmModule.ActivityOutcomes.Reached or CrmModule.ActivityOutcomes.NoAnswer))
            {
                return Invalid<SequenceAdvance>("outcome", CrmMessages.Activity.OutcomeOneOf($"{CrmModule.ActivityOutcomes.Reached}, {CrmModule.ActivityOutcomes.NoAnswer}"));
            }
        }
        else if (step.Kind == SalesSequenceStepKind.Email)
        {
            resolved = CrmModule.ActivityOutcomes.Sent;
        }

        DateTimeOffset now = time.GetUtcNow();
        return await pipeline.RunAtomicAsync(async ct =>
        {
            var moved = await AdvanceAsync(state, version, SequenceEventReasons.Completed, ct);
            if (!moved.IsSuccess)
            {
                return RecordResult<SequenceAdvance>.Fail(moved.Error!);
            }

            var values = new JsonObject
            {
                ["type"] = step.Kind switch
                {
                    SalesSequenceStepKind.Call => "Call",
                    SalesSequenceStepKind.Email => "Email",
                    _ => "Task",
                },
                ["subject"] = step.Title,
                ["notes"] = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                ["completedAt"] = now.ToString("O", CultureInfo.InvariantCulture),
                ["outcome"] = resolved,
                ["sequenceEnrollmentId"] = state.EnrollmentId.ToString(),
                ["sequenceStepPosition"] = step.Position,
            };
            if (state.LeadId is { } leadId)
            {
                values["leadId"] = leadId.ToString();
            }

            if (state.OpportunityId is { } opportunityId)
            {
                values["opportunityId"] = opportunityId.ToString();
            }

            if (state.TargetOwnerId is { } owner)
            {
                values["ownerId"] = owner.ToString();
            }

            RecordResult<RecordData> activity;
            using (activityGate.Open(CrmModule.Permissions.ActivitiesWrite))
            {
                activity = await pipeline.CreateAsync(
                    new RecordCommand(CrmModule.Entities.Activity, null, values) { Reason = SequenceEventReasons.Completed }, ct);
            }

            return activity.IsSuccess
                ? RecordResult<SequenceAdvance>.Ok(new SequenceAdvance(moved.Value!, activity.Value))
                : RecordResult<SequenceAdvance>.Fail(activity.Error!);
        }, cancellationToken);
    }

    public async Task<RecordResult<SequenceAdvance>> SkipAsync(Guid id, string? reason, long version, CancellationToken cancellationToken)
    {
        if (reason is { Length: > ReasonMaxLength })
        {
            return Invalid<SequenceAdvance>("reason", ServerMessages.Validation.MaxLength(ReasonMaxLength));
        }

        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.Error is { } error)
        {
            return RecordResult<SequenceAdvance>.Fail(error);
        }

        var moved = await pipeline.RunAtomicAsync(ct => AdvanceAsync(loaded.State!, version, SequenceEventReasons.Skipped, ct), cancellationToken);
        return moved.IsSuccess
            ? RecordResult<SequenceAdvance>.Ok(new SequenceAdvance(moved.Value!, null))
            : RecordResult<SequenceAdvance>.Fail(moved.Error!);
    }

    public async Task<RecordResult<RecordData>> SnoozeAsync(Guid id, int days, long version, CancellationToken cancellationToken)
    {
        if (days < 1 || days > SequenceRules.MaxSnoozeDays)
        {
            return Invalid<RecordData>("days", CrmMessages.Sequence.SnoozeRange(SequenceRules.MaxSnoozeDays));
        }

        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.Error is { } error)
        {
            return RecordResult<RecordData>.Fail(error);
        }

        var enrollment = loaded.Enrollment!;
        DateOnly today = Today();
        DateOnly baseDate = DateOnly.TryParse(enrollment.Values["currentDueAt"]?.GetValue<string>(), CultureInfo.InvariantCulture, out var due) && due > today ? due : today;
        var values = new JsonObject { ["currentDueAt"] = baseDate.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        return await UpdateAsync(id, version, SequenceEventReasons.Snoozed, values, cancellationToken);
    }

    // Bağlantıyı boru hattından okur (izin + kapsam) ve ilerleme durumunu yükler; yalnız etkin bağlantı ilerler.
    private async Task<(RecordData? Enrollment, SequenceProgressState? State, RecordError? Error)> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var read = await pipeline.GetAsync(new RecordRef(EnrollmentKey, id), cancellationToken);
        if (!read.IsSuccess)
        {
            return (null, null, read.Error);
        }

        var state = await progress.LoadAsync(id, cancellationToken);
        if (state is null)
        {
            return (null, null, new RecordError(RecordErrorCode.NotFound, ServerMessages.Record.NotFound));
        }

        if (state.Status != SequenceEnrollmentStatus.Active)
        {
            return (null, null, new RecordError(RecordErrorCode.Conflict, CrmMessages.Sequence.NotActive));
        }

        return (read.Value, state, null);
    }

    // Sonraki adıma geçiş: son adımsa bağlantı tamamlanır (bitiş alanlarını mağaza yazar), değilse vade sonraki adımın bekleme gününe göre kurulur.
    private Task<RecordResult<RecordData>> AdvanceAsync(SequenceProgressState state, long version, string reason, CancellationToken cancellationToken)
    {
        var values = new JsonObject();
        if (state.Next is { } next)
        {
            values["currentPosition"] = next.Position;
            values["currentDueAt"] = SequenceSchedule.Due(Today(), next.WaitDays, state.DayMode).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        else
        {
            values["status"] = SequenceEnrollmentStatus.Completed;
        }

        return UpdateAsync(state.EnrollmentId, version, reason, values, cancellationToken);
    }

    private async Task<RecordResult<RecordData>> UpdateAsync(Guid id, long version, string reason, JsonObject values, CancellationToken cancellationToken)
    {
        using var open = gate.Open();
        return await pipeline.UpdateAsync(new RecordCommand(EnrollmentKey, id, values, version) { Reason = reason }, cancellationToken);
    }

    // Vade günü UTC takvim gününe göre hesaplanır (bağlama ile aynı; tenant saat dilimi yoktur).
    private DateOnly Today() => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    private static RecordResult<T> Invalid<T>(string field, ServerMessage message) =>
        RecordResult<T>.Fail(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]);
}
