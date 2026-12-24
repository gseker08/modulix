using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Support.Domain;
using Modulix.Modules.Support.Records;
using Modulix.Modules.Support.Sla;

namespace Modulix.Modules.Support.Lifecycle;

/// <summary>Tur özeti: yeni işaretlenen ihlal sayısı ve uygulanan eskalasyon eylemi sayısı.</summary>
public sealed record SlaSchedulerRun(int Breaches, int Escalations, int AutoClosed = 0, int SurveyReminders = 0, int AttachmentsMoved = 0);

/// <summary>
/// SLA zamanlanmış işi (ADR-0024 dilim 2). Host, işi tenant başına bir kez çalıştırır (tenant başına oturum kilidi); aynı turun tekrar ya da paralel çalışması da güvenlidir:
/// ihlal gerçek hedef anıyla bir kez işaretlenir (işaretli örnek yeniden işaretlenmez) ve her eskalasyon eylemi (tenant, örnek, kural) benzersiz anahtarıyla bir kez uygulanır.
/// Kesinti sonrası dönüşte kaçırılan ihlal ve eşikler, işin çalıştığı ana değil gerçek hedef/eşik anına göre işlenir. Eskalasyon eylemleri ayrıdır: sahibe bildirim, adlı kullanıcıya
/// (ör. ekip lideri) bildirim, yeniden atama. Bildirim e-postası yalnızca talep numarası ve konusunu içerir (iç not ve açıklama gitmez).
/// </summary>
public interface ISlaScheduler
{
    Task<SlaSchedulerRun> RunAsync(CancellationToken cancellationToken);
}

