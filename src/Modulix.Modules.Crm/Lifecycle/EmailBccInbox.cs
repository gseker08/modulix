using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// "Eşleşmeyen e-postalar" kutusu (oturumlu). Kullanıcı yalnız kendi eşleşmeyen iletilerini görür (gövde yoktur: konu, gönderen, tarih); başkasının
/// iletisi "bulunamadı"dır. Atama ve silme kayıt boru hattından geçer; atamada hedef firma ya da kişi çağıranın kapsamında okunabilir olmalıdır.
/// </summary>
public interface IEmailBccInbox
{
    Task<RecordResult<IReadOnlyList<EmailBccUnmatchedDto>>> UnmatchedAsync(CancellationToken cancellationToken);

    Task<RecordResult<bool>> AssignAsync(Guid id, EmailBccAssignRequest request, CancellationToken cancellationToken);

    Task<RecordResult<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

internal sealed class EmailBccInbox(
    IRecordPipeline pipeline, CrmStoreContext context, EmailBccWriteSlot slot, ITenantContextAccessor tenant, TimeProvider time) : IEmailBccInbox
{
    public const string AssignedReason = "crm.email-bcc.assigned";
    public const string DeletedReason = "crm.email-bcc.deleted";

    private const int ListLimit = 100;

    public async Task<RecordResult<IReadOnlyList<EmailBccUnmatchedDto>>> UnmatchedAsync(CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<IReadOnlyList<EmailBccUnmatchedDto>>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        DateTimeOffset now = time.GetUtcNow();
        List<EmailBccUnmatchedDto> items = await OwnUnmatched(current.UserId, now)
            .OrderByDescending(m => m.ReceivedAt).Take(ListLimit)
            .Select(m => new EmailBccUnmatchedDto(m.Id, m.Subject, m.FromAddress, m.ReceivedAt, m.ExpiresAt, m.AuthState.ToString())).ToListAsync(cancellationToken);
        return RecordResult<IReadOnlyList<EmailBccUnmatchedDto>>.Ok(items);
    }

    public async Task<RecordResult<bool>> AssignAsync(Guid id, EmailBccAssignRequest request, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        if (request.CompanyId.HasValue == request.ContactId.HasValue)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.EmailBcc.TargetRequired);
        }

        if (!await OwnUnmatched(current.UserId, time.GetUtcNow()).AnyAsync(m => m.Id == id, cancellationToken))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NotFound, CrmMessages.EmailBcc.MessageNotFound);
        }

        // Hedef çağıranın kapsamında okunabilir olmalı; kapsam dışı kayıt "bulunamadı"dır (varlığı sızdırılmaz).
        string entity = request.CompanyId.HasValue ? CrmModule.Entities.Company : CrmModule.Entities.Contact;
        Guid targetId = request.CompanyId ?? request.ContactId!.Value;
        var target = await pipeline.GetAsync(new RecordRef(entity, targetId), cancellationToken);
        if (!target.IsSuccess)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NotFound, CrmMessages.EmailBcc.TargetNotFound);
        }

        try
        {
            slot.Assign = (request.CompanyId, request.ContactId);
            var updated = await pipeline.UpdateAsync(
                new RecordCommand(CrmModule.Entities.EmailBccMessage, id, new JsonObject(), null) { Reason = AssignedReason }, cancellationToken);
            return updated.IsSuccess ? RecordResult<bool>.Ok(true) : RecordResult<bool>.Fail(updated.Error!);
        }
        finally
        {
            slot.Clear();
        }
    }

    public async Task<RecordResult<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current)
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NoActiveTenant, CrmMessages.EmailBcc.Disabled);
        }

        if (!await OwnUnmatched(current.UserId, time.GetUtcNow()).AnyAsync(m => m.Id == id, cancellationToken))
        {
            return RecordResult<bool>.Fail(RecordErrorCode.NotFound, CrmMessages.EmailBcc.MessageNotFound);
        }

        try
        {
            slot.AllowDelete = true;
            return await pipeline.DeleteAsync(new RecordRef(CrmModule.Entities.EmailBccMessage, id), null, cancellationToken);
        }
        finally
        {
            slot.Clear();
        }
    }

    // Yalnız çağıranın, süresi dolmamış eşleşmeyen iletileri.
    private IQueryable<EmailBccMessage> OwnUnmatched(Guid userId, DateTimeOffset now) =>
        context.Data.Set<EmailBccMessage>().AsNoTracking()
            .Where(m => m.UserId == userId && m.Status == EmailBccStatus.Unmatched && (m.ExpiresAt == null || m.ExpiresAt > now));
}
