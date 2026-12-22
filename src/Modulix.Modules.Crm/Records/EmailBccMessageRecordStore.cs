using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>Kayıt boru hattına verilecek BCC iletisi ve bağları.</summary>
internal sealed record EmailBccIncoming(
    Guid UserId, string MessageId, string Subject, string FromAddress, string BodyText, DateTimeOffset ReceivedAt, string RecipientsJson,
    EmailBccStatus Status, EmailBccAuthState AuthState, IReadOnlyList<(Guid? CompanyId, Guid? ContactId)> Links);

/// <summary>
/// BCC iletisi yazma yuvası: hedef iletiyi (ve bağlarını) kayıt boru hattına bu yuva üzerinden verir; ileti genel kayıt alanı değildir, genel
/// uçtan ileti oluşturulamaz. Kapsamlıdır, istek (teslim) bitince yok olur.
/// </summary>
internal sealed class EmailBccWriteSlot
{
    public EmailBccIncoming? Incoming { get; set; }

    public void Clear() => Incoming = null;
}

/// <summary>
/// BCC ileti deposu ("crm.email-bcc-message"). Yazma yalnızca <see cref="Lifecycle.CrmBccMailTarget"/> ile olur (yuva dolu olmadan 409); boru hattı
/// denetim kaydı ve işlem bütünlüğünü sağlar. İleti yalnız sahibine görünür: yönetici dahil başkası listeleyemez, okuyamaz. İletinin bağları
/// iletiyle aynı işlemde yazılır. Dilim 2b'ye kadar silme ve düzenleme yoktur.
/// </summary>
internal sealed class EmailBccMessageRecordStore(CrmStoreContext context, EmailBccWriteSlot slot) : CrmRecordStore<EmailBccMessage>(context)
{
    public override string EntityKey => CrmModule.Entities.EmailBccMessage;

    // Dilim 2b'de crm.email-bcc.use izniyle değişir; o zamana dek yalnızca sahibin kendi iletisini görmesi (RestrictAsync) sınırlar.
    protected override string ReadPermission => CrmModule.Permissions.CompaniesRead;

    protected override string WritePermission => CrmModule.Permissions.CompaniesRead;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<EmailBccMessage>> Fields { get; } =
    [
        Field.ReadOnly<EmailBccMessage>("userId", m => m.UserId.ToString()),
        Field.ReadOnly<EmailBccMessage>("subject", m => m.Subject),
        Field.ReadOnly<EmailBccMessage>("fromAddress", m => m.FromAddress),
        Field.ReadOnly<EmailBccMessage>("receivedAt", m => m.ReceivedAt.ToString("O", CultureInfo.InvariantCulture)),
        Field.ReadOnly<EmailBccMessage>("status", m => m.Status.ToString()),
        Field.ReadOnly<EmailBccMessage>("authState", m => m.AuthState.ToString()),
        Field.ReadOnly<EmailBccMessage>("expiresAt", m => m.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture)),
    ];

    protected override IOrderedQueryable<EmailBccMessage> Order(IQueryable<EmailBccMessage> source) => source.OrderByDescending(m => m.ReceivedAt);

    protected override IQueryable<EmailBccMessage> Search(IQueryable<EmailBccMessage> source, string term) =>
        source.Where(m => m.Subject.Contains(term) || m.FromAddress.Contains(term));

    // Başkasının iletisi (konu, alıcılar) görünmez; yönetici de dahil.
    protected override Task<IQueryable<EmailBccMessage>> RestrictAsync(IQueryable<EmailBccMessage> source, CancellationToken cancellationToken)
    {
        Guid? me = Context.CurrentUserId;
        return Task.FromResult(source.Where(m => m.UserId == me));
    }

    protected override Task BeforeDeleteAsync(EmailBccMessage entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(CrmMessages.EmailBcc.ViaService);

    protected override Task CreatedAsync(EmailBccMessage entity, CancellationToken cancellationToken)
    {
        if (slot.Incoming is not { } incoming)
        {
            throw new RecordConflictException(CrmMessages.EmailBcc.ViaService);
        }

        entity.UserId = incoming.UserId;
        entity.MessageId = incoming.MessageId;
        entity.Subject = incoming.Subject;
        entity.FromAddress = incoming.FromAddress;
        entity.BodyText = incoming.BodyText;
        entity.ReceivedAt = incoming.ReceivedAt;
        entity.RecipientsJson = incoming.RecipientsJson;
        entity.Status = incoming.Status;
        entity.AuthState = incoming.AuthState;
        entity.ExpiresAt = EmailBccMessage.ExpiryFor(incoming.Status, incoming.ReceivedAt);
        foreach ((Guid? companyId, Guid? contactId) in incoming.Links)
        {
            Context.Data.Set<EmailBccLink>().Add(EmailBccLink.For(entity.Id, companyId, contactId));
        }

        return Task.CompletedTask;
    }

    protected override Task AppliedAsync(EmailBccMessage entity, JsonObject values, CancellationToken cancellationToken)
    {
        // Yeni kayıtta alanlar CreatedAsync'te yuvadan dolar; mevcut kaydın düzenlenmesi 2b'ye kadar yoktur.
        if (entity.MessageId.Length == 0)
        {
            return Task.CompletedTask;
        }

        throw new RecordConflictException(CrmMessages.EmailBcc.ViaService);
    }
}
