using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Email;
using Modulix.Core.Events;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;

namespace Modulix.Infrastructure.Email;

/// <summary>
/// <see cref="IInboundMailReceiver"/> uygulaması (ADR-0067). Çağıranın tenant bağlamında (zamanlayıcının kapsamı) etkin kutuları dolaşır.
/// Kutu başına: sorumlu üye hâlâ etkin mi, hedef kayıtlı ve lisanslı mı, IMAP'ten yeni iletiler (<see cref="IImapReader"/>). İlk turda eski iletiler
/// alınmaz (kontrol noktası mevcut en yüksek UID'e kurulur); UIDVALIDITY değişirse kontrol noktası yeniden kurulur. Her ileti, kutunun sorumlu üyesi
/// adına ve hedefin sistem kimliğiyle AYRI bir kapsamda teslim edilir; kayıt ile kontrol noktası aynı işlemde yazılır. Hata sayacı ve Hata durumu
/// teslim işleminden bağımsız bir kapsamda kalıcı yazılır (tur geri alınsa da kaybolmaz). Sistem kimliğinin kayıt kapsamı genişletilmez:
/// abonelik kimliği zaten kapsamsız çalışır, sahip alanı kutunun sorumlu üyesidir.
/// </summary>
internal sealed class InboundMailReceiver(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    IEnumerable<IInboundMailTarget> targets,
    IModuleLicense license,
    IImapReader reader,
    SmtpPasswordProtector passwordProtector,
    ITenantScopeFactory scopes,
    TimeProvider time,
    ILogger<InboundMailReceiver> logger) : IInboundMailReceiver
{
    public async Task<InboundMailRunSummary> RunAsync(CancellationToken cancellationToken)
    {
        Guid tenantId = (tenantAccessor.Current ?? throw new InvalidOperationException("Alıcı iş tenant bağlamı olmadan çalışamaz.")).TenantId;
        List<InboundMailbox> mailboxes = await db.InboundMailboxes.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.State == InboundMailboxState.Active).OrderBy(m => m.Name).ThenBy(m => m.Id).ToListAsync(cancellationToken);
        int processed = 0, skipped = 0, failed = 0;
        foreach (InboundMailbox mailbox in mailboxes)
        {
            try
            {
                (int p, int s, bool ok) = await ProcessAsync(tenantId, mailbox, cancellationToken);
                processed += p;
                skipped += s;
                failed += ok ? 0 : 1;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Beklenmeyen hata bir kutuda kalır; diğer kutular yoklanmaya devam eder.
                logger.LogWarning(exception, "Gelen posta kutusu {MailboxId} işlenemedi.", mailbox.Id);
                failed++;
            }
        }

        return new InboundMailRunSummary(mailboxes.Count, processed, skipped, failed);
    }

    private async Task<(int Processed, int Skipped, bool Ok)> ProcessAsync(Guid tenantId, InboundMailbox mailbox, CancellationToken cancellationToken)
    {
        var member = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Id == mailbox.ResponsibleMembershipId && m.Status == MembershipStatus.Active)
            .Select(m => new { m.Id, m.UserId }).SingleOrDefaultAsync(cancellationToken);
        if (member is null)
        {
            await RegisterFailureAsync(tenantId, mailbox.Id, "Responsible", trip: true, cancellationToken);
            return (0, 0, false);
        }

        IInboundMailTarget? target = targets.FirstOrDefault(t => t.Key == mailbox.TargetKey);
        if (target is null || !await license.AllowsAsync(tenantId, target.ModuleKey, write: true, cancellationToken))
        {
            // Hedef modül kapalı ya da salt okunur: ileti okunmuş sayılmaz, kontrol noktası ilerlemez; kutu uyarı gösterir (hata sayacı artmaz).
            await db.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == mailbox.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.LastErrorKind, "TargetUnavailable"), CancellationToken.None);
            return (0, 0, false);
        }

        string? password = passwordProtector.TryUnprotectImap(mailbox.PasswordProtected);
        if (password is null)
        {
            await RegisterFailureAsync(tenantId, mailbox.Id, "Credentials", trip: true, cancellationToken);
            return (0, 0, false);
        }

        ImapConnection connection = new(mailbox.ImapHost, mailbox.ImapPort, mailbox.Security, mailbox.UserName, password);
        ImapFetchResult fetch;
        try
        {
            fetch = await reader.FetchAsync(
                connection, mailbox.Address, mailbox.UidValidity, mailbox.LastUid, InboundMailboxRules.MaxMessagesPerRun, cancellationToken);
        }
        catch (ImapProbeException exception)
        {
            logger.LogWarning("Posta kutusu {MailboxId} okunamadı: {Kind}.", mailbox.Id, exception.Kind);
            await RegisterFailureAsync(tenantId, mailbox.Id, exception.Kind.ToString(), trip: exception.Kind == ImapFailureKind.Authentication, cancellationToken);
            return (0, 0, false);
        }

        DateTimeOffset now = time.GetUtcNow();
        if (fetch.Rebased)
        {
            long baseline = fetch.UidNext - 1;
            await db.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == mailbox.Id).ExecuteUpdateAsync(
                set => set.SetProperty(m => m.UidValidity, fetch.UidValidity).SetProperty(m => m.LastUid, baseline)
                    .SetProperty(m => m.ConsecutiveFailures, 0).SetProperty(m => m.LastErrorKind, (string?)null).SetProperty(m => m.LastSyncAt, now),
                CancellationToken.None);
            return (0, 0, true);
        }

        int processed = 0, skipped = 0;
        try
        {
            foreach (ImapFetchedMessage message in fetch.Messages)
            {
                bool delivered = await HandleAsync(tenantId, mailbox, member.Id, member.UserId, target, message, cancellationToken);
                processed += delivered ? 1 : 0;
                skipped += delivered ? 0 : 1;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Teslim geri alındı (kontrol noktası ilerlemedi); ileti sonraki turda yeniden denenir.
            logger.LogWarning(exception, "Posta kutusu {MailboxId} iletisi hedefe teslim edilemedi.", mailbox.Id);
            await RegisterFailureAsync(tenantId, mailbox.Id, "Delivery", trip: false, CancellationToken.None);
            return (processed, skipped, false);
        }

        await db.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == mailbox.Id).ExecuteUpdateAsync(
            set => set.SetProperty(m => m.UidValidity, fetch.UidValidity)
                .SetProperty(m => m.ConsecutiveFailures, 0).SetProperty(m => m.LastErrorKind, (string?)null).SetProperty(m => m.LastSyncAt, now),
            CancellationToken.None);
        return (processed, skipped, true);
    }

    /// <returns>İleti işlendiyse (talep açıldı ya da eklendi) true; atlandıysa false.</returns>
    private async Task<bool> HandleAsync(
        Guid tenantId, InboundMailbox mailbox, Guid membershipId, Guid userId, IInboundMailTarget target, ImapFetchedMessage message,
        CancellationToken cancellationToken)
    {
        InboundMailItem? item = message.Item;
        if (item is null
            || string.IsNullOrWhiteSpace(item.MessageId)
            || InboundMailRules.IsOwnAddress(item.FromAddress, mailbox.Address)
            || InboundMailRules.IsAutomatic(item.FromAddress, item.AutoSubmitted, item.Precedence, item.SuppressAutoResponse, item.NullReturnPath))
        {
            await AdvanceAsync(db, tenantId, mailbox.Id, message.Uid, processed: false, cancellationToken);
            return false;
        }

        // Teslim: sorumlu üye adına, hedefin sistem kimliğiyle ve kendi kapsamında; kayıt ile kontrol noktası aynı işlemde.
        await using AsyncServiceScope scope = scopes.Create(new TenantContext(tenantId, userId, membershipId));
        IServiceProvider services = scope.ServiceProvider;
        JsonObject empty = [];
        EventEnvelope cause = new(
            Guid.NewGuid(), tenantId, DomainEventTypes.RecordDeleted, 1, "core.inbound-mailbox", mailbox.Id, null, Guid.Empty,
            ExecutionSource.Import, null, null, 0, empty, time.GetUtcNow());
        services.GetRequiredService<EventHandlingScope>().Begin(cause, target.Identity);
        IInboundMailTarget scoped = services.GetServices<IInboundMailTarget>().First(t => t.Key == target.Key);
        ModulixDbContext scopedDb = services.GetRequiredService<ModulixDbContext>();
        await using var transaction = await scopedDb.Database.BeginTransactionAsync(cancellationToken);
        InboundMailResult result = await scoped.HandleAsync(
            item, new InboundMailTargetContext(tenantId, mailbox.Id, mailbox.Address, membershipId, userId, mailbox.TargetOptions), cancellationToken);
        bool processed = result.Outcome is InboundMailOutcome.Created or InboundMailOutcome.Appended;
        await AdvanceAsync(scopedDb, tenantId, mailbox.Id, message.Uid, processed, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return processed;
    }

    private async Task AdvanceAsync(ModulixDbContext context, Guid tenantId, Guid mailboxId, long uid, bool processed, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        var query = context.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == mailboxId);
        if (processed)
        {
            await query.ExecuteUpdateAsync(
                set => set.SetProperty(m => m.LastUid, uid).SetProperty(m => m.ProcessedCount, m => m.ProcessedCount + 1).SetProperty(m => m.LastSyncAt, now), cancellationToken);
        }
        else
        {
            await query.ExecuteUpdateAsync(
                set => set.SetProperty(m => m.LastUid, uid).SetProperty(m => m.SkippedCount, m => m.SkippedCount + 1).SetProperty(m => m.LastSyncAt, now), cancellationToken);
        }
    }

    /// <summary>
    /// Hata sayacını artırır ve (kimlik/sorumlu hatasında ya da eşikte) kutuyu Hata durumuna alır; ayrı kapsam ve ayrı kayıtla yapılır. Yalnızca geçişi yapan
    /// çağrı (etkilenen satır 1) yöneticileri uyarır: uyarı bir kez gider.
    /// </summary>
    private async Task RegisterFailureAsync(Guid tenantId, Guid mailboxId, string kind, bool trip, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.Create(new TenantContext(tenantId, Guid.Empty, Guid.Empty));
        ModulixDbContext failureDb = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await failureDb.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == mailboxId).ExecuteUpdateAsync(
            set => set.SetProperty(m => m.ConsecutiveFailures, m => m.ConsecutiveFailures + 1).SetProperty(m => m.LastErrorKind, kind), CancellationToken.None);
        int failures = await failureDb.InboundMailboxes.AsNoTracking().Where(m => m.TenantId == tenantId && m.Id == mailboxId)
            .Select(m => m.ConsecutiveFailures).SingleAsync(CancellationToken.None);
        if (!trip && failures < InboundMailboxRules.ConsecutiveFailureThreshold)
        {
            return;
        }

        DateTimeOffset now = time.GetUtcNow();
        int changed = await failureDb.InboundMailboxes.Where(m => m.TenantId == tenantId && m.Id == mailboxId && m.State == InboundMailboxState.Active)
            .ExecuteUpdateAsync(
                set => set.SetProperty(m => m.State, InboundMailboxState.Error).SetProperty(m => m.AlertedAt, now).SetProperty(m => m.Version, m => m.Version + 1),
                CancellationToken.None);
        if (changed != 1)
        {
            return;
        }

        try
        {
            string name = await failureDb.InboundMailboxes.AsNoTracking().Where(m => m.TenantId == tenantId && m.Id == mailboxId).Select(m => m.Name).SingleAsync(cancellationToken);
            await AlertAdministratorsAsync(scope.ServiceProvider, failureDb, tenantId, name, now, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Posta kutusu {MailboxId} hata uyarısı gönderilemedi.", mailboxId);
        }
    }

    // SMTP hata uyarısıyla aynı desen: core.email.manage sahibi etkin üyelere bildirim ve TenantId'siz platform e-postası.
    private static async Task AlertAdministratorsAsync(
        IServiceProvider services, ModulixDbContext tenantDb, Guid tenantId, string mailboxName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var members = await (
            from membership in tenantDb.Memberships.AsNoTracking()
            join user in tenantDb.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.TenantId == tenantId && membership.Status == MembershipStatus.Active && user.Email != null
            select new { MembershipId = membership.Id, UserId = user.Id, user.Email, user.DisplayName })
            .ToListAsync(cancellationToken);
        var grants = await (
            from assignment in tenantDb.MembershipRoles.AsNoTracking()
            join role in tenantDb.Roles.AsNoTracking() on assignment.RoleId equals role.Id
            select new { assignment.MembershipId, role.IsSystem, role.Permissions })
            .ToListAsync(cancellationToken);
        HashSet<Guid> holders = [.. grants.Where(g => g.IsSystem || g.Permissions.Contains(CoreModule.Permissions.ManageEmail)).Select(g => g.MembershipId)];

        INotificationInbox inbox = services.GetRequiredService<INotificationInbox>();
        IRecipientLanguage languages = services.GetRequiredService<IRecipientLanguage>();
        foreach (var member in members.Where(m => holders.Contains(m.MembershipId)))
        {
            LocalizedTexts t = await languages.ForUserAsync(member.UserId, cancellationToken);
            string dedupe = $"core.email-mailbox-error:{tenantId:N}:{now.UtcTicks}:{mailboxName}";
            await inbox.PostAsync(new InboxMessage(member.UserId, "core.email-mailbox-error", t.Get("notification.email-mailbox-error.title", mailboxName), null, dedupe), cancellationToken);
            tenantDb.EmailMessages.Add(new QueuedEmail(
                new EmailMessage(
                    member.Email!,
                    t.Get("email.mailbox-error.subject", mailboxName),
                    $"<p>{t.Get("email.common.greeting", WebUtility.HtmlEncode(member.DisplayName))}</p>"
                    + $"<p>{t.Get("email.mailbox-error.body-html", WebUtility.HtmlEncode(mailboxName))}</p>")
                {
                    ToName = member.DisplayName,
                    TextBody = t.Get("email.mailbox-error.text", mailboxName),
                    Reference = $"core.email-mailbox-error:{tenantId:N}",
                    AutoGenerated = true,
                    Language = t.Language,
                },
                null,
                now));
        }

        await tenantDb.SaveChangesAsync(CancellationToken.None);
    }
}
