using System.Net;
using System.Net.Http.Json;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing.Reports;
using Modulix.Shared.Communication;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

// İletiye bağlı olmayan (elle) kampanya yanıtı. Dört test türü: mutlu yol, hata/doğrulama, tenant izolasyonu, yetki.
public partial class CampaignRunTests
{
    private const string ResponsesUrl = "/api/marketing/campaign-responses";

    private static RegisterCampaignResponseRequest Guest(Guid campaignId, string kind = "Interested", string? email = "yeni@misafir.test", string? phone = "+905551112233") =>
        new(null, kind, CampaignId: campaignId, ResponderKind: "New", GuestFirstName: "Yeni", GuestLastName: "Misafir", GuestCompanyName: "Misafir Ltd",
            GuestEmail: email, GuestPhone: phone, Channel: "Phone");

    private static RegisterCampaignResponseRequest Known(Guid campaignId, string responderKind, Guid responderId) =>
        new(null, "Interested", CampaignId: campaignId, ResponderKind: responderKind, ResponderId: responderId, Channel: "Phone");

    private static async Task<CampaignResponseDto> CreatedAsync(HttpClient client, RegisterCampaignResponseRequest request)
    {
        var response = await client.PostAsJsonAsync(ResponsesUrl, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CampaignResponseDto>())!;
    }