internal sealed class SlaScheduler(
    IModuleData data,
    IRecordPipeline pipeline,
    TicketWorkflowGate gate,
    TimeProvider time,
    IEmailQueue emailQueue,
    IRecipientLanguage languages,
    SurveyIssuer surveys,
    INotificationRecipients? recipients = null,
    ISupportPolicyProvider? policy = null,
    Modulix.Core.Contracts.Files.ILegacyFileImport? files = null,
    Modulix.Core.Contracts.Files.IFileLimits? limits = null) : ISlaScheduler
{
    private const int BatchSize = 200;

    public async Task<SlaSchedulerRun> RunAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var breaches = await MarkBreachesAsync(now, cancellationToken);
        var escalations = await EscalateAsync(now, cancellationToken);
        var closed = await AutoCloseAsync(now, cancellationToken);
        var reminders = await RemindSurveysAsync(now, cancellationToken);
        var moved = await MoveAttachmentsAsync(cancellationToken);
        return new SlaSchedulerRun(breaches, escalations, closed, reminders, moved);
    }

    /// <summary>Bir turda depoya taşınan eski ek sayısı (içerik belleğe alındığı için küçük tutulur: en çok 10 × 5 MB).</summary>
    private const int AttachmentMoveBatch = 10;

    /// <summary>
    /// Eski eklerin taşınması (ADR-0024 §4.14): içeriği hâlâ satırda duran ekler (<see cref="TicketAttachment.FileId"/> boş) ortak dosya deposuna modüle ait dosya
    /// olarak yazılır ve satıra dosya kimliği işlenir. Eski içerik sütunu bu sürümde <b>silinmez</b> (bir önceki sürüm onu okur); sütun sonraki sürümde düşürülür.
    /// Geriye dönük tarama yoktur: taşınan ek <c>NotScanned</c> kalır. Tur yarıda kalırsa içerik yetim kalır ve dosya temizliği siler; satır taşınmamış kalır ve sonraki turda yeniden denenir. Taşınacak ek kalmayınca adım boştur.
    /// </summary>
    private async Task<int> MoveAttachmentsAsync(CancellationToken cancellationToken)
    {
        if (files is null || limits is null)
        {
            return 0;
        }

        var max = limits.MaxFileBytes;
        var pending = await data.Set<TicketAttachment>().Where(a => a.FileId == null && a.SizeBytes <= max)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Take(AttachmentMoveBatch).ToListAsync(cancellationToken);
        var moved = 0;
        foreach (var attachment in pending)
        {
            if (attachment.Content.Length == 0)
            {
                continue;
            }

            var stored = await files.ImportAsync(new RecordRef(SupportModule.Entities.Ticket, attachment.TicketId), attachment.FileName, attachment.ContentType, attachment.Content, cancellationToken);
            attachment.FileId = stored.Id;
            attachment.Touch();
            moved++;
        }

        return moved;
    }

    /// <summary>
    /// Anket hatırlatması (ADR-0024 §4.13): <c>support.survey.reminder-days</c> (0 kapalı) kadar gündür yanıtlanmayan, süresi dolmamış ankete bir kez hatırlatma yazılır. Talep o çözüm
    /// döngüsünden çıkmışsa (yeniden açıldı, birleştirildi, iptal edildi) hatırlatılmaz. Hatırlatılan anket bir sonraki turda aday olmaz (tekrar çalıştırma güvenlidir).
    /// </summary>
    private async Task<int> RemindSurveysAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = policy is null ? TicketPolicySettings.Default : await policy.GetAsync(cancellationToken);
        var days = settings.SurveyReminderDays;
        if (!settings.SurveyEnabled || days <= 0)
        {
            return 0;
        }

        var cutoff = now.AddDays(-days);
        var due = await data.Set<SatisfactionSurvey>()
            .Where(s => s.QueuedAt != null && s.QueuedAt <= cutoff && s.AnsweredAt == null && s.ReminderQueuedAt == null && s.ExpiresAt > now)
            .OrderBy(s => s.QueuedAt).Take(BatchSize).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var survey in due)
        {
            var ticket = await data.Set<SupportTicket>().AsNoTracking().Where(t => t.Id == survey.TicketId)
                .Select(t => new { t.Number, t.Status, t.ReopenCount, t.ReporterName }).FirstOrDefaultAsync(cancellationToken);
            if (ticket is null || ticket.Status is not (TicketStatus.Resolved or TicketStatus.Closed) || ticket.ReopenCount + 1 != survey.Cycle
                || !SurveyRules.ReminderDue(days, survey.QueuedAt, survey.AnsweredAt, survey.ReminderQueuedAt, survey.ExpiresAt, now))
            {
                continue;
            }

            if (await surveys.RemindAsync(survey, ticket.Number, ticket.ReporterName, now, cancellationToken))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>
    /// Zaman aşımıyla kapanma: <c>support.auto-close-days</c> (0 kapalı) kadar süredir çözüldü durumunda olan talep, müşteri itirazı (mesaj ⇒ yeniden açılır) gelmediyse kapatılır. Çözüm kaydı
    /// ve geçmiş korunur; tarihçeye <c>AutoClosed</c> yazılır. Kapanmış talep bir sonraki turda aday olmaz (tekrar çalıştırma güvenlidir).
    /// </summary>
    private async Task<int> AutoCloseAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var days = policy is null ? 0 : (await policy.GetAsync(cancellationToken)).AutoCloseDays;
        if (days <= 0)
        {
            return 0;
        }

        var cutoff = now.AddDays(-days);
        var due = await data.Set<SupportTicket>().AsNoTracking().Where(t => t.Status == TicketStatus.Resolved && t.ResolvedAt != null && t.ResolvedAt <= cutoff)
            .OrderBy(t => t.ResolvedAt).Take(BatchSize).Select(t => new { t.Id, t.Version }).ToListAsync(cancellationToken);
        var closed = 0;
        foreach (var ticket in due)
        {
            var values = new JsonObject
            {
                ["status"] = TicketStatus.Closed,
                ["closedAt"] = now.ToString("O", CultureInfo.InvariantCulture),
                ["lastActivityAt"] = now.ToString("O", CultureInfo.InvariantCulture),
            };
            using var _ = gate.Open([SupportModule.Permissions.TicketsClose], TicketEventKinds.AutoClosed, Truncate($"Müşteri itirazı gelmeden {days} gün geçti; otomatik kapatıldı."));
            var result = await pipeline.UpdateAsync(new RecordCommand(SupportModule.Entities.Ticket, ticket.Id, values, ticket.Version) { Reason = "support.AutoClosed" }, cancellationToken);
            if (result.IsSuccess)
            {
                closed++;
            }
        }

        return closed;
    }

    /// <summary>Hedef anı geçmiş çalışan örnekleri gerçek hedef anıyla ihlal olarak işaretler (bir kez).</summary>
    private async Task<int> MarkBreachesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var overdue = await data.Set<SlaInstance>()
            .Where(i => i.Status == SlaStatus.Running && i.DueAt != null && i.DueAt <= now && i.BreachedAt == null)
            .OrderBy(i => i.DueAt).Take(BatchSize).ToListAsync(cancellationToken);
        foreach (var instance in overdue)
        {
            instance.BreachedAt = instance.DueAt;
            instance.Touch();
            var ticket = await data.Set<SupportTicket>().AsNoTracking().Where(t => t.Id == instance.TicketId)
                .Select(t => new { t.Status, t.OwnerId, t.QueueId }).FirstAsync(cancellationToken);
            data.Set<TicketEvent>().Add(new TicketEvent
            {
                TicketId = instance.TicketId,
                Kind = TicketEventKinds.SlaBreached,
                ActorId = null,
                FromStatus = ticket.Status,
                ToStatus = ticket.Status,
                FromOwnerId = ticket.OwnerId,
                ToOwnerId = ticket.OwnerId,
                FromQueueId = ticket.QueueId,
                ToQueueId = ticket.QueueId,
                Reason = Truncate($"{MetricLabel(instance.Metric)} hedefi aşıldı ({instance.PolicyName}, hedef anı {instance.DueAt:yyyy-MM-dd HH:mm}Z)."),
            });
        }

        return overdue.Count;
    }

    private async Task<int> EscalateAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var running = await data.Set<SlaInstance>().AsNoTracking().Where(i => i.Status == SlaStatus.Running && i.RunningSince != null)
            .OrderBy(i => i.DueAt).Take(BatchSize * 2).ToListAsync(cancellationToken);
        if (running.Count == 0)
        {
            return 0;
        }

        var ids = running.Select(i => i.Id).ToList();
        var done = (await data.Set<SlaEscalation>().AsNoTracking().Where(e => ids.Contains(e.InstanceId)).Select(e => new { e.InstanceId, e.RuleId }).ToListAsync(cancellationToken))
            .Select(e => (e.InstanceId, e.RuleId)).ToHashSet();

        var applied = 0;
        foreach (var instance in running)
        {
            var snapshot = SlaSnapshots.Parse(instance.Snapshot);
            var calendar = SlaSnapshots.CalendarOf(snapshot);
            var target = TimeSpan.FromMinutes(instance.TargetMinutes);
            var worked = TimeSpan.FromSeconds(instance.WorkedSeconds);

            foreach (var rule in snapshot.Rules.Where(r => r.Metric == instance.Metric).OrderBy(r => r.Percent).ThenBy(r => r.Id, StringComparer.Ordinal))
            {
                if (done.Contains((instance.Id, rule.Id)))
                {
                    continue;
                }

                // Eşik gerçek hedef/eşik anına göre değerlendirilir; iş geç çalışsa da (kesinti sonrası dönüş) doğru anla işlenir.
                var thresholdAt = SlaClock.ThresholdAt(calendar, instance.RunningSince!.Value, target, worked, rule.Percent);
                if (thresholdAt > now)
                {
                    continue;
                }

                if (await ApplyAsync(instance, rule, thresholdAt, now, cancellationToken))
                {
                    done.Add((instance.Id, rule.Id));
                    applied++;
                }
            }
        }

        return applied;
    }

    /// <summary>Eylemi uygular ve (örnek, kural) satırını yazar. Geçici hata (sürüm çakışması) satırı yazmaz: sonraki turda yeniden denenir.</summary>
    private async Task<bool> ApplyAsync(SlaInstance instance, EscalationRule rule, DateTimeOffset thresholdAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ticket = await data.Set<SupportTicket>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == instance.TicketId, cancellationToken);
        if (ticket is null || TicketStatus.IsFinal(ticket.Status))
        {
            return false;
        }

        string outcome;
        switch (rule.Action)
        {
            case SlaEscalationAction.NotifyOwner:
                outcome = await NotifyAsync(ticket, ticket.OwnerId, instance, rule, thresholdAt, cancellationToken);
                break;

            case SlaEscalationAction.NotifyUser:
                outcome = await NotifyAsync(ticket, rule.UserId, instance, rule, thresholdAt, cancellationToken);
                break;

            default:
            {
                var (applied, text) = await ReassignAsync(ticket, instance, rule, thresholdAt, now, cancellationToken);
                if (applied is null)
                {
                    return false;
                }

                // Başarılıysa satır ticket güncellemesiyle aynı işlemde yazıldı; geçersiz yapılandırma (ör. pasif kullanıcı) satırı ayrıca yazılır ki döngüye girmesin.
                if (applied == false)
                {
                    data.Set<SlaEscalation>().Add(Row(instance, rule, thresholdAt, text));
                }

                return true;
            }
        }

        data.Set<SlaEscalation>().Add(Row(instance, rule, thresholdAt, outcome));
        return true;
    }

    private async Task<string> NotifyAsync(SupportTicket ticket, Guid? userId, SlaInstance instance, EscalationRule rule, DateTimeOffset thresholdAt, CancellationToken cancellationToken)
    {
        if (userId is null || recipients is null || await recipients.FindAsync(userId.Value, cancellationToken) is not { } recipient)
        {
            return "Alıcı yok (bildirim gönderilmedi).";
        }

        // Alıcının dilinde (ADR-0034 §6, dilim 18b); eskalasyon satırındaki sonuç metni (denetim izi) Türkçe kalır.
        var t = await languages.ForUserAsync(recipient.UserId, cancellationToken);
        var metric = t.Get(instance.Metric == SlaMetric.FirstResponse ? "email.sla.first-response" : "email.sla.resolution");
        var kind = rule.Percent >= 100 ? t.Get("email.sla.breached") : t.Get("email.sla.threshold", rule.Percent);
        var link = recipients.Link($"destek/talepler/{ticket.Id}");
        var sentence = t.Get("email.sla.body", ticket.Number, metric, kind);
        var html = $"<p>{WebUtility.HtmlEncode(sentence)}</p><p><strong>{WebUtility.HtmlEncode(ticket.Subject)}</strong></p>"
            + (link is null ? string.Empty : $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(t.Get("email.sla.action"))}</a></p>");
        try
        {
            emailQueue.Enqueue(new EmailMessage(recipient.Email, t.Get("email.sla.subject", ticket.Number, metric, kind), html)
            {
                ToName = recipient.DisplayName,
                TextBody = $"{sentence}\n{ticket.Subject}" + (link is null ? string.Empty : $"\n{link}"),
                Reference = $"support.sla:{instance.Id}:{rule.Id}",
                AutoGenerated = true,
                Language = t.Language,
            });
            return "E-posta kuyruğuna alındı.";
        }
        catch (ArgumentException)
        {
            return "Alıcı e-postası geçersiz (bildirim gönderilmedi).";
        }
    }

    /// <summary>Yeniden atama: kural kullanıcı ve/veya kuyruk verir. (true: uygulandı ve satır yazıldı; false: yapılandırma geçersiz, uygulanmadı; null: geçici hata, yeniden denenecek.)</summary>
    private async Task<(bool? Applied, string Outcome)> ReassignAsync(
        SupportTicket ticket, SlaInstance instance, EscalationRule rule, DateTimeOffset thresholdAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var values = new JsonObject { ["lastActivityAt"] = now.ToString("O", CultureInfo.InvariantCulture) };
        if (rule.QueueId is { } queueId)
        {
            values["queueId"] = queueId.ToString();
        }

        if (rule.UserId is { } userId)
        {
            values["ownerId"] = userId.ToString();
            values["status"] = ticket.Status is TicketStatus.New or TicketStatus.Triage or TicketStatus.Reopened ? TicketStatus.Assigned : ticket.Status;
        }

        var reason = Truncate($"SLA eskalasyonu: {MetricLabel(instance.Metric)} %{rule.Percent} eşiği ({instance.PolicyName}).");
        using var _ = gate.Open([SupportModule.Permissions.TicketsAssign], TicketEventKinds.SlaEscalated, reason, (context, row, token) =>
        {
            context.Data.Set<SlaEscalation>().Add(Row(instance, rule, thresholdAt, "Yeniden atandı."));
            return Task.CompletedTask;
        });
        var result = await pipeline.UpdateAsync(new RecordCommand(SupportModule.Entities.Ticket, ticket.Id, values, ticket.Version) { Reason = "support.SlaEscalated" }, cancellationToken);
        if (result.IsSuccess)
        {
            return (true, "Yeniden atandı.");
        }

        return result.Error!.Code == RecordErrorCode.Conflict
            ? (null, string.Empty)
            : (false, Truncate($"Uygulanamadı: {result.Error.Message}"));
    }

    private static SlaEscalation Row(SlaInstance instance, EscalationRule rule, DateTimeOffset thresholdAt, string outcome) => new()
    {
        InstanceId = instance.Id,
        TicketId = instance.TicketId,
        RuleId = rule.Id,
        Metric = rule.Metric,
        Percent = rule.Percent,
        Action = rule.Action,
        ThresholdAt = thresholdAt,
        Outcome = Truncate(outcome, SlaEscalation.OutcomeMaxLength),
    };

    private static string MetricLabel(string metric) => metric == SlaMetric.FirstResponse ? "İlk yanıt" : "Çözüm";

    private static string Truncate(string text, int max = SupportTicket.ReasonMaxLength) => text.Length > max ? text[..max] : text;
}
