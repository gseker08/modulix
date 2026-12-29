using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Crm.Contracts.Activities;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Communication;
using Modulix.Modules.Marketing.Contracts;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Records;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Responses;

public interface ICampaignResponses
{
    /// <summary>
    /// Yanıt kaydeder. İletiye bağlı yanıtta teslimat satırı çağıranın görebildiği bir kampanyaya ait ve sağlayıcıya verilmiş (kabul edildi ya da sonucu belirsiz) olmalıdır;
    /// kampanya, çalıştırma ve hedef kimlikleri satırdan kopyalanır. Teslimatsız (elle) yanıtta kampanya ve yanıt veren kayıt çağıranın görebildiği kayıtlar olmalıdır.
    /// </summary>
    Task<RecordResult<RecordData>> RegisterAsync(RegisterCampaignResponseRequest request, CancellationToken cancellationToken);

    /// <summary>Yanıt veren adlarını sayfa başına, tür başına tek sorguyla doldurur; ortak kaydı okuma yetkisi olmayana ve CRM kaydını göremeyene ad verilmez.</summary>
    Task<IReadOnlyList<CampaignResponseDto>> WithResponderNamesAsync(IReadOnlyList<CampaignResponseDto> items, CancellationToken cancellationToken);

    /// <summary>
    /// Yanıt eylemi (<see cref="ResponseActions"/>). Dış etki (lead, aktivite, çıkış kaydı) ile durum değişikliği tek işlemde yapılır; aynı yanıt için eşzamanlı eylemler
    /// kilitle sıralanır, bu yüzden ikinci lead ya da fırsat açılmaz. Lead, fırsat ve aktivite çağıranın CRM yetkisiyle açılır.
    /// <paramref name="companyPartyId"/> yalnızca kişi yanıtından fırsat açarken kullanılır (ve zorunludur).
    /// </summary>
    Task<RecordResult<RecordData>> ActAsync(Guid responseId, string action, string? reason, long? expectedVersion, Guid? companyPartyId, CancellationToken cancellationToken);
}

