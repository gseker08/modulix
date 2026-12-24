using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// Gelen posta hedefi "crm.email-bcc": kullanıcının BCC ile e-posta eşitleme adresine gelen iletiyi sahibinin firma/kişi kayıtlarına bağlar.
/// Jeton alıcı ipuçlarından (güvenilmeyen girdi) çıkarılır ve özetiyle aranır; geçersiz, iptal ya da süresi dolmuş jeton sessizce
/// <see cref="InboundMailOutcome.Ignored"/> olur. Dış alıcılar yalnızca tam e-posta eşleşmesiyle bağlanır; bağın görünürlüğü sahibin kendi
/// kimliğiyle (<see cref="INotificationRecipients.ReadRecordAsync"/>) sınanır, kapsam dışı kayıt sessizce eşleşmemiş sayılır.
/// </summary>
internal sealed class CrmBccMailTarget(
    IRecordPipeline pipeline, CrmStoreContext context, EmailBccWriteSlot slot, ITenantSettingReader settings,
    INotificationRecipients recipients, ITenantMembers members, IModuleWriteAccess writeAccess, TimeProvider time) : IInboundMailTarget
{
    public const string TargetKey = "crm.email-bcc";

    /// <summary>Sistem kimliği (<see cref="CrmInboundBccAnchor"/> aboneliği).</summary>
    public const string SubscriptionKey = "crm.inbound-bcc";

    private const int CandidatesPerAddress = 5;

    public string Key => TargetKey;

    public string ModuleKey => CrmModule.ModuleKey;

    public string Label => "BCC ile e-posta eşitleme";

    public string Identity => SubscriptionKey;

    public async Task<InboundMailResult> HandleAsync(InboundMailItem item, InboundMailTargetContext mailContext, CancellationToken cancellationToken)
    {
        // Geçersiz jeton, kapalı ayar ve otomatik iletiler sessizce düşer.
        if (item.SuppressAutoResponse || item.NullReturnPath || !string.IsNullOrEmpty(item.AutoSubmitted) && !string.Equals(item.AutoSubmitted, "no", StringComparison.OrdinalIgnoreCase))
        {
            return new InboundMailResult(InboundMailOutcome.Ignored);
        }

        string? token = EmailBccRules.ExtractToken(item.RecipientHints);
        if (token is null)
        {
            return new InboundMailResult(InboundMailOutcome.Ignored);
        }

        DateTimeOffset now = time.GetUtcNow();
        string hash = EmailBccRules.Hash(token);
        EmailBccAddress? address = await context.Data.Set<EmailBccAddress>().AsNoTracking()
            .FirstOrDefaultAsync(a => a.TokenHash == hash, cancellationToken);
        if (address is null || !address.IsActive(now))
        {
            return new InboundMailResult(InboundMailOutcome.Ignored);
        }

        if (!string.Equals(await settings.GetValueAsync(CrmModule.SettingKeys.EmailBccEnabled, cancellationToken), "true", StringComparison.OrdinalIgnoreCase))
        {
            return new InboundMailResult(InboundMailOutcome.Ignored);
        }

        // Sahip etkin üye olmalı (destek üyeliği değil), "use" iznini hâlâ taşımalı ve modül yazılabilir olmalı.
        NotificationRecipient? owner = await recipients.FindAsync(address.UserId, cancellationToken);
        if (owner is null
            || !await members.HasPermissionAsync(address.UserId, CrmModule.Permissions.EmailBccUse, cancellationToken)
            || !await writeAccess.IsWritableAsync(mailContext.TenantId, CrmModule.ModuleKey, cancellationToken))
        {
            return new InboundMailResult(InboundMailOutcome.Ignored);
        }

        string from = item.FromAddress.Trim().ToLowerInvariant();
        if (from != owner.Email.Trim().ToLowerInvariant())
        {
            return new InboundMailResult(InboundMailOutcome.Skipped, "SenderMismatch");
        }

        EmailBccAuthVerdict verdict = EmailBccRules.Evaluate(item.AuthenticationResults);
        if (verdict == EmailBccAuthVerdict.Failed)
        {
            return new InboundMailResult(InboundMailOutcome.Skipped, "AuthFailed");
        }

        // Message-ID yoksa tüm iletiler tek yinelenme anahtarına düşerdi; kimliksiz ileti kaydedilmez.
        if (string.IsNullOrWhiteSpace(item.MessageId))
        {
            return new InboundMailResult(InboundMailOutcome.Skipped, "NoMessageId");
        }

        string messageId = Cut(item.MessageId, EmailBccMessage.MessageIdMaxLength);
        if (await context.Data.Set<EmailBccMessage>().AsNoTracking().AnyAsync(m => m.UserId == address.UserId && m.MessageId == messageId, cancellationToken))
        {
            return new InboundMailResult(InboundMailOutcome.Duplicate);
        }

        DateTimeOffset since = now.AddHours(-1);
        int recent = await context.Data.Set<EmailBccMessage>().AsNoTracking().CountAsync(m => m.UserId == address.UserId && m.CreatedAt >= since, cancellationToken);
        if (recent >= EmailBccRules.MaxPerHour)
        {
            return new InboundMailResult(InboundMailOutcome.Skipped, "RateLimited");
        }

        List<string> external = ExternalRecipients(item, owner.Email, mailContext.MailboxAddress);
        var links = new List<(Guid? CompanyId, Guid? ContactId)>();
        foreach (string email in external)
        {
            await MatchAsync(owner, email, links, cancellationToken);
        }

        string body = item.TextBody?.Trim() ?? string.Empty;
        string subject = string.IsNullOrWhiteSpace(item.Subject) ? "(konu yok)" : item.Subject.Trim();
        // Sığmayan liste kesilmez (bozuk JSON olur); en çok sığan başı tutulur.
        while (external.Count > 0 && JsonSerializer.Serialize(external).Length > EmailBccMessage.RecipientsMaxLength)
        {
            external.RemoveAt(external.Count - 1);
        }

        string recipientsJson = JsonSerializer.Serialize(external);
        var incoming = new EmailBccIncoming(
            address.UserId, messageId, Cut(subject, EmailBccMessage.SubjectMaxLength), Cut(from, EmailBccMessage.FromMaxLength),
            Cut(body, EmailBccMessage.BodyMaxLength), item.ReceivedAt, recipientsJson,
            links.Count > 0 ? EmailBccStatus.Matched : EmailBccStatus.Unmatched,
            verdict == EmailBccAuthVerdict.Passed ? EmailBccAuthState.Passed : EmailBccAuthState.Unverified, links);

        RecordResult<RecordData> created;
        slot.Incoming = incoming;
        try
        {
            created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.EmailBccMessage, null, new JsonObject()), cancellationToken);
        }
        finally
        {
            slot.Clear();
        }

        if (created.IsSuccess)
        {
            return new InboundMailResult(InboundMailOutcome.Created, incoming.Status.ToString());
        }

        if (created.Error!.Code == RecordErrorCode.Conflict)
        {
            return new InboundMailResult(InboundMailOutcome.Duplicate);
        }

        if (created.Error.Code == RecordErrorCode.PermissionDenied)
        {
            throw new InvalidOperationException($"BCC hedefi için sistem kimliğinin izni yok: {created.Error.Message}");
        }

        return new InboundMailResult(InboundMailOutcome.Skipped, created.Error.Code.ToString());
    }

    // To/Cc adreslerinden sahibin, kutunun ve jetonlu adresin kendisi çıkarılır; kalanı en çok MaxRecipients tane.
    private static List<string> ExternalRecipients(InboundMailItem item, string ownerEmail, string mailboxAddress)
    {
        var excluded = new HashSet<string>(StringComparer.Ordinal)
        {
            ownerEmail.Trim().ToLowerInvariant(),
            mailboxAddress.Trim().ToLowerInvariant(),
        };
        var result = new List<string>();
        IEnumerable<string> raw = (item.ToAddresses ?? [item.To]).Concat(item.CcAddresses ?? []);
        foreach (string value in raw)
        {
            foreach (string address in EmailBccRules.Addresses(value))
            {
                if (address.Contains('@') && !excluded.Contains(address) 
                    && !excluded.Contains(EmailBccRules.StripPlus(address)) && !result.Contains(address) && result.Count < EmailBccRules.MaxRecipients)
                {
                    result.Add(address);
                }
            }
        }

        return result;
    }

    // Tam e-posta eşleşmesi (alan adı eşleşmesi yok); bağ yalnız sahibin okuyabildiği kayıt için yazılır.
    private async Task MatchAsync(NotificationRecipient owner, string email, List<(Guid? CompanyId, Guid? ContactId)> links, CancellationToken cancellationToken)
    {
        List<Guid> companies = await context.Data.Set<Company>().AsNoTracking()
            .Where(c => c.Party.Email != null && c.Party.Email.ToLower() == email).Select(c => c.Id).Take(CandidatesPerAddress).ToListAsync(cancellationToken);
        foreach (Guid id in companies)
        {
            if (!links.Any(l => l.CompanyId == id) && await recipients.ReadRecordAsync(owner, new RecordRef(CrmModule.Entities.Company, id), cancellationToken) is not null)
            {
                links.Add((id, null));
            }
        }

        List<Guid> contacts = await context.Data.Set<Contact>().AsNoTracking()
            .Where(c => c.Person.Email != null && c.Person.Email.ToLower() == email).Select(c => c.Id).Take(CandidatesPerAddress).ToListAsync(cancellationToken);
        foreach (Guid id in contacts)
        {
            if (!links.Any(l => l.ContactId == id) && await recipients.ReadRecordAsync(owner, new RecordRef(CrmModule.Entities.Contact, id), cancellationToken) is not null)
            {
                links.Add((null, id));
            }
        }
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>"crm.inbound-bcc" kimliğinin izin çapası; olay işlemez.</summary>
internal sealed class CrmInboundBccAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
