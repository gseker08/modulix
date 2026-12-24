using System.Globalization;
using System.Net.Mail;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Shared.Access;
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
public sealed record SequenceAdvance(RecordData Enrollment, RecordData? Activity, bool? EmailQueued = null);

/// <summary>Kullanıcının düzenlediği e-posta içeriği.</summary>
public sealed record SequenceEmailContent(string? Subject, string? BodyHtml, string? Language, IReadOnlyCollection<Guid>? AttachmentIds);

/// <summary>Gönderim hazırlığı: adımın şablonu, hedef kayıt ve çözülen alıcı.</summary>
public sealed record SequenceEmailDraft(Guid TemplateId, Guid RecordId, string? RecipientEmail, string? RecipientName)
{
    /// <summary>Alıcının iletişim tercihi karar kodu; adres yoksa ya da kullanıcının görme izni yoksa (bilinmiyor dışında) boş.</summary>
    public string? ConsentCode { get; init; }

    public bool ConsentBlocked { get; init; }

    /// <summary>Ret bağlantısı üretilebiliyor mu; üretilemiyorsa gönderim yapılmaz.</summary>
    public bool LinkAvailable { get; init; }
}

/// <summary>
/// Satış sırası ilerletme eylemleri. Her eylem kayıt boru hattından geçer (izin, veri kapsamı, denetim, olay): bağlantı durumu kapısı
/// (<c>SequenceWorkflowGate</c>) yalnızca bu serviste açılır. Tamamla aynı işlemde tamamlanmış aktivite açar (adım türüne göre, kaydın sahibine,
/// kayda bağlı); atla aktivite açmaz; ertele yalnızca vadeyi öteler. Eşzamanlı çift tamamlamayı sürüm denetimi ve
/// (bağlantı, adım) benzersiz dizini reddeder (409).
/// </summary>
public interface ISequenceWorkflow
{
    Task<RecordResult<SequenceAdvance>> CompleteAsync(Guid id, string? outcome, string? notes, long version, CancellationToken cancellationToken);

    /// <summary>
    /// Şablonlu e-posta adımını tamamlar ve e-postayı kayıttaki adrese kuyruğa yazar. İlerleme onaylandıktan sonra kuyruğa yazılır;
    /// kuyruk hatasında adım tamamlanmış kalır ve sonuç bunu bildirir. Alıcının açık pazarlama e-postası izni yoksa ya da adres engelliyse
    /// hiçbir şey yazılmadan reddedilir; iletinin sonuna ret bağlantısı eklenir.
    /// </summary>
    Task<RecordResult<SequenceAdvance>> SendEmailAsync(Guid id, SequenceEmailContent content, long version, CancellationToken cancellationToken);

    Task<RecordResult<SequenceEmailDraft>> EmailDraftAsync(Guid id, CancellationToken cancellationToken);

    Task<RecordResult<SequenceAdvance>> SkipAsync(Guid id, string? reason, long version, CancellationToken cancellationToken);

    /// <summary>Vadeyi bugünden değil mevcut vadeden <paramref name="days"/> gün öteler (1..14).</summary>
    Task<RecordResult<RecordData>> SnoozeAsync(Guid id, int days, long version, CancellationToken cancellationToken);
}