internal sealed class CampaignResponses(
    IRecordPipeline pipeline,
    IEnumerable<IAddressLookup> lookups,
    IEnumerable<ICampaignLeads> leads,
    IEnumerable<ICampaignOpportunities> opportunities,
    IEnumerable<ICampaignResponderVisibility> responderVisibility,
    IFollowUpActivities followUps,
    IOptOutRecorder optOuts,
    ITransactionLock locks,
    ICurrentAccess permissions,
    ITenantContextAccessor tenant,
    ITenantClock clock,
    DeliveryJournal deliveries,
    SnapshotRecipients labels,
    SegmentWorkflowGate gate,
    TimeProvider time) : ICampaignResponses
{
    private static readonly string[] WritePermissions = [MarketingModule.Permissions.ResponsesWrite];

    public async Task<RecordResult<RecordData>> RegisterAsync(RegisterCampaignResponseRequest request, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(MarketingModule.Permissions.ResponsesWrite, cancellationToken))
        {
            return Fail<RecordData>(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.ResponsesWrite));
        }

        var manual = request.DeliveryId is null;
        var guest = manual && request.ResponderKind == ResponderKinds.New;

        // Kayıtsız kişinin iletişim bilgisini göremeyen kullanıcı giremez de.
        if (guest && !await permissions.HasPermissionAsync(MarketingModule.Permissions.RecipientsRead, cancellationToken))
        {
            return Fail<RecordData>(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.RecipientsRead));
        }

        var errors = new List<RecordFieldError>();
        if (!ResponseKinds.All.Contains(request.Kind))
        {
            errors.Add(new RecordFieldError("kind", MarketingMessages.ResponseService.KindInvalid));
        }

        var note = Limited(request.Note, CampaignResponse.NoteMaxLength, "note", errors, MarketingMessages.Response.NoteTooLong(CampaignResponse.NoteMaxLength));
        var promotionCode = Limited(request.PromotionCode, Campaign.PromotionCodeMaxLength, "promotionCode", errors);
        var channel = Trimmed(request.Channel);
        if (channel is null && manual)
        {
            errors.Add(new RecordFieldError("channel", MarketingMessages.ResponseService.ChannelRequired));
        }
        else if (channel is not null && !ResponseChannels.All.Contains(channel))
        {
            errors.Add(new RecordFieldError("channel", MarketingMessages.ResponseService.ChannelInvalid));
        }

        var now = time.GetUtcNow();
        if (request.ReceivedAt is { } received && received > now.AddMinutes(5))
        {
            errors.Add(new RecordFieldError("receivedAt", MarketingMessages.ResponseService.ReceivedFuture));
        }

        var values = new JsonObject
        {
            ["kind"] = request.Kind,
            ["note"] = note,
            ["receivedAt"] = (request.ReceivedAt ?? now).ToString("O", CultureInfo.InvariantCulture),
            ["status"] = ResponseStatuses.New,
            ["ownerId"] = tenant.Current?.UserId.ToString(),
            ["channel"] = channel,
            ["promotionCode"] = promotionCode,
        };

        if (manual)
        {
            if (request.CampaignId is null)
            {
                errors.Add(new RecordFieldError("campaignId", MarketingMessages.ResponseService.CampaignRequired));
            }

            if (request.ResponderKind is null || !ResponderKinds.All.Contains(request.ResponderKind))
            {
                errors.Add(new RecordFieldError("responderKind", MarketingMessages.ResponseService.ResponderRequired));
            }
            else if (guest)
            {
                AddGuest(request, values, errors);
            }
            else if (request.ResponderId is null)
            {
                errors.Add(new RecordFieldError("responderId", MarketingMessages.ResponseService.ResponderRequired));
            }
        }

        if (errors.Count > 0)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.Invalid, errors);
        }

        Guid campaignId;
        if (manual)
        {
            var named = await ReadAsync(MarketingModule.Entities.Campaign, request.CampaignId!.Value, cancellationToken);
            if (named is null)
            {
                return Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.NotFound.Campaign);
            }

            if (named.Values["isTemplate"]?.GetValue<bool>() == true)
            {
                return Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.Campaign.TemplateBlocked);
            }

            campaignId = request.CampaignId.Value;
            var targetId = Guid.Empty;
            if (!guest)
            {
                targetId = request.ResponderId!.Value;

                // Görünürlük çağıranın izni ve veri kapsamıyla denetlenir; başka tenant'ın kaydı da "bulunamadı"dır.
                if (await ReadAsync(ResponderEntity(request.ResponderKind!), targetId, cancellationToken) is null
                    || (await HiddenRespondersAsync(request.ResponderKind!, [targetId], cancellationToken)).Contains(targetId))
                {
                    return Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.Invalid, ("responderId", MarketingMessages.ResponseService.ResponderNotFound));
                }
            }

            // Teslimat (ve kayıtsız kişide hedef) kimliği gönderilmez: kimlik alanı boş GUID'i kabul etmez, sütun varsayılanı Guid.Empty kalır.
            values["targetId"] = guest ? null : targetId.ToString();
            values["personId"] = request.ResponderKind == ResponderKinds.Person ? targetId.ToString() : null;
            values["responderKind"] = request.ResponderKind;
        }
        else
        {
            // Teslimat satırı ancak çağıranın görebildiği bir çalıştırma ve kampanya üzerinden okunur: erişemediği satır "bulunamadı" gibi yanıtlanır.
            var delivery = await deliveries.FindAsync(request.DeliveryId!.Value, cancellationToken);
            var run = delivery is null ? null : await ReadAsync(MarketingModule.Entities.CampaignRun, delivery.RunId, cancellationToken);
            var campaign = run is null ? null : await ReadAsync(MarketingModule.Entities.Campaign, Guid.Parse(run.Values["campaignId"]!.GetValue<string>()), cancellationToken);
            if (delivery is null || run is null || campaign is null || (request.CampaignId is { } asked && asked != campaign.Id))
            {
                return Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.ResponseService.DeliveryNotFound);
            }

            if (delivery.Status is not (DeliveryStatuses.Accepted or DeliveryStatuses.Unknown))
            {
                return Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.OnlySent, ("deliveryId", MarketingMessages.ResponseService.NotHandedOver));
            }

            campaignId = campaign.Id;
            values["runId"] = run.Id.ToString();
            values["deliveryId"] = delivery.Id.ToString();
            values["targetId"] = delivery.TargetId.ToString();
            values["personId"] = delivery.PersonId?.ToString();
        }

        if (request.SourceActivityId is { } activityId)
        {
            var activity = await ReadAsync(MarketingModule.Entities.CampaignActivity, activityId, cancellationToken);
            if (activity is null || Text(activity.Values["campaignId"]) != campaignId.ToString())
            {
                return Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.Invalid, ("sourceActivityId", MarketingMessages.ResponseService.SourceActivityNotFound));
            }

            values["sourceActivityId"] = activityId.ToString();
        }

        values["campaignId"] = campaignId.ToString();
        using var open = gate.Open(WritePermissions);
        return await pipeline.CreateAsync(new RecordCommand(MarketingModule.Entities.CampaignResponse, null, values), cancellationToken);
    }

    public async Task<IReadOnlyList<CampaignResponseDto>> WithResponderNamesAsync(IReadOnlyList<CampaignResponseDto> items, CancellationToken cancellationToken)
    {
        var companies = await VisibleLabelsAsync(SegmentTarget.Company, Targets(ResponderKinds.Company), cancellationToken);
        var people = await VisibleLabelsAsync(SegmentTarget.Person, Targets(ResponderKinds.Person), cancellationToken);
        return
        [
            .. items.Select(i => i with
            {
                ResponderName = i.ResponderKind switch
                {
                    ResponderKinds.Company => companies.GetValueOrDefault(i.TargetId),
                    ResponderKinds.Person => people.GetValueOrDefault(i.TargetId),
                    ResponderKinds.New => GuestName(i),
                    _ => null,
                },
            }),
        ];

        List<Guid> Targets(string kind) => [.. items.Where(i => i.ResponderKind == kind).Select(i => i.TargetId).Distinct()];
    }

    public async Task<RecordResult<RecordData>> ActAsync(Guid responseId, string action, string? reason, long? expectedVersion, Guid? companyPartyId, CancellationToken cancellationToken)
    {
        if (!ResponseActions.All.Contains(action))
        {
            return Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.UnknownAction, ("action", MarketingMessages.ResponseService.ActionInvalid));
        }

        if (!await permissions.HasPermissionAsync(MarketingModule.Permissions.ResponsesWrite, cancellationToken))
        {
            return Fail<RecordData>(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.ResponsesWrite));
        }

        var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (ResponseTransitions.NeedsReason(action) && text is null)
        {
            return Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.ReasonRequired, ("reason", MarketingMessages.ResponseService.ReasonRequiredDetail));
        }

        if (text?.Length > CampaignResponse.ReasonMaxLength)
        {
            return Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.ReasonTooLong, ("reason", MarketingMessages.ResponseService.ReasonMax(CampaignResponse.ReasonMaxLength)));
        }

        // Okuma çağıranın izni ve veri kapsamıyla yapılır; görmediği yanıt "bulunamadı"dır.
        if (await ReadAsync(MarketingModule.Entities.CampaignResponse, responseId, cancellationToken) is null)
        {
            return Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.ResponseService.NotFound);
        }

        return await pipeline.RunAtomicAsync(async ct =>
        {
            await locks.AcquireAsync($"marketing-response:{tenant.Current!.TenantId:N}:{responseId:N}", ct);

            // Kilit alındıktan sonra yeniden okunur: eşzamanlı eylem durumu değiştirmiş olabilir.
            var loaded = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.CampaignResponse, responseId), ct);
            if (!loaded.IsSuccess)
            {
                return loaded;
            }

            var response = ResponseState.From(loaded.Value!);
            if (!ResponseTransitions.Allowed(action, response.Status, response.Kind))
            {
                return Fail<RecordData>(RecordErrorCode.Conflict, NotAllowedMessage(action, response));
            }

            var now = time.GetUtcNow();
            var userId = tenant.Current?.UserId;
            var values = new JsonObject { ["status"] = ResponseTransitions.Next(action, response.Status), ["updatedBy"] = userId?.ToString() };

            switch (action)
            {
                case ResponseActions.Take:
                    values["ownerId"] = userId?.ToString();
                    break;

                case ResponseActions.Close:
                    values["closedReason"] = text;
                    break;

                case ResponseActions.Reopen:
                    values["closedReason"] = null;
                    break;

                case ResponseActions.ConvertToLead:
                {
                    if (ResponseTransitions.IsConverted(response.LeadId, response.OpportunityId))
                    {
                        return Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.AlreadyConverted);
                    }

                    var lead = await ConvertAsync(response, ct);
                    if (lead.Failure is { } failure)
                    {
                        return failure;
                    }

                    values["leadId"] = lead.LeadId!.Value.ToString();
                    break;
                }

                case ResponseActions.ConvertToOpportunity:
                {
                    if (ResponseTransitions.IsConverted(response.LeadId, response.OpportunityId))
                    {
                        return Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.AlreadyConverted);
                    }

                    var opportunity = await OpportunityAsync(response, companyPartyId, ct);
                    if (opportunity.Failure is { } failure)
                    {
                        return failure;
                    }

                    values["opportunityId"] = opportunity.OpportunityId!.Value.ToString();
                    break;
                }

                case ResponseActions.CreateActivity:
                {
                    if (response.ActivityId is not null)
                    {
                        return Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.ActivityExists);
                    }

                    var activity = await ActivityAsync(response, ct);
                    if (activity.Failure is { } failure)
                    {
                        return failure;
                    }

                    values["activityId"] = activity.ActivityId!.Value.ToString();
                    break;
                }

                case ResponseActions.ApplyOptOut:
                {
                    var applied = await OptOutAsync(response, ct);
                    if (applied is { } failure)
                    {
                        return failure;
                    }

                    values["optOutAppliedAt"] = now.ToString("O", CultureInfo.InvariantCulture);
                    values["closedReason"] = "Çıkış uygulandı";
                    break;
                }
            }

            using var open = gate.Open(WritePermissions);
            return await pipeline.UpdateAsync(new RecordCommand(MarketingModule.Entities.CampaignResponse, responseId, values, expectedVersion), ct);
        }, cancellationToken);
    }

    // ---- Dış etkiler ----

    private async Task<(Guid? LeadId, RecordResult<RecordData>? Failure)> ConvertAsync(ResponseState response, CancellationToken cancellationToken)
    {
        var context = await ContextAsync(response, cancellationToken);
        if (context.Failure is { } contextFailure)
        {
            return (null, contextFailure);
        }

        var campaign = context.Campaign!;
        if (response.ResponderKind == ResponderKinds.New && await GuestDeniedAsync(cancellationToken) is { } denied)
        {
            return (null, denied);
        }

        // Kampanya zaten bir lead'e gönderildiyse ya da yanıt veren bir lead'se yanıt o lead'e bağlanır; yeni lead açılmaz. Lead çağıranın boru hattı yetkisiyle okunabilmelidir.
        var existingLead = context.Delivery is null ? response.ResponderKind == ResponderKinds.Lead : campaign.Target == SegmentTarget.Lead;
        if (existingLead)
        {
            var leadId = context.Delivery?.TargetId ?? response.TargetId;
            return await ReadAsync(MarketingModule.ExternalEntities.Lead, leadId, cancellationToken) is null
                ? (null, Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.ResponseService.LeadNotFound))
                : (leadId, null);
        }

        if (leads.FirstOrDefault() is not { } creator)
        {
            return (null, Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.LeadModuleMissing));
        }

        string? first, last, company, email, phone;
        if (context.Delivery is { } delivery)
        {
            var contact = await ContactAsync(campaign, delivery, cancellationToken);
            (first, last) = PersonNames.Split(contact.PersonName);
            company = contact.CompanyName;
            email = campaign.Channel == CommunicationChannel.Email ? contact.Address : null;
            phone = campaign.Channel == CommunicationChannel.Email ? null : contact.Address;
        }
        else if (response.ResponderKind == ResponderKinds.New)
        {
            (first, last, company, email, phone) = (response.GuestFirstName, response.GuestLastName, response.GuestCompanyName, response.GuestEmail, response.GuestPhone);
        }
        else
        {
            // Kayıtlı firma ya da kişi: yalnızca adı taşınır; iletişim bilgisi kaydın kendisindedir.
            var isCompany = response.ResponderKind == ResponderKinds.Company;
            var label = (await VisibleLabelsAsync(isCompany ? SegmentTarget.Company : SegmentTarget.Person, [response.TargetId], cancellationToken)).GetValueOrDefault(response.TargetId);
            if (label is null || await ReadAsync(ResponderEntity(response.ResponderKind!), response.TargetId, cancellationToken) is null)
            {
                return (null, Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.ResponseService.ResponderNotFound));
            }

            (first, last) = PersonNames.Split(isCompany ? null : label);
            (company, email, phone) = (isCompany ? label : null, null, null);
        }

        var (source, medium, name) = UtmRules.Resolve(campaign.UtmSource, campaign.UtmMedium, campaign.UtmCampaign, campaign.Channel.ToString(), campaign.Code);
        var result = await creator.CreateAsync(new CampaignLeadRequest(
            $"Kampanya yanıtı: {campaign.Name}",
            response.Note,
            first,
            last,
            company,
            email,
            phone,
            response.OwnerId,
            $"Kampanya: {campaign.Name}",
            source,
            medium,
            name,
            campaign.Id), cancellationToken);
        if (result.IsCreated)
        {
            return (result.LeadId, null);
        }

        return (null, Fail<RecordData>(
            result.Forbidden ? RecordErrorCode.PermissionDenied : RecordErrorCode.Conflict,
            result.Unavailable ? MarketingMessages.ResponseService.LeadModuleClosed : result.Error is { } leadError ? (ServerMessage)leadError : MarketingMessages.ResponseService.LeadOpenFailed));
    }

    /// <summary>Firma yanıtında fırsat o firmaya, kişi yanıtında seçilen firmaya açılır; lead ve kayıtsız kişi yanıtında fırsat açılmaz (önce lead yolu).</summary>
    private async Task<(Guid? OpportunityId, RecordResult<RecordData>? Failure)> OpportunityAsync(ResponseState response, Guid? companyPartyId, CancellationToken cancellationToken)
    {
        var context = await ContextAsync(response, cancellationToken);
        if (context.Failure is { } contextFailure)
        {
            return (null, contextFailure);
        }

        // İletiye bağlı yanıtta yanıt verenin türü kampanyanın hedef türüdür.
        var campaign = context.Campaign!;
        var target = context.Delivery is null
            ? response.ResponderKind switch { ResponderKinds.Company => SegmentTarget.Company, ResponderKinds.Person => SegmentTarget.Person, _ => (SegmentTarget?)null }
            : campaign.Target;
        if (target is not (SegmentTarget.Company or SegmentTarget.Person))
        {
            return (null, Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.OpportunityNeedsCompany));
        }

        var responderId = context.Delivery?.TargetId ?? response.TargetId;
        var isCompany = target == SegmentTarget.Company;
        if ((isCompany ? responderId : companyPartyId) is not { } company)
        {
            return (null, Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.Invalid, ("companyPartyId", MarketingMessages.ResponseService.CompanyRequired)));
        }

        if (opportunities.FirstOrDefault() is not { } creator)
        {
            return (null, Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.OpportunityModuleMissing));
        }

        var label = (await VisibleLabelsAsync(target.Value, [responderId], cancellationToken)).GetValueOrDefault(responderId);
        var result = await creator.CreateAsync(new CampaignOpportunityRequest(
            label is null ? campaign.Name : $"{campaign.Name}: {label}",
            response.Note,
            company,
            isCompany ? response.PersonId : responderId,
            response.OwnerId,
            campaign.Id), cancellationToken);
        if (result.IsCreated)
        {
            return (result.OpportunityId, null);
        }

        if (result.CompanyNotFound)
        {
            return (null, Fail<RecordData>(RecordErrorCode.ValidationFailed, MarketingMessages.ResponseService.Invalid, ("companyPartyId", MarketingMessages.ResponseService.CompanyNotFound)));
        }

        return (null, Fail<RecordData>(
            result.Forbidden ? RecordErrorCode.PermissionDenied : RecordErrorCode.Conflict,
            result.Unavailable ? MarketingMessages.ResponseService.OpportunityModuleClosed : result.Error is { } opportunityError ? (ServerMessage)opportunityError : MarketingMessages.ResponseService.OpportunityOpenFailed));
    }

    private async Task<(Guid? ActivityId, RecordResult<RecordData>? Failure)> ActivityAsync(ResponseState response, CancellationToken cancellationToken)
    {
        var context = await ContextAsync(response, cancellationToken);
        if (context.Failure is { } contextFailure)
        {
            return (null, contextFailure);
        }

        var due = (await clock.GetAsync(cancellationToken)).Today.AddDays(1);
        var (linkKey, linkId) = response.LeadId is { } leadId ? (MarketingModule.ExternalEntities.Lead, leadId) : (MarketingModule.Entities.CampaignResponse, response.Id);
        var result = await followUps.CreateAsync(new FollowUpRequest(
            $"Kampanya yanıtı: {context.Campaign!.Name}",
            response.Note,
            due,
            response.OwnerId,
            linkKey,
            linkId), cancellationToken);
        return result.IsCreated
            ? (result.ActivityId, null)
            : (null, Fail<RecordData>(RecordErrorCode.Conflict, result.Unavailable ? MarketingMessages.ResponseService.ActivityModuleClosed : result.Error is { } activityError ? (ServerMessage)activityError : MarketingMessages.ResponseService.ActivityOpenFailed));
    }

    private async Task<RecordResult<RecordData>?> OptOutAsync(ResponseState response, CancellationToken cancellationToken)
    {
        var context = await ContextAsync(response, cancellationToken);
        if (context.Failure is { } contextFailure)
        {
            return contextFailure;
        }

        // Adres, gönderilen iletinin iletişim noktasından çözülür (başka bir adres değil); elle yanıtta kampanya kanalındaki adres, girilen bilgiden ya da lead'den alınır.
        // Çözülemiyorsa çıkış uygulanmış gibi gösterilmez.
        var campaign = context.Campaign!;
        string? address;
        if (context.Delivery is { } delivery)
        {
            address = (await ContactAsync(campaign, delivery, cancellationToken)).Address;
        }
        else if (response.ResponderKind == ResponderKinds.New)
        {
            if (await GuestDeniedAsync(cancellationToken) is { } denied)
            {
                return denied;
            }

            address = campaign.Channel == CommunicationChannel.Email ? response.GuestEmail : response.GuestPhone;
        }
        else if (response.ResponderKind == ResponderKinds.Lead)
        {
            if (await ReadAsync(MarketingModule.ExternalEntities.Lead, response.TargetId, cancellationToken) is null)
            {
                return Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.ResponseService.LeadNotFound);
            }

            address = await AddressAsync(SegmentTarget.Lead, campaign.Channel, response.TargetId, null, cancellationToken);
        }
        else
        {
            return Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.OptOutNeedsDelivery);
        }

        if (address is null || CommunicationAddress.Normalize(campaign.Channel, address) is null)
        {
            return Fail<RecordData>(RecordErrorCode.Conflict, MarketingMessages.ResponseService.AddressUnresolvable);
        }

        await optOuts.RecordAsync(campaign.Channel, address, "Kampanya yanıtı: iletişim istemiyorum", cancellationToken);
        return null;
    }

    // ---- Yardımcılar ----

    private sealed record CampaignState(Guid Id, string Code, string Name, SegmentTarget Target, CommunicationChannel Channel, string? UtmSource, string? UtmMedium, string? UtmCampaign);

    private sealed record ResponseContext(CampaignState? Campaign, CampaignDelivery? Delivery, RecordResult<RecordData>? Failure);

    private async Task<ResponseContext> ContextAsync(ResponseState response, CancellationToken cancellationToken)
    {
        var data = await ReadAsync(MarketingModule.Entities.Campaign, response.CampaignId, cancellationToken);
        var delivery = CampaignResponse.HasDelivery(response.DeliveryId) ? await deliveries.FindAsync(response.DeliveryId, cancellationToken) : null;
        if (data is null || (delivery is null && CampaignResponse.HasDelivery(response.DeliveryId)))
        {
            return new ResponseContext(null, null, Fail<RecordData>(RecordErrorCode.NotFound, MarketingMessages.ResponseService.CampaignOrDeliveryMissing));
        }

        var v = data.Values;
        return new ResponseContext(
            new CampaignState(
                data.Id, v["code"]!.GetValue<string>(), v["name"]!.GetValue<string>(), Enum.Parse<SegmentTarget>(v["target"]!.GetValue<string>()),
                Enum.Parse<CommunicationChannel>(v["channel"]!.GetValue<string>()), Text(v["utmSource"]), Text(v["utmMedium"]), Text(v["utmCampaign"])),
            delivery,
            null);
    }

    private sealed record ContactInfo(string? Address, string? PersonName, string? CompanyName);

    /// <summary>Gönderilen iletinin adresi ve kişi/firma adları. Adlar yalnızca çağıranın ortak kaydı okuma yetkisi varsa dolar; adres iletişim noktası artık yoksa null.</summary>
    private async Task<ContactInfo> ContactAsync(CampaignState campaign, CampaignDelivery delivery, CancellationToken cancellationToken)
    {
        var address = await AddressAsync(campaign.Target, campaign.Channel, delivery.TargetId, delivery.ContactPointId, cancellationToken);

        string? company = null;
        string? person = null;
        if (campaign.Target == SegmentTarget.Company)
        {
            company = (await labels.LabelsAsync(SegmentTarget.Company, [delivery.TargetId], cancellationToken)).GetValueOrDefault(delivery.TargetId);
            if (delivery.PersonId is { } personId)
            {
                person = (await labels.LabelsAsync(SegmentTarget.Person, [personId], cancellationToken)).GetValueOrDefault(personId);
            }
        }
        else if (campaign.Target == SegmentTarget.Person)
        {
            person = (await labels.LabelsAsync(SegmentTarget.Person, [delivery.TargetId], cancellationToken)).GetValueOrDefault(delivery.TargetId);
        }

        return new ContactInfo(address, person, company);
    }

    private async Task<string?> AddressAsync(SegmentTarget target, CommunicationChannel channel, Guid targetId, Guid? contactPointId, CancellationToken cancellationToken) =>
        lookups.FirstOrDefault(l => l.Supports(target)) is { } lookup
            ? (await lookup.LookupAsync(target, channel, [new AddressLookup(targetId, contactPointId)], cancellationToken)).FirstOrDefault()?.Address
            : null;

    /// <summary>Kayıtsız kişinin iletişim bilgisi izinsize maskelidir; maskeli (boş) değerle işlem yapılmaz.</summary>
    private async Task<RecordResult<RecordData>?> GuestDeniedAsync(CancellationToken cancellationToken) =>
        await permissions.HasPermissionAsync(MarketingModule.Permissions.RecipientsRead, cancellationToken)
            ? null
            : Fail<RecordData>(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(MarketingModule.Permissions.RecipientsRead));

    private static void AddGuest(RegisterCampaignResponseRequest request, JsonObject values, List<RecordFieldError> errors)
    {
        var first = Limited(request.GuestFirstName, CampaignResponse.GuestNameMaxLength, "guestFirstName", errors);
        var last = Limited(request.GuestLastName, CampaignResponse.GuestNameMaxLength, "guestLastName", errors);
        var company = Limited(request.GuestCompanyName, CampaignResponse.GuestCompanyNameMaxLength, "guestCompanyName", errors);
        var email = Limited(request.GuestEmail, CampaignResponse.GuestEmailMaxLength, "guestEmail", errors);
        var phone = Limited(request.GuestPhone, CampaignResponse.GuestPhoneMaxLength, "guestPhone", errors);
        if (last is null && company is null)
        {
            errors.Add(new RecordFieldError("guestLastName", MarketingMessages.ResponseService.GuestNameRequired));
        }

        if (email is null && phone is null)
        {
            errors.Add(new RecordFieldError("guestEmail", MarketingMessages.ResponseService.GuestContactRequired));
        }

        if (email is not null && CommunicationAddress.Normalize(CommunicationChannel.Email, email) is null)
        {
            errors.Add(new RecordFieldError("guestEmail", MarketingMessages.ResponseService.EmailInvalid));
        }

        if (phone is not null && CommunicationAddress.Normalize(CommunicationChannel.Phone, phone) is null)
        {
            errors.Add(new RecordFieldError("guestPhone", MarketingMessages.ResponseService.PhoneInvalid));
        }

        values["guestFirstName"] = first;
        values["guestLastName"] = last;
        values["guestCompanyName"] = company;
        values["guestEmail"] = email;
        values["guestPhone"] = phone;
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Limited(string? value, int max, string field, List<RecordFieldError> errors, ServerMessage? message = null)
    {
        var text = Trimmed(value);
        if (text?.Length > max)
        {
            errors.Add(new RecordFieldError(field, message ?? MarketingMessages.ResponseService.TooLong(max)));
        }

        return text;
    }

    /// <summary>Firma/kişi yanıt verenlerden, CRM kaydı olup çağıranın göremedikleri; sağlayan modül yoksa boş.</summary>
    private async Task<IReadOnlySet<Guid>> HiddenRespondersAsync(string kind, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        responderVisibility.FirstOrDefault() is not { } visibility ? new HashSet<Guid>()
            : kind == ResponderKinds.Company ? await visibility.HiddenCompaniesAsync(ids, cancellationToken)
            : kind == ResponderKinds.Person ? await visibility.HiddenPeopleAsync(ids, cancellationToken)
            : new HashSet<Guid>();

    /// <summary>Ortak kayıt adları; CRM kaydını göremeyene ad verilmez (tür başına tek görünürlük çağrısı).</summary>
    private async Task<IReadOnlyDictionary<Guid, string?>> VisibleLabelsAsync(SegmentTarget target, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var names = await labels.LabelsAsync(target, ids, cancellationToken);
        if (names.Count == 0)
        {
            return names;
        }

        var hidden = await HiddenRespondersAsync(target == SegmentTarget.Company ? ResponderKinds.Company : ResponderKinds.Person, ids, cancellationToken);
        return names.Where(n => !hidden.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value);
    }

    private static string ResponderEntity(string kind) => kind switch
    {
        ResponderKinds.Company => SharedEntities.Party,
        ResponderKinds.Person => SharedEntities.Person,
        _ => MarketingModule.ExternalEntities.Lead,
    };

    private static string? GuestName(CampaignResponseDto item)
    {
        var person = $"{item.GuestFirstName} {item.GuestLastName}".Trim();
        return person.Length > 0 ? person : item.GuestCompanyName;
    }

    private async Task<RecordData?> ReadAsync(string entityKey, Guid id, CancellationToken cancellationToken)
    {
        var result = await pipeline.GetAsync(new RecordRef(entityKey, id), cancellationToken);
        return result.IsSuccess ? result.Value : null;
    }

    private static string? Text(JsonNode? node) => node is null ? null : node.GetValue<string>();

    private static string NotAllowedMessage(string action, ResponseState response) => action switch
    {
        ResponseActions.ConvertToLead when !ResponseTransitions.CanBecomeLead(response.Kind) => "Bu yanıt türü müşteri adayına dönüştürülemez (yalnızca ilgi, soru ve görüşme talebi).",
        ResponseActions.ApplyOptOut when response.Kind != ResponseKinds.OptOut => "Çıkış yalnızca 'iletişim istemiyorum' türündeki yanıttan uygulanır.",
        ResponseActions.ConvertToOpportunity when !ResponseTransitions.CanBecomeLead(response.Kind) => "Bu yanıt türü fırsata dönüştürülemez (yalnızca ilgi, soru ve görüşme talebi).",
        _ => $"'{StatusText(response.Status)}' durumundaki yanıtta bu işlem yapılamaz.",
    };

    private static string StatusText(string status) => status switch
    {
        ResponseStatuses.New => "yeni",
        ResponseStatuses.InProgress => "işlemde",
        ResponseStatuses.Converted => "Dönüştürüldü",
        _ => "kapalı",
    };

    private static RecordResult<T> Fail<T>(RecordErrorCode code, ServerMessage message, params (string Field, ServerMessage Message)[] fields) =>
        RecordResult<T>.Fail(code, message, fields.Length == 0 ? null : [.. fields.Select(f => new RecordFieldError(f.Field, f.Message))]);

    private sealed record ResponseState(Guid Id, Guid CampaignId, Guid DeliveryId, string Kind, string Status, string? Note, Guid? OwnerId, Guid? LeadId, Guid? ActivityId)
    {
        public Guid TargetId { get; init; }

        public string? ResponderKind { get; init; }

        public Guid? OpportunityId { get; init; }

        public Guid? PersonId { get; init; }

        public string? GuestFirstName { get; init; }

        public string? GuestLastName { get; init; }

        public string? GuestCompanyName { get; init; }

        // Maskelenen (izinsiz) alanlar kayıtta hiç bulunmaz; indeksleyici null verir.
        public string? GuestEmail { get; init; }

        public string? GuestPhone { get; init; }

        public static ResponseState From(RecordData data)
        {
            var v = data.Values;
            return new ResponseState(
                data.Id,
                Guid.Parse(v["campaignId"]!.GetValue<string>()),
                Guid.Parse(v["deliveryId"]!.GetValue<string>()),
                v["kind"]!.GetValue<string>(),
                v["status"]!.GetValue<string>(),
                Text(v["note"]),
                GuidOrNull(v["ownerId"]),
                GuidOrNull(v["leadId"]),
                GuidOrNull(v["activityId"]))
            {
                TargetId = Guid.Parse(v["targetId"]!.GetValue<string>()),
                ResponderKind = Text(v["responderKind"]),
                PersonId = GuidOrNull(v["personId"]),
                OpportunityId = GuidOrNull(v["opportunityId"]),
                GuestFirstName = Text(v["guestFirstName"]),
                GuestLastName = Text(v["guestLastName"]),
                GuestCompanyName = Text(v["guestCompanyName"]),
                GuestEmail = Text(v["guestEmail"]),
                GuestPhone = Text(v["guestPhone"]),
            };
        }

        private static Guid? GuidOrNull(JsonNode? node) => node is null ? null : Guid.Parse(node.GetValue<string>());
    }
}