    private static async Task<(CompanyDto Company, ContactDto Contact, LeadDto Lead)> ResponderRecordsAsync(World w, HttpClient responder, string suffix)
    {
        var company = await CompanyAsync(w.Preparer, $"Elle {suffix} Tekstil");
        var contact = await ContactAsync(w.Preparer, company.Id, "Elif", $"Kaya{suffix}", $"elif{suffix}@elle.test");
        var created = await responder.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest($"Aday {suffix}", LastName: "Demir", CompanyName: "Aday Ltd", Email: $"aday{suffix}@elle.test"));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (company, contact, (await created.Content.ReadFromJsonAsync<LeadDto>())!);
    }

    private async Task<Guid> CampaignActivityAsync(World w, Guid campaignId)
    {
        var planner = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, CampaignActivitiesWrite]);
        var response = await planner.PostAsJsonAsync("/api/marketing/campaign-activities", new SaveCampaignActivityRequest(CampaignId: campaignId, Subject: "Arama", Channel: "Phone"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!.Id;
    }

    [Fact]
    public async Task A_manual_response_from_a_new_person_is_stored_with_channel_code_and_activity_and_becomes_a_lead_without_changing_send_counts()
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, [.. Responder, ReportsRead, CampaignActivitiesRead]);
        var activityId = await CampaignActivityAsync(w, w.Campaign.Id);

        var created = await CreatedAsync(responder, Guest(w.Campaign.Id) with { PromotionCode = " YAZ26 ", SourceActivityId = activityId });
        Assert.Equal(("New", "New", "Phone", "YAZ26"), (created.Status, created.ResponderKind, created.Channel, created.PromotionCode));
        Assert.Equal((Guid.Empty, Guid.Empty, (Guid?)null), (created.DeliveryId, created.TargetId, created.RunId));
        Assert.Equal(("Yeni Misafir", "yeni@misafir.test", activityId), (created.ResponderName, created.GuestEmail, created.SourceActivityId));
        Assert.Equal("Yeni Misafir", Assert.Single((await responder.GetFromJsonAsync<PagedResponses>(ResponsesUrl))!.Items).ResponderName);

        var row = Assert.Single((await responder.GetFromJsonAsync<CampaignReport>($"/api/marketing/reports/campaigns?campaignId={w.Campaign.Id}"))!.Rows);
        Assert.Equal((0, 1), (row.Sent, row.Responses));

        var converted = await ResponseActionAsync(responder, created.Id, "convert-to-lead");
        var lead = (await responder.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{converted.LeadId}"))!;
        Assert.Equal(("Converted", "Misafir", "Misafir Ltd", "yeni@misafir.test"), (converted.Status, lead.LastName, lead.CompanyName, lead.Email));
        Assert.Equal(w.Campaign.Id, lead.CampaignId);
        AssertRejected(await ResponseActionRawAsync(responder, created.Id, "convert-to-lead"), HttpStatusCode.Conflict);
        await ResponseActionAsync(responder, created.Id, "close", "bitti");
        await ResponseActionAsync(responder, created.Id, "reopen", "yeniden");
        AssertRejected(await ResponseActionRawAsync(responder, created.Id, "convert-to-lead"), HttpStatusCode.Conflict);
        await ResponseActionAsync(responder, created.Id, "create-activity");
    }

    [Fact]
    public async Task Manual_responses_from_known_records_show_on_the_customer_history_and_convert_according_to_the_responder()
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, [.. Responder, ReportsRead]);
        var (company, contact, lead) = await ResponderRecordsAsync(w, responder, "a");

        var byCompany = await CreatedAsync(responder, Known(w.Campaign.Id, "Company", company.PartyId!.Value));
        var byPerson = await CreatedAsync(responder, Known(w.Campaign.Id, "Person", contact.PersonId!.Value));
        var byLead = await CreatedAsync(responder, Known(w.Campaign.Id, "Lead", lead.Id));
        Assert.Equal((company.Name, company.PartyId.Value), (byCompany.ResponderName, byCompany.TargetId));
        Assert.Equal(("Elif Kayaa", contact.PersonId), (byPerson.ResponderName, byPerson.PersonId));

        foreach (var target in new[] { company.PartyId.Value, contact.PersonId.Value })
        {
            var history = (await responder.GetFromJsonAsync<TargetHistory>($"/api/marketing/targets/{target}/history"))!;
            Assert.Contains(history.Items, i => i.Kind == "Response" && i.CampaignId == w.Campaign.Id);
        }

        Assert.Equal(lead.Id, (await ResponseActionAsync(responder, byLead.Id, "convert-to-lead")).LeadId);
        var fromCompany = (await responder.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{(await ResponseActionAsync(responder, byCompany.Id, "convert-to-lead")).LeadId}"))!;
        Assert.Equal(company.Name, fromCompany.CompanyName);
        var fromPerson = (await responder.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{(await ResponseActionAsync(responder, byPerson.Id, "convert-to-lead")).LeadId}"))!;
        Assert.Equal(("Elif", "Kayaa"), (fromPerson.FirstName, fromPerson.LastName));
    }

    [Fact]
    public async Task A_manual_opt_out_uses_the_entered_address_and_is_refused_when_the_response_has_none()
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, Responder);
        var (company, _, _) = await ResponderRecordsAsync(w, responder, "o");

        var byCompany = await CreatedAsync(responder, Known(w.Campaign.Id, "Company", company.PartyId!.Value) with { Kind = "OptOut" });
        AssertRejected(await ResponseActionRawAsync(responder, byCompany.Id, "apply-opt-out"), HttpStatusCode.Conflict);
        var withoutEmail = await CreatedAsync(responder, Guest(w.Campaign.Id, "OptOut", email: null));
        AssertRejected(await ResponseActionRawAsync(responder, withoutEmail.Id, "apply-opt-out"), HttpStatusCode.Conflict);

        var guest = await CreatedAsync(responder, Guest(w.Campaign.Id, "OptOut"));
        Assert.NotNull((await ResponseActionAsync(responder, guest.Id, "apply-opt-out")).OptOutAppliedAt);
        var preferences = (await w.Preparer.GetFromJsonAsync<PreferencePageDto>("/api/communication/preferences?pageSize=100"))!.Items;
        Assert.Equal("Denied", preferences.Single(p => p.Address == "yeni@misafir.test").Status);
    }

    [Fact]
    public async Task Manual_responses_are_validated_per_field_and_the_old_request_body_still_works()
    {
        var s = await SentWorldAsync();
        var w = s.World;
        var valid = Guest(w.Campaign.Id);
        foreach (var (request, field) in new (RegisterCampaignResponseRequest, string)[]
        {
            (valid with { CampaignId = null }, "campaignId"),
            (valid with { Channel = null }, "channel"),
            (valid with { Channel = "Fax" }, "channel"),
            (valid with { ResponderKind = null }, "responderKind"),
            (valid with { ResponderKind = "Company" }, "responderId"),
            (valid with { Kind = "" }, "kind"),
            (valid with { ReceivedAt = DateTimeOffset.UtcNow.AddDays(1) }, "receivedAt"),
            (valid with { GuestLastName = null, GuestCompanyName = null }, "guestLastName"),
            (valid with { GuestEmail = null, GuestPhone = null }, "guestEmail"),
            (valid with { GuestEmail = "gecersiz" }, "guestEmail"),
            (valid with { GuestPhone = new string('1', 41) }, "guestPhone"),
            (valid with { GuestFirstName = new string('a', 101) }, "guestFirstName"),
            (valid with { PromotionCode = new string('p', 129) }, "promotionCode"),
        })
        {
            var response = await s.Responder.PostAsJsonAsync(ResponsesUrl, request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains(field, StringComparison.OrdinalIgnoreCase), $"{field}: {response.StatusCode} {body}");
        }

        var other = await CampaignAsync(w.Preparer, "diger", w.Segment.Id);
        var foreign = await CampaignActivityAsync(w, other.Id);
        var planner = await UserClientAsync(w.Tenant, [.. Responder, CampaignActivitiesRead]);
        var rejected = await planner.PostAsJsonAsync(ResponsesUrl, valid with { SourceActivityId = foreign });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Empty((await s.Responder.GetFromJsonAsync<PagedResponses>(ResponsesUrl))!.Items);

        var old = await s.Responder.PostAsJsonAsync(ResponsesUrl, new { deliveryId = s.Accepted[0].Id, kind = "Question" });
        Assert.Equal(HttpStatusCode.Created, old.StatusCode);
        var linked = (await old.Content.ReadFromJsonAsync<CampaignResponseDto>())!;
        Assert.Equal((s.Accepted[0].Id, (string?)null, (string?)null), (linked.DeliveryId, linked.Channel, linked.ResponderKind));
    }

    [Fact]
    public async Task Another_tenants_campaign_activity_or_records_cannot_be_used_in_a_manual_response()
    {
        var a = await WorldAsync();
        var b = await WorldAsync();
        var responderA = await UserClientAsync(a.Tenant, [.. Responder, CampaignActivitiesRead]);
        var responderB = await UserClientAsync(b.Tenant, Responder);
        var (company, contact, lead) = await ResponderRecordsAsync(b, responderB, "b");
        var activityB = await CampaignActivityAsync(b, b.Campaign.Id);

        AssertRejected(await responderA.PostAsJsonAsync(ResponsesUrl, Guest(b.Campaign.Id)), HttpStatusCode.NotFound);
        foreach (var request in new[]
        {
            Guest(a.Campaign.Id) with { SourceActivityId = activityB },
            Known(a.Campaign.Id, "Company", company.PartyId!.Value),
            Known(a.Campaign.Id, "Person", contact.PersonId!.Value),
            Known(a.Campaign.Id, "Lead", lead.Id),
        })
        {
            AssertRejected(await responderA.PostAsJsonAsync(ResponsesUrl, request), HttpStatusCode.UnprocessableEntity);
        }

        var own = await CreatedAsync(responderA, Guest(a.Campaign.Id));
        AssertRejected(await responderB.GetAsync($"{ResponsesUrl}/{own.Id}"), HttpStatusCode.NotFound);
        AssertRejected(await ResponseActionRawAsync(responderB, own.Id, "convert-to-lead"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Guest_contact_details_need_the_recipient_permission_in_responses_audit_history_and_actions()
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, Responder);
        var blind = await UserClientAsync(w.Tenant, [CampaignsRead, ResponsesRead, ResponsesWrite, CrmModule.Permissions.LeadsRead, CrmModule.Permissions.LeadsCreate]);
        var reader = await UserClientAsync(w.Tenant, [CampaignsRead, ResponsesRead]);
        AssertRejected(await reader.PostAsJsonAsync(ResponsesUrl, Guest(w.Campaign.Id)), HttpStatusCode.Forbidden);
        AssertRejected(await blind.PostAsJsonAsync(ResponsesUrl, Guest(w.Campaign.Id)), HttpStatusCode.Forbidden);

        var created = await CreatedAsync(responder, Guest(w.Campaign.Id, "OptOut"));
        var interested = await CreatedAsync(responder, Guest(w.Campaign.Id));
        foreach (var url in new[] { $"{ResponsesUrl}/{created.Id}", ResponsesUrl, $"/api/records/marketing.campaign-response/{created.Id}/history" })
        {
            var body = await blind.GetStringAsync(url);
            Assert.DoesNotContain("yeni@misafir.test", body);
            Assert.DoesNotContain("5551112233", body);
        }

        Assert.Contains("yeni@misafir.test", await responder.GetStringAsync($"/api/records/marketing.campaign-response/{created.Id}/history"));
        AssertRejected(await ResponseActionRawAsync(blind, created.Id, "apply-opt-out"), HttpStatusCode.Forbidden);
        AssertRejected(await ResponseActionRawAsync(blind, interested.Id, "convert-to-lead"), HttpStatusCode.Forbidden);

        // İzinsiz kullanıcının eylemi maskeli alanları silmez.
        await ResponseActionAsync(blind, interested.Id, "take");
        Assert.Equal("yeni@misafir.test", (await responder.GetFromJsonAsync<CampaignResponseDto>($"{ResponsesUrl}/{interested.Id}"))!.GuestEmail);
    }

    [Fact]
    public async Task Merging_contacts_moves_the_target_of_a_manual_person_response()
    {
        var w = await WorldAsync();
        var responder = await UserClientAsync(w.Tenant, Responder);
        var merger = await UserClientAsync(w.Tenant,
            [CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.ContactsRead, CrmModule.Permissions.ContactsWrite, CrmModule.Permissions.ContactsMerge]);
        var company = await CompanyAsync(w.Preparer, "Birleşen Tekstil");
        var source = await ContactAsync(w.Preparer, company.Id, "Ali", "Kaynak", "kaynak@elle.test");
        var targetCompany = await CompanyAsync(w.Preparer, "Hedef Tekstil");
        var target = await ContactAsync(w.Preparer, targetCompany.Id, "Ali", "Hedef", "hedef@elle.test");
        var created = await CreatedAsync(responder, Known(w.Campaign.Id, "Person", source.PersonId!.Value));

        source = (await merger.GetFromJsonAsync<ContactDto>($"/api/crm/contacts/{source.Id}"))!;
        target = (await merger.GetFromJsonAsync<ContactDto>($"/api/crm/contacts/{target.Id}"))!;
        var merged = await merger.PostAsJsonAsync($"/api/crm/contacts/{target.Id}/merge", new MergeRecordsRequest(source.Id, source.Version, target.Version));
        Assert.True(merged.IsSuccessStatusCode, await merged.Content.ReadAsStringAsync());

        var moved = (await responder.GetFromJsonAsync<CampaignResponseDto>($"{ResponsesUrl}/{created.Id}"))!;
        Assert.Equal((target.PersonId!.Value, target.PersonId), (moved.TargetId, moved.PersonId));
    }
}