internal sealed class SequenceWorkflow(
    IRecordPipeline pipeline, SequenceWorkflowGate gate, ActivityWorkflowGate activityGate, SequenceProgress progress, TimeProvider time,
    SequenceEmailRecipients recipients, IEmailComposer composer, IEmailQueue emails, ICommunicationPreferences preferences,
    IUnsubscribeLinks unsubscribe, ITextCatalog texts, ICurrentAccess access, ILogger<SequenceWorkflow> log) : ISequenceWorkflow
{
    private const string EnrollmentKey = CrmModule.Entities.SalesSequenceEnrollment;
    private const int ReasonMaxLength = 500;
    private const int RecipientAddressMaxLength = 320;
    private const int RecipientNameMaxLength = 200;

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

        return await RecordStepAsync(state, step, version, resolved, step.Title, notes, cancellationToken);
    }

    public async Task<RecordResult<SequenceEmailDraft>> EmailDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.Error is { } error)
        {
            return RecordResult<SequenceEmailDraft>.Fail(error);
        }

        var state = loaded.State!;
        if (state.Current is not { Kind: SalesSequenceStepKind.Email, EmailTemplateId: { } templateId })
        {
            return Invalid<SequenceEmailDraft>("currentPosition", CrmMessages.Sequence.NoTemplateStep);
        }

        var recipient = await recipients.ResolveAsync(state.LeadId, state.OpportunityId, cancellationToken);
        if (!recipient.IsSuccess)
        {
            return RecordResult<SequenceEmailDraft>.Fail(recipient.Error!);
        }

        // Karar yalnız bilgi içindir; gönderim anında yeniden verilir.
        CommunicationDecision? decision = recipient.Value!.Email is { } address && IsAddress(address)
            ? await EvaluateAsync(address, cancellationToken)
            : null;
        // İzin, ret ve engel nedeni iletişim kaydıdır: okuma izni yoksa yalnız "bilinmiyor" kodu döner.
        string? code = decision?.Code;
        if (code is not null && code != CommunicationCodes.Unknown
            && !await access.HasPermissionAsync(CoreAccess.ReadCommunication, cancellationToken))
        {
            code = null;
        }

        return RecordResult<SequenceEmailDraft>.Ok(new SequenceEmailDraft(
            templateId, state.LeadId ?? state.OpportunityId!.Value, recipient.Value.Email, recipient.Value.Name)
        {
            ConsentCode = code,
            ConsentBlocked = decision is not null && !SequenceEmailConsentRules.Allows(decision),
            LinkAvailable = unsubscribe.IsAvailable,
        });
    }

    public async Task<RecordResult<SequenceAdvance>> SendEmailAsync(
        Guid id, SequenceEmailContent content, long version, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.Error is { } error)
        {
            return RecordResult<SequenceAdvance>.Fail(error);
        }

        var state = loaded.State!;
        // Eski sürümle yinelenen istek adım denetimine düşmeden çakışma sayılır (ikinci e-posta gitmez).
        if (state.Version != version)
        {
            return RecordResult<SequenceAdvance>.Fail(RecordErrorCode.Conflict, CrmMessages.Sequence.VersionChanged);
        }

        if (state.Current is not { Kind: SalesSequenceStepKind.Email, EmailTemplateId: { } templateId } step)
        {
            return Invalid<SequenceAdvance>("currentPosition", CrmMessages.Sequence.NoTemplateStep);
        }

        var recipient = await recipients.ResolveAsync(state.LeadId, state.OpportunityId, cancellationToken);
        if (!recipient.IsSuccess)
        {
            return RecordResult<SequenceAdvance>.Fail(recipient.Error!);
        }

        // Kuyruğun reddedeceği adres hiçbir şey yazılmadan burada reddedilir.
        if (recipient.Value!.Email is not { } to || !IsAddress(to))
        {
            return Invalid<SequenceAdvance>("recipientEmail", CrmMessages.Sequence.NoRecipient);
        }

        string? toName = CleanName(recipient.Value.Name);

        string entityKey = state.LeadId is null ? CrmModule.Entities.Opportunity : CrmModule.Entities.Lead;
        var composed = await composer.ComposeAsync(
            new ComposedEmailInput(templateId, entityKey, content.Subject, content.BodyHtml, content.Language, content.AttachmentIds), cancellationToken);
        if (!composed.IsSuccess)
        {
            return RecordResult<SequenceAdvance>.Fail(composed.Error!);
        }

        var email = composed.Value!;
        string subject = email.Subject.Length > Activity.SubjectMaxLength ? email.Subject[..Activity.SubjectMaxLength] : email.Subject;
        string reference = $"crm.sequence-step:{state.EnrollmentId:N}:{step.Position}";
        string htmlBody = email.BodyHtml;
        string textBody = email.TextBody;
        // Sıra önemlidir: önce adım kaydedilir (hedefi yazma izni ve sürüm denetimi), tercih kararı ondan sonra okunur; böylece yazamayan
        // kullanıcı alıcının izin durumunu yanıttan öğrenemez ve karar kayıtla aynı işlemde verilir. Başarısız sonuç işlemi geri alır:
        // reddedilen ya da çakışan istekte adım, aktivite ve belirteç kalmaz.
        var advanced = await pipeline.RunAtomicAsync(async ct =>
        {
            var recorded = await RecordStepAsync(state, step, version, CrmModule.ActivityOutcomes.Sent, subject, null, ct);
            if (!recorded.IsSuccess)
            {
                return recorded;
            }

            if (!SequenceEmailConsentRules.Allows(await EvaluateAsync(to, ct)))
            {
                return Invalid<SequenceAdvance>("recipientEmail", CrmMessages.Sequence.ConsentBlocked);
            }

            if (!unsubscribe.IsAvailable)
            {
                return Invalid<SequenceAdvance>("recipientEmail", CrmMessages.Sequence.UnsubscribeUnavailable);
            }

            var link = await unsubscribe.IssueAsync(CommunicationChannel.Email, to, reference, ct);
            if (link is null)
            {
                return Invalid<SequenceAdvance>("recipientEmail", CrmMessages.Sequence.UnsubscribeUnavailable);
            }

            (htmlBody, textBody) = SequenceEmailConsentRules.AppendFooter(
                email.BodyHtml, email.TextBody, texts.Get(email.Language, "crm.sequences.email.unsubscribeFooter"), link.PageUrl);
            return htmlBody.Length > SequenceEmailConsentRules.BodyMaxLength || textBody.Length > SequenceEmailConsentRules.BodyMaxLength
                ? Invalid<SequenceAdvance>("bodyHtml", CrmMessages.Sequence.BodyTooLong)
                : recorded;
        }, cancellationToken);
        if (!advanced.IsSuccess)
        {
            return advanced;
        }

        bool queued = true;
        try
        {
            emails.Enqueue(new EmailMessage(to, email.Subject, htmlBody)
            {
                ToName = toName,
                TextBody = textBody,
                Language = email.Language,
                AttachmentIds = email.AttachmentIds,
                Reference = reference,
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.LogWarning(exception, "Satış sırası bağlantısı {EnrollmentId} e-postası kuyruğa yazılamadı.", state.EnrollmentId);
            queued = false;
        }

        return RecordResult<SequenceAdvance>.Ok(advanced.Value! with { EmailQueued = queued });
    }

    // Sıra e-postası pazarlama amaçlı sayılır; karar her istekte güncel kayıttan okunur.
    private Task<CommunicationDecision> EvaluateAsync(string address, CancellationToken cancellationToken) =>
        preferences.EvaluateAsync(CommunicationChannel.Email, CommunicationPurpose.Marketing, address, cancellationToken);

    // Kuyruk yalnız çıplak adresi kabul eder ("Ad <adres>" biçimi değil).
    private static bool IsAddress(string address) =>
        address.Length <= RecipientAddressMaxLength && MailAddress.TryCreate(address, out var parsed) && parsed.Address == address;

    // Alıcı adı kuyrukta tek satır ve sınırlı uzunluktadır.
    private static string? CleanName(string? name)
    {
        if (name is null)
        {
            return null;
        }

        string line = name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return line.Length > RecipientNameMaxLength ? line[..RecipientNameMaxLength].TrimEnd() : line;
    }

    // İlerleme ve tamamlanmış aktivite tek işlemde yazılır.
    private async Task<RecordResult<SequenceAdvance>> RecordStepAsync(
        SequenceProgressState state, SequenceStepInfo step, long version, string? resolved, string subject, string? notes,
        CancellationToken cancellationToken)
    {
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
                ["subject"] = subject,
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
