using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Takip aktivitesi bağlantı sözleşmesinin CRM uygulaması (ADR-0022, dilim 7): aktiviteyi ve istenen kayda bağını kayıt boru hattından açar (izin, kapsam,
/// audit, olay). Bağ kurulamazsa aktivite yine kalır. Atanan kullanıcı boşsa aktivite çağıran kullanıcıya açılır; kayıt sorumlusu çağıranın atama
/// kapsamı dışındaysa istenen kullanıcıya, o da olmazsa çağırana açılır.
/// <para>
/// <b>Idempotency</b> (ADR-0027, Dilim 3): <see cref="FollowUpRequest.IdempotencyKey"/> verilirse aktivite <c>(externalSource = "automation", externalId = anahtar)</c>
/// ile açılır; bu çift veritabanında tekildir (filtreli benzersiz indeks), böylece en az bir kez teslim eden çağıran ikinci aktivite açamaz: anahtar zaten varsa
/// mevcut aktivite döner, eşzamanlı iki çağrıdan kaybeden de aynı yolla mevcut olanı bulur. Anahtar yalnızca bu yoldan, iş akışı kapısı iç çağrı için açılarak yazılır.
/// </para>
/// </summary>
internal sealed class CrmFollowUpActivities(IRecordPipeline pipeline, IModuleData data, ActivityWorkflowGate gate, ITenantMembers members) : IFollowUpActivities
{
    /// <summary>İdempotent aktivitelerin <c>externalSource</c> değeri.</summary>
    public const string AutomationSource = "automation";

    public async Task<FollowUpResult> CreateAsync(FollowUpRequest request, CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey;
        if (key is not null)
        {
            if (key.Length > Activity.ExternalIdMaxLength)
            {
                return new FollowUpResult(null, "Idempotency anahtarı çok uzun.");
            }

            if (await ExistingAsync(key, cancellationToken) is { } existing)
            {
                return new FollowUpResult(existing, null, AlreadyExisted: true);
            }
        }

        var values = new JsonObject
        {
            ["type"] = string.IsNullOrWhiteSpace(request.ActivityType) ? "FollowUp" : request.ActivityType,
            ["subject"] = request.Subject.Length > 200 ? request.Subject[..200] : request.Subject,
            ["dueAt"] = new DateTimeOffset(request.DueDate.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero).ToString("O", CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            values["notes"] = request.Description.Length > 2000 ? request.Description[..2000] : request.Description;
        }

        var (linkKey, linkId) = await ResolveLinkAsync(request.LinkedEntityKey, request.LinkedRecordId, cancellationToken);
        var assigneeId = request.AssigneeId;
        if (request.AssignToLinkedRecordOwner
            && await LinkedOwnerAsync(linkKey, linkId, cancellationToken) is { } recordOwner
            && await members.IsActiveMemberAsync(recordOwner, cancellationToken))
        {
            assigneeId = recordOwner;
        }

        if (key is not null)
        {
            values["externalSource"] = AutomationSource;
            values["externalId"] = key;
        }

        RecordResult<RecordData> created;
        using (key is null ? null : gate.Open(CrmModule.Permissions.ActivitiesWrite))
        {
            created = await CreateActivityAsync(values, assigneeId, cancellationToken);

            // Kayıt sorumlusu çağıranın atama kapsamı dışındaysa istenen kullanıcıya, o da olmazsa çağırana açılır. Reddedilen oluşturmanın
            // bekleyen değişiklikleri boru hattınca atılır.
            if (request.AssignToLinkedRecordOwner && IsOwnerRejected(created))
            {
                if (assigneeId != request.AssigneeId)
                {
                    assigneeId = request.AssigneeId;
                    created = await CreateActivityAsync(values, assigneeId, cancellationToken);
                }

                if (assigneeId is not null && IsOwnerRejected(created))
                {
                    created = await CreateActivityAsync(values, null, cancellationToken);
                }
            }
        }

        if (!created.IsSuccess)
        {
            // Eşzamanlı ikinci çağrı benzersiz indekse takılmış olabilir: kazananın aktivitesi varsa onu döndür.
            if (key is not null && await ExistingAsync(key, cancellationToken) is { } raced)
            {
                return new FollowUpResult(raced, null, AlreadyExisted: true);
            }

            return new FollowUpResult(null, created.Error!.Message, created.Error.Code is RecordErrorCode.FeatureNotLicensed or RecordErrorCode.NoActiveTenant);
        }

        var linked = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.ActivityLink, null, new JsonObject
        {
            ["activityId"] = created.Value!.Id.ToString(),
            ["entityKey"] = linkKey,
            ["recordId"] = linkId.ToString(),
            ["isPrimary"] = false,
        }), cancellationToken);
        return new FollowUpResult(created.Value.Id, null, LinkFailed: !linked.IsSuccess);
    }

    private async Task<RecordResult<RecordData>> CreateActivityAsync(JsonObject template, Guid? ownerId, CancellationToken cancellationToken)
    {
        JsonObject values = template.DeepClone().AsObject();
        if (ownerId is { } owner)
        {
            values["ownerId"] = owner.ToString();
        }

        return await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.Activity, null, values), cancellationToken);
    }

    private static bool IsOwnerRejected(RecordResult<RecordData> result) =>
        !result.IsSuccess && result.Error!.FieldErrors?.Any(e => e.Field == "ownerId") == true;

    /// <summary>Aktivite istenen kayda bağlı mı? İlk deneme bağ kurulmadan kesilmiş olabilir; bağ burada onarılmaz (ADR-0022).</summary>
    public async Task<bool> IsLinkedAsync(Guid activityId, string entityKey, Guid recordId, CancellationToken cancellationToken)
    {
        var (key, id) = await ResolveLinkAsync(entityKey, recordId, cancellationToken);
        return await data.Set<ActivityLink>().AsNoTracking()
            .AnyAsync(l => l.ActivityId == activityId && l.EntityKey == key && l.RecordId == id, cancellationToken);
    }

    /// <summary>Ortak firma/kişi kimliğini (core.party, core.person) CRM firma/kişi kaydına çevirir; bulunamazsa ya da başka anahtarsa olduğu gibi bırakır.</summary>
    private async Task<(string Key, Guid Id)> ResolveLinkAsync(string key, Guid id, CancellationToken cancellationToken)
    {
        if (key == SharedEntities.Party
            && await data.Set<Company>().AsNoTracking().Where(c => c.PartyId == id).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken) is { } companyId)
        {
            return (CrmModule.Entities.Company, companyId);
        }

        if (key == SharedEntities.Person
            && await data.Set<Contact>().AsNoTracking().Where(c => c.PersonId == id).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken) is { } contactId)
        {
            return (CrmModule.Entities.Contact, contactId);
        }

        return (key, id);
    }

    private async Task<Guid?> LinkedOwnerAsync(string key, Guid id, CancellationToken cancellationToken)
    {
        if (key == CrmModule.Entities.Company)
        {
            return await data.Set<Company>().AsNoTracking().Where(c => c.Id == id).Select(c => c.OwnerId).FirstOrDefaultAsync(cancellationToken);
        }

        if (key == CrmModule.Entities.Contact)
        {
            // Firmaya bağlı kişinin kendi sorumlusu yoksa firmanınki.
            var contact = await data.Set<Contact>().AsNoTracking().Where(c => c.Id == id)
                .Select(c => new { c.OwnerId, c.CompanyId }).FirstOrDefaultAsync(cancellationToken);
            return contact?.OwnerId ?? (contact?.CompanyId is { } companyId
                ? await data.Set<Company>().AsNoTracking().Where(c => c.Id == companyId).Select(c => c.OwnerId).FirstOrDefaultAsync(cancellationToken)
                : null);
        }

        return key == CrmModule.Entities.Lead
            ? await data.Set<Lead>().AsNoTracking().Where(l => l.Id == id).Select(l => l.OwnerId).FirstOrDefaultAsync(cancellationToken)
            : null;
    }

    private async Task<Guid?> ExistingAsync(string key, CancellationToken cancellationToken) =>
        await data.Set<Activity>().AsNoTracking()
            .Where(a => a.ExternalSource == AutomationSource && a.ExternalId == key)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>
