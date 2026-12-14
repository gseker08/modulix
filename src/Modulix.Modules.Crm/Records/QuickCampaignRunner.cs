using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Hızlı kampanyayı eşzamanlı çalıştırır: seçili her hedef için kayıt boru hattından bir aktivite açar. Hedef okuması çağıranın kapsamıyla
/// yapılır (göremediği hedef "atlandı: not-found"); her aktivite boru hattından <c>crm.activities.write</c> iziyle oluşur (denetim kaydı, olay
/// dahil). Hedefler birbirinden bağımsızdır: biri başarısız olsa diğerleri sürer, sonuç Completed (hepsi oluştu) ya da Partial olur.
/// Önce kampanya kaydı sayaçsız açılır, sonda sayaçlar ve durum güncellenir (created + skipped + failed = total). Doğrulama hatasında hiçbir şey yazılmaz.
/// </summary>
internal sealed class QuickCampaignRunner(
    CrmStoreContext context, IRecordPipeline pipeline, QuickCampaignGate gate, ActivityWorkflowGate activityGate)
{
    public async Task<RecordResult<QuickCampaignResultDto>> RunAsync(RunQuickCampaignRequest request, CancellationToken cancellationToken)
    {
        // Yetki: çalıştırmak için etkinlik yazma izni; belirli kullanıcıya atamak için ayrıca atama izni.
        if (!await context.Permissions.HasPermissionAsync(CrmModule.Permissions.QuickCampaignsRun, cancellationToken)
            || !await context.Permissions.HasPermissionAsync(CrmModule.Permissions.ActivitiesWrite, cancellationToken)
            || (request.OwnerMode == QuickCampaignOwnerMode.User
                && !await context.Permissions.HasPermissionAsync(CrmModule.Permissions.ActivitiesAssign, cancellationToken)))
        {
            return RecordResult<QuickCampaignResultDto>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
        }

        string name = request.Name?.Trim() ?? string.Empty;
        string subject = request.Subject?.Trim() ?? string.Empty;
        string? body = string.IsNullOrWhiteSpace(request.Body) ? null : request.Body.Trim();
        // Tekilleştirmeden önce ham üst sınır: çok büyük gövde bellekte işlenmez (aşan liste aşağıda sınır hatası alır).
        List<Guid> targetIds = [.. (request.TargetIds ?? []).Take((QuickCampaign.MaxTargets * 5) + 1).Distinct()];

        List<RecordFieldError> errors = [];
        if (name.Length == 0)
        {
            errors.Add(new RecordFieldError("name", ServerMessages.Validation.Required));
        }
        else if (name.Length > QuickCampaign.NameMaxLength)
        {
            errors.Add(new RecordFieldError("name", ServerMessages.Validation.MaxLength(QuickCampaign.NameMaxLength)));
        }

        if (subject.Length == 0)
        {
            errors.Add(new RecordFieldError("subject", ServerMessages.Validation.Required));
        }
        else if (subject.Length > QuickCampaign.SubjectMaxLength)
        {
            errors.Add(new RecordFieldError("subject", ServerMessages.Validation.MaxLength(QuickCampaign.SubjectMaxLength)));
        }

        if (body is { } text && text.Length > QuickCampaign.BodyMaxLength)
        {
            errors.Add(new RecordFieldError("body", ServerMessages.Validation.MaxLength(QuickCampaign.BodyMaxLength)));
        }

        string? activityType = QuickCampaignActivityType.ToActivityType(request.Type ?? string.Empty);
        if (activityType is null)
        {
            errors.Add(new RecordFieldError("type", CrmMessages.QuickCampaign.InvalidType));
        }

        if (!QuickCampaignOwnerMode.All.Contains(request.OwnerMode))
        {
            errors.Add(new RecordFieldError("ownerMode", CrmMessages.QuickCampaign.InvalidOwnerMode));
        }

        if (!QuickCampaignTargetType.All.Contains(request.TargetType))
        {
            errors.Add(new RecordFieldError("targetType", CrmMessages.QuickCampaign.InvalidTargetType));
        }

        if (targetIds.Count == 0)
        {
            errors.Add(new RecordFieldError("targetIds", CrmMessages.QuickCampaign.NoTargets));
        }
        else if (targetIds.Count > QuickCampaign.MaxTargets)
        {
            errors.Add(new RecordFieldError("targetIds", CrmMessages.QuickCampaign.TooManyTargets(QuickCampaign.MaxTargets)));
        }

        // Belirli kullanıcı yalnızca etkin üye olabilir (destek üyeliği etkin sayılmaz).
        if (request.OwnerMode == QuickCampaignOwnerMode.User)
        {
            if (request.OwnerId is not { } ownerId || ownerId == Guid.Empty)
            {
                errors.Add(new RecordFieldError("ownerId", CrmMessages.QuickCampaign.OwnerRequired));
            }
            else if (!await context.Members.IsActiveMemberAsync(ownerId, cancellationToken))
            {
                errors.Add(new RecordFieldError("ownerId", CrmMessages.QuickCampaign.OwnerNotMember));
            }
        }

        if (errors.Count > 0 || context.CurrentUserId is not { } me)
        {
            return RecordResult<QuickCampaignResultDto>.Fail(
                errors.Count > 0 ? RecordErrorCode.ValidationFailed : RecordErrorCode.NoActiveTenant,
                errors.Count > 0 ? ServerMessages.Record.ValidationFailed : ServerMessages.Record.NoActiveTenant,
                errors.Count > 0 ? errors : null);
        }

        // Kampanya kaydı önce, sayaçsız açılır; sonuçlar sonda yazılır.
        RecordResult<RecordData> campaign;
        using (gate.Open(CrmModule.Permissions.QuickCampaignsRun))
        {
            campaign = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.QuickCampaign, null, new JsonObject
            {
                ["name"] = name,
                ["activityType"] = request.Type,
                ["ownerMode"] = request.OwnerMode,
                ["ownerUserId"] = request.OwnerMode == QuickCampaignOwnerMode.User ? request.OwnerId?.ToString() : null,
                ["subject"] = subject,
                ["body"] = body,
                ["dueAt"] = request.DueAt?.ToString("O", CultureInfo.InvariantCulture),
                ["targetType"] = request.TargetType,
                ["status"] = QuickCampaignStatus.Partial,
                ["runBy"] = me.ToString(),
            }), cancellationToken);
        }

        if (!campaign.IsSuccess)
        {
            return RecordResult<QuickCampaignResultDto>.Fail(campaign.Error!);
        }

        Guid campaignId = campaign.Value!.Id;
        long version = campaign.Value.Version;
        List<QuickCampaignSkippedItemDto> notes = [];
        int created = 0;
        int skipped = 0;
        int failed = 0;

        foreach (Guid targetId in targetIds)
        {
            (string Status, string? Reason, Guid? ActivityId, string Name) outcome = await RunTargetAsync(
                request, campaignId, activityType!, subject, body, me, targetId, cancellationToken);

            // Hedef satırı yazılamazsa sonuç yutulmaz: hedef Failed sayılır (aktivite açılmış olabilir; satır bağı kalmaz).
            if (!await WriteTargetAsync(campaignId, request.TargetType, targetId, outcome, cancellationToken))
            {
                outcome = (QuickCampaignTargetStatus.Failed, QuickCampaignReason.ActivityFailed, null, outcome.Name);
            }

            switch (outcome.Status)
            {
                case QuickCampaignTargetStatus.Created:
                    created++;
                    break;
                case QuickCampaignTargetStatus.Skipped:
                    skipped++;
                    notes.Add(new QuickCampaignSkippedItemDto(targetId, outcome.Name, outcome.Status, outcome.Reason));
                    break;
                default:
                    failed++;
                    notes.Add(new QuickCampaignSkippedItemDto(targetId, outcome.Name, outcome.Status, outcome.Reason));
                    break;
            }
        }

        string status = created == targetIds.Count ? QuickCampaignStatus.Completed : QuickCampaignStatus.Partial;
        using (gate.Open(CrmModule.Permissions.QuickCampaignsRun))
        {
            RecordResult<RecordData> finished = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.QuickCampaign, campaignId, new JsonObject
            {
                ["status"] = status,
                ["totalCount"] = targetIds.Count,
                ["createdCount"] = created,
                ["skippedCount"] = skipped,
                ["failedCount"] = failed,
            }, version), CancellationToken.None);

            // Aktiviteler ve hedef satırları yazıldı: özet güncellenemese de sonuç döner (sayaçlar hedef satırlarından okunabilir);
            // istek iptal edilse bile özet yazılsın diye iptal belirteci verilmez.
            _ = finished;
        }

        return RecordResult<QuickCampaignResultDto>.Ok(new QuickCampaignResultDto(campaignId, status, targetIds.Count, created, skipped, failed, notes));
    }

    private async Task<(string Status, string? Reason, Guid? ActivityId, string Name)> RunTargetAsync(
        RunQuickCampaignRequest request, Guid campaignId, string activityType, string subject, string? body, Guid me, Guid targetId,
        CancellationToken cancellationToken)
    {
        string entityKey = request.TargetType switch
        {
            QuickCampaignTargetType.Company => CrmModule.Entities.Company,
            QuickCampaignTargetType.Contact => CrmModule.Entities.Contact,
            _ => CrmModule.Entities.Lead,
        };

        // Kapsam dışı ve olmayan hedef aynı sonucu verir; ad anlık görüntüsü için kimlik yazılır.
        RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(entityKey, targetId), cancellationToken);
        if (!found.IsSuccess)
        {
            return (QuickCampaignTargetStatus.Skipped, QuickCampaignReason.NotFound, null, targetId.ToString());
        }

        string targetName = TargetName(request.TargetType, found.Value!);
        (Guid? RecordOwner, Guid? CompanyId) facts = await ReadFactsAsync(request.TargetType, targetId, cancellationToken);

        Guid owner = me;
        if (request.OwnerMode == QuickCampaignOwnerMode.User)
        {
            owner = request.OwnerId!.Value;
        }
        else if (request.OwnerMode == QuickCampaignOwnerMode.RecordOwner
            && facts.RecordOwner is { } recordOwner && await context.Members.IsActiveMemberAsync(recordOwner, cancellationToken))
        {
            // Kaydın sahibi yoksa ya da etkin üye değilse (pasif, destek) aktivite çalıştırana düşer.
            owner = recordOwner;
        }

        JsonObject values = new()
        {
            ["type"] = activityType,
            ["subject"] = subject,
            ["notes"] = body,
            ["dueAt"] = request.DueAt?.ToString("O", CultureInfo.InvariantCulture),
            ["ownerId"] = owner.ToString(),
            ["quickCampaignId"] = campaignId.ToString(),
        };
        switch (request.TargetType)
        {
            case QuickCampaignTargetType.Company:
                values["companyId"] = targetId.ToString();
                break;
            case QuickCampaignTargetType.Contact:
                values["contactId"] = targetId.ToString();
                if (facts.CompanyId is { } companyId)
                {
                    values["companyId"] = companyId.ToString();
                }

                break;
            default:
                values["leadId"] = targetId.ToString();
                break;
        }

        RecordResult<RecordData> activity;
        using (activityGate.Open(CrmModule.Permissions.ActivitiesWrite))
        {
            activity = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.Activity, null, values), cancellationToken);
        }

        return activity.IsSuccess
            ? (QuickCampaignTargetStatus.Created, null, activity.Value!.Id, targetName)
            : (QuickCampaignTargetStatus.Failed, QuickCampaignReason.ActivityFailed, null, targetName);
    }

    /// <summary>Hedef kaydın sahibi ve (kişide) firması; hedef önce boru hattından okunduğu için kapsam denetimi geçmiştir.</summary>
    private async Task<(Guid? RecordOwner, Guid? CompanyId)> ReadFactsAsync(string targetType, Guid targetId, CancellationToken cancellationToken)
    {
        switch (targetType)
        {
            case QuickCampaignTargetType.Company:
                return (await context.Data.Set<Company>().AsNoTracking().Where(c => c.Id == targetId).Select(c => c.OwnerId).FirstOrDefaultAsync(cancellationToken), null);
            case QuickCampaignTargetType.Contact:
                var contact = await context.Data.Set<Contact>().AsNoTracking().Where(c => c.Id == targetId)
                    .Select(c => new { c.OwnerId, c.CompanyId }).FirstOrDefaultAsync(cancellationToken);
                return (contact?.OwnerId, contact?.CompanyId);
            default:
                return (await context.Data.Set<Lead>().AsNoTracking().Where(l => l.Id == targetId).Select(l => l.OwnerId).FirstOrDefaultAsync(cancellationToken), null);
        }
    }

    private static string TargetName(string targetType, RecordData record)
    {
        string? Text(string field) => record.Values[field]?.GetValue<string>();

        string name = targetType switch
        {
            QuickCampaignTargetType.Company => Text("name") ?? string.Empty,
            QuickCampaignTargetType.Contact => string.Join(' ', new[] { Text("firstName"), Text("lastName") }.Where(n => !string.IsNullOrWhiteSpace(n))),
            _ => Text("subject") ?? string.Empty,
        };
        name = name.Trim();
        if (name.Length == 0)
        {
            name = record.Id.ToString();
        }

        return name.Length > QuickCampaignTarget.TargetNameMaxLength ? name[..QuickCampaignTarget.TargetNameMaxLength] : name;
    }

    private async Task<bool> WriteTargetAsync(
        Guid campaignId, string targetType, Guid targetId, (string Status, string? Reason, Guid? ActivityId, string Name) outcome,
        CancellationToken cancellationToken)
    {
        using IDisposable open = gate.Open(CrmModule.Permissions.QuickCampaignsRun);
        RecordResult<RecordData> written = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.QuickCampaignTarget, null, new JsonObject
        {
            ["quickCampaignId"] = campaignId.ToString(),
            ["targetType"] = targetType,
            ["targetId"] = targetId.ToString(),
            ["targetName"] = outcome.Name,
            ["status"] = outcome.Status,
            ["reason"] = outcome.Reason,
            ["activityId"] = outcome.ActivityId?.ToString(),
        }), cancellationToken);
        return written.IsSuccess;
    }
}