/// Aktivite anahtarı önekiyle açılmış takip aktivitelerinin sorgusu. Veri kapsamı uygulanmaz; yalnızca kimlik ve açık bilgisi döner.
/// </summary>
internal sealed class CrmFollowUpActivityLookup(IModuleData data, ICurrentAccess access) : IFollowUpActivityLookup
{
    public async Task<IReadOnlyList<FollowUpState>?> FindByKeyPrefixAsync(string keyPrefix, CancellationToken cancellationToken)
    {
        if (!await access.IsModuleEnabledAsync(CrmModule.ModuleKey, cancellationToken))
        {
            return null;
        }

        var rows = await data.Set<Activity>().AsNoTracking()
            .Where(a => a.ExternalSource == CrmFollowUpActivities.AutomationSource && a.ExternalId!.StartsWith(keyPrefix))
            .Select(a => new { a.ExternalId, a.Id, a.Status })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new FollowUpState(r.ExternalId!, r.Id, Activities.ActivityStatus.IsOpen(r.Status)))];
    }
}

/// <summary>"crm.follow-up" kimliğinin izin çapası (başka modüllerin zamanlanmış işleri adına aktivite açar); olay işlemez.</summary>
internal sealed class CrmFollowUpAnchor : Modulix.Core.Contracts.Events.IEventSubscriber
{
    public Task HandleAsync(Modulix.Core.Contracts.Events.EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
