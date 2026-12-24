using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Communication;
using Modulix.Shared.Crm;
using Modulix.Shared.Templates;
using Modulix.Modules.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Satış sıraları: tanım ve adımlar, kayda bağlama, adım ilerletme (tamamla, atla, ertele), doğrulama, tenant izolasyonu, yetki,
/// kapanış kancası (müşteri adayı elenince, fırsat kazanılınca bağlantı biter) ve "İş listem".
/// </summary>
public class SalesSequenceTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string PublicUrl = "https://app.modulix.test";
    private const string Sequences = "/api/crm/sequences";
    private const string Steps = "/api/crm/sequence-steps";
    private const string Enrollments = "/api/crm/sequence-enrollments";

    private static readonly string[] AdminPermissions =
    [
        CompaniesRead, CompaniesWrite, LeadsRead, LeadsCreate, LeadsUpdate, LeadsDisqualify, OpportunitiesRead, OpportunitiesWrite, OpportunitiesClose,
        OpportunityAmountsRead, ActivitiesRead, ActivitiesWrite, SequencesRead, SequencesManage,
    ];

    [Fact]
    public async Task A_sequence_runs_from_enrollment_through_complete_and_skip_to_completion_and_the_record_can_be_enrolled_again()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var sequence = await ActiveSequenceAsync(client, "Soğuk arama", "lead");
        var lead = await LeadAsync(client, "Sıralı aday");

        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        Assert.Equal(("Active", 1), (enrollment.Status, enrollment.CurrentPosition));
        Assert.NotNull(enrollment.CurrentDueAt);

        var summary = (await client.GetFromJsonAsync<SequenceEnrollmentSummaryDto>($"{Enrollments}/{enrollment.Id}/step"))!;
        Assert.Equal(("Ara", 1, 3, true), (summary.Step!.Title, summary.Step.Position, summary.Step.Total, summary.Step.RequireOutcome));

        // 1. adım: sonuçla tamamla -> aktivite oluşur, konum 2, vade bekleme gününe göre kayar.
        var done = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/complete", new CompleteSequenceStepRequest(enrollment.Version, "NoAnswer", "Açmadı"));
        Assert.Equal(2, done.Enrollment.CurrentPosition);
        Assert.NotNull(done.ActivityId);
        Assert.True(done.Enrollment.CurrentDueAt > enrollment.CurrentDueAt);
        var activity = (await client.GetFromJsonAsync<ActivityDto>($"/api/crm/activities/{done.ActivityId}"))!;
        Assert.NotNull(activity.CompletedAt);
        Assert.Equal("NoAnswer", activity.Outcome);
        Assert.Equal(1, await factory.ScalarAsync<int>(tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Id] = @id AND [SequenceEnrollmentId] = @e AND [SequenceStepPosition] = 1",
            ("@id", done.ActivityId!.Value), ("@e", enrollment.Id)));

        // 2. adım: atla -> aktivite yok.
        var skipped = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/skip", new SkipSequenceStepRequest(done.Enrollment.Version, "Gerek yok"));
        Assert.Equal((3, null), (skipped.Enrollment.CurrentPosition, skipped.ActivityId));

        // Son adım: tamamla -> bağlantı biter.
        var last = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/complete", new CompleteSequenceStepRequest(skipped.Enrollment.Version));
        Assert.Equal("Completed", last.Enrollment.Status);
        Assert.NotNull(last.ActivityId);

        // Etkin bağlantı kalmadı: kayıt yeniden bağlanabilir.
        var again = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        Assert.Equal("Active", again.Status);

        // Çıkarma
        var removed = await client.PostAsJsonAsync($"{Enrollments}/{again.Id}/remove", new RemoveSequenceEnrollmentRequest(again.Version));
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("Removed", (await removed.Content.ReadFromJsonAsync<SalesSequenceEnrollmentDto>())!.Status);
    }

    [Fact]
    public async Task Invalid_enrollments_steps_and_snoozes_are_rejected_and_a_valid_snooze_moves_the_due_date()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var lead = await LeadAsync(client, "Doğrulama adayı");

        // Taslak sıraya bağlanamaz; adımsız sıra etkinleşmez.
        var draft = await PostAsync<SalesSequenceDto>(client, Sequences, new SaveSalesSequenceRequest("Taslak", "lead"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(draft.Id, LeadId: lead.Id))).StatusCode);
        var activate = await client.PutAsJsonAsync($"{Sequences}/{draft.Id}", new SaveSalesSequenceRequest("Taslak", "lead", "Active", Version: draft.Version));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, activate.StatusCode);

        var sequence = await ActiveSequenceAsync(client, "Etkin", "lead");

        // Tür uyuşmazlığı: müşteri adayı sırası fırsata bağlanamaz.
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        var opp = await PostAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", company.Id, Amount: 10m, Currency: "TRY"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(sequence.Id, OpportunityId: opp.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(sequence.Id))).StatusCode);

        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        // Aynı kayıtta ikinci etkin sıra: 409.
        var second = await ActiveSequenceAsync(client, "İkinci", "lead");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(second.Id, LeadId: lead.Id))).StatusCode);

        // Etkin bağlantı varken adım yazımı: 409.
        var step = (await client.GetFromJsonAsync<CrmPage<SalesSequenceStepDto>>($"{Steps}?sequenceId={sequence.Id}"))!.Items.First();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Steps, new SaveSalesSequenceStepRequest(sequence.Id, "task", "Yeni"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Steps}/{step.Id}",
            new SaveSalesSequenceStepRequest(sequence.Id, "call", "Değişti", step.Position, Version: step.Version))).StatusCode);

        // Sonuç zorunlu adımda sonuçsuz tamamlama reddedilir; geçersiz sonuç da.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/complete", new CompleteSequenceStepRequest(enrollment.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/complete", new CompleteSequenceStepRequest(enrollment.Version, "Belki"))).StatusCode);

        // Erteleme sınırları: 0 ve 15 reddedilir, geçerli erteleme vadeyi kaydırır.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(enrollment.Version, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(enrollment.Version, 15))).StatusCode);
        var snooze = await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(enrollment.Version, 3));
        Assert.Equal(HttpStatusCode.OK, snooze.StatusCode);
        var snoozed = (await snooze.Content.ReadFromJsonAsync<SalesSequenceEnrollmentDto>())!;
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3), snoozed.CurrentDueAt);

        // Eski sürümle ilerletme: 409.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/skip", new SkipSequenceStepRequest(enrollment.Version))).StatusCode);

        // Genel uçlardan bağlantı durumu yazılamaz.
        var forged = await client.PutAsJsonAsync($"{Enrollments}/{enrollment.Id}", new JsonObject { ["status"] = "Completed", ["version"] = snoozed.Version });
        Assert.False(forged.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_enroll_or_advance_a_sequence()
    {
        var (_, adminA) = await SetUpAsync();
        var (_, adminB) = await SetUpAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var sequence = await ActiveSequenceAsync(clientA, "A sırası", "lead");
        var lead = await LeadAsync(clientA, "A adayı");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(clientA, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        var leadB = await LeadAsync(clientB, "B adayı");

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Sequences}/{sequence.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Enrollments}/{enrollment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"{Enrollments}/{enrollment.Id}/step")).StatusCode);
        Assert.Empty((await clientB.GetFromJsonAsync<CrmPage<SalesSequenceEnrollmentDto>>(Enrollments))!.Items);
        Assert.False((await clientB.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: leadB.Id))).IsSuccessStatusCode);
        Assert.False((await clientB.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id))).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/complete", new CompleteSequenceStepRequest(enrollment.Version, "Reached"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/skip", new SkipSequenceStepRequest(enrollment.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(enrollment.Version, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/remove", new RemoveSequenceEnrollmentRequest(enrollment.Version))).StatusCode);
        Assert.Equal("Active", (await clientA.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!.Status);
    }

    [Fact]
    public async Task Sequence_definitions_need_the_manage_permission_enrolling_and_advancing_need_the_target_write_permission_and_activities_cannot_forge_the_link()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var sequence = await ActiveSequenceAsync(adminClient, "Yetki", "lead");
        var lead = await LeadAsync(adminClient, "Yetki adayı");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(adminClient, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        var spare = await LeadAsync(adminClient, "Boş aday");

        var reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [SequencesRead, LeadsRead, ActivitiesRead], Scope.All, reader);
        using var readerClient = await LoginAsync(reader);

        // Tanım yazma: manage yok -> 403; okuma serbest.
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"{Sequences}/{sequence.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Sequences, new SaveSalesSequenceRequest("Yasak", "lead"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PutAsJsonAsync($"{Sequences}/{sequence.Id}", new SaveSalesSequenceRequest("Yasak", "lead", "Active", Version: sequence.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Steps, new SaveSalesSequenceStepRequest(sequence.Id, "task", "Yasak"))).StatusCode);

        // Bağlama ve ilerletme: hedef yazma izni (crm.leads.update) yok -> 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync(Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: spare.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/complete", new CompleteSequenceStepRequest(enrollment.Version, "Reached"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/skip", new SkipSequenceStepRequest(enrollment.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(enrollment.Version, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/remove", new RemoveSequenceEnrollmentRequest(enrollment.Version))).StatusCode);
        Assert.Equal(1, (await adminClient.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!.CurrentPosition);

        // Genel aktivite ucundan sequenceEnrollmentId yazılamaz: ya reddedilir ya yok sayılır.
        var forged = await adminClient.PostAsJsonAsync("/api/crm/activities", new JsonObject
        {
            ["subject"] = "Sahte", ["type"] = "Task", ["leadId"] = lead.Id.ToString(),
            ["sequenceEnrollmentId"] = enrollment.Id.ToString(), ["sequenceStepPosition"] = 1,
        });
        if (forged.IsSuccessStatusCode)
        {
            var created = (await forged.Content.ReadFromJsonAsync<ActivityDto>())!;
            Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id,
                "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Id] = @id AND [SequenceEnrollmentId] IS NOT NULL", ("@id", created.Id)));
        }
    }

    [Fact]
    public async Task Disqualifying_a_lead_and_winning_an_opportunity_end_their_enrollments_and_drop_them_from_my_work()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var leadSequence = await ActiveSequenceAsync(client, "Aday sırası", "lead");
        var oppSequence = await ActiveSequenceAsync(client, "Fırsat sırası", "opportunity");
        var lead = await LeadAsync(client, "Elenecek aday");
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        var opp = await PostAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Kazanılacak", company.Id, Amount: 10m, Currency: "TRY"));
        var leadEnrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(leadSequence.Id, LeadId: lead.Id));
        var oppEnrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(oppSequence.Id, OpportunityId: opp.Id));
        Assert.Equal(2, (await MyWorkAsync(client)).All.Count());

        var disqualify = await client.PostAsJsonAsync($"/api/crm/leads/{lead.Id}/disqualify", new DisqualifyLeadRequest(lead.Version, "NoBudget"));
        Assert.True(disqualify.IsSuccessStatusCode, await disqualify.Content.ReadAsStringAsync());
        var win = await client.PostAsJsonAsync($"/api/crm/opportunities/{opp.Id}/win", new WinOpportunityRequestDto(opp.Version));
        Assert.True(win.IsSuccessStatusCode, await win.Content.ReadAsStringAsync());

        foreach (Guid id in new[] { leadEnrollment.Id, oppEnrollment.Id })
        {
            var ended = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{id}"))!;
            Assert.Equal("Ended", ended.Status);
            Assert.False(string.IsNullOrWhiteSpace(ended.EndReason));
        }

        Assert.Empty((await MyWorkAsync(client)).All);
    }

    [Fact]
    public async Task My_work_lists_only_the_session_users_records_and_groups_steps_by_due_date()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var other = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, Scope.All, other);
        using var otherClient = await LoginAsync(other);
        var sequence = await ActiveSequenceAsync(client, "İş listesi", "lead");

        var mine = await LeadAsync(client, "Benim adayım");
        var theirs = await LeadAsync(otherClient, "Onun adayı");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: mine.Id));
        await PostAsync<SalesSequenceEnrollmentDto>(otherClient, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: theirs.Id));

        // İlk vade bugündür: "bugün" grubunda, yalnız kendi kaydım.
        var work = await MyWorkAsync(client);
        var item = Assert.Single(work.All);
        Assert.Equal(("lead", mine.Id, enrollment.Id), (item.TargetType, item.TargetId, item.EnrollmentId));
        Assert.Single(work.DueToday);
        Assert.Empty(work.Overdue);

        // Ertele: yarın ve sonra gruplarına kayar.
        var snoozed = (await (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(enrollment.Version, 1))).Content.ReadFromJsonAsync<SalesSequenceEnrollmentDto>())!;
        work = await MyWorkAsync(client);
        Assert.Single(work.Tomorrow);
        Assert.Empty(work.DueToday);
        await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/snooze", new SnoozeSequenceRequest(snoozed.Version, 5));
        work = await MyWorkAsync(client);
        Assert.Single(work.Later);
        Assert.Empty(work.Tomorrow);

        // Geçmiş vade (gecikmiş) için yalnızca kendi iş listem: diğer kullanıcınınki görünmez.
        Assert.Single((await MyWorkAsync(otherClient)).All);
    }

    [Fact]
    public async Task Enrollment_reads_follow_the_scope_of_the_target_type_not_the_opportunity_scope()
    {
        var (tenant, admin) = await SetUpAsync();
        using var adminClient = await LoginAsync(admin);
        var leadSequence = await ActiveSequenceAsync(adminClient, "Kapsam aday", "lead");
        var oppSequence = await ActiveSequenceAsync(adminClient, "Kapsam fırsat", "opportunity");
        var adminLead = await LeadAsync(adminClient, "Yöneticinin adayı");
        var company = await PostAsync<CompanyDto>(adminClient, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        var adminOpp = await PostAsync<OpportunityDto>(adminClient, "/api/crm/opportunities", new SaveOpportunityRequest("Yöneticinin fırsatı", company.Id, Amount: 10m, Currency: "TRY"));
        var adminLeadEnrollment = await PostAsync<SalesSequenceEnrollmentDto>(adminClient, Enrollments, new EnrollSequenceRequest(leadSequence.Id, LeadId: adminLead.Id));
        var adminOppEnrollment = await PostAsync<SalesSequenceEnrollmentDto>(adminClient, Enrollments, new EnrollSequenceRequest(oppSequence.Id, OpportunityId: adminOpp.Id));

        // Aday kapsamı "kendi", fırsat kapsamı "tümü": başkasının aday bağlantısı görünmez, fırsat bağlantısı görünür.
        var narrowLeads = await factory.CreateUserAsync(tenant);
        await CreateRoleWithOverrideAsync(tenant.Id, Scope.Own, CrmModule.Entities.Opportunity, Scope.All, narrowLeads);
        using var narrowLeadsClient = await LoginAsync(narrowLeads);
        var ownLead = await LeadAsync(narrowLeadsClient, "Kendi adayım");
        var ownLeadEnrollment = await PostAsync<SalesSequenceEnrollmentDto>(narrowLeadsClient, Enrollments, new EnrollSequenceRequest(leadSequence.Id, LeadId: ownLead.Id));
        var ids = await EnrollmentIdsAsync(narrowLeadsClient);
        Assert.Contains(ownLeadEnrollment.Id, ids);
        Assert.Contains(adminOppEnrollment.Id, ids);
        Assert.DoesNotContain(adminLeadEnrollment.Id, ids);
        Assert.Equal(HttpStatusCode.NotFound, (await narrowLeadsClient.GetAsync($"{Enrollments}/{adminLeadEnrollment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await narrowLeadsClient.GetAsync($"{Enrollments}/{adminLeadEnrollment.Id}/step")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await narrowLeadsClient.GetAsync($"{Enrollments}/{ownLeadEnrollment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await narrowLeadsClient.GetAsync($"{Enrollments}/{ownLeadEnrollment.Id}/step")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await narrowLeadsClient.GetAsync($"{Enrollments}/{adminOppEnrollment.Id}")).StatusCode);

        // Ters birleşim: aday "tümü", fırsat "kendi": başkasının fırsat bağlantısı görünmez.
        var narrowOpps = await factory.CreateUserAsync(tenant);
        await CreateRoleWithOverrideAsync(tenant.Id, Scope.All, CrmModule.Entities.Opportunity, Scope.Own, narrowOpps);
        using var narrowOppsClient = await LoginAsync(narrowOpps);
        var reverse = await EnrollmentIdsAsync(narrowOppsClient);
        Assert.Contains(adminLeadEnrollment.Id, reverse);
        Assert.DoesNotContain(adminOppEnrollment.Id, reverse);
        Assert.Equal(HttpStatusCode.NotFound, (await narrowOppsClient.GetAsync($"{Enrollments}/{adminOppEnrollment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await narrowOppsClient.GetAsync($"{Enrollments}/{adminLeadEnrollment.Id}")).StatusCode);
    }

    [Fact]
    public async Task Losing_an_opportunity_ends_its_enrollment_and_drops_it_from_my_work()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var sequence = await ActiveSequenceAsync(client, "Kaybedilecek sıra", "opportunity");
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        var opp = await PostAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Kaybedilecek", company.Id, Amount: 10m, Currency: "TRY"));
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, OpportunityId: opp.Id));
        Assert.Single((await MyWorkAsync(client)).All);

        var lose = await client.PostAsJsonAsync($"/api/crm/opportunities/{opp.Id}/lose", new LoseOpportunityRequestDto(opp.Version, "Timing"));
        Assert.True(lose.IsSuccessStatusCode, await lose.Content.ReadAsStringAsync());

        var ended = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
        Assert.Equal("Ended", ended.Status);
        Assert.False(string.IsNullOrWhiteSpace(ended.EndReason));
        Assert.Empty((await MyWorkAsync(client)).All);
    }

    [Fact]
    public async Task Editing_a_closed_lead_leaves_its_ended_enrollment_untouched()
    {
        var (_, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var sequence = await ActiveSequenceAsync(client, "Kapalı kayıt", "lead");
        var lead = await LeadAsync(client, "Kapanacak aday");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        var disqualify = await client.PostAsJsonAsync($"/api/crm/leads/{lead.Id}/disqualify", new DisqualifyLeadRequest(lead.Version, "NoBudget"));
        Assert.True(disqualify.IsSuccessStatusCode, await disqualify.Content.ReadAsStringAsync());
        var ended = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
        Assert.Equal("Ended", ended.Status);

        // Kapalı kaydın başka alanı düzenlenir (kabul edilmese de bağlantı değişmemelidir).
        var current = (await client.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{lead.Id}"))!;
        await client.PutAsJsonAsync($"/api/crm/leads/{lead.Id}", new SaveLeadRequest("Yeni konu", LastName: "Yılmaz", Version: current.Version));
        var after = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
        Assert.Equal((ended.Status, ended.EndReason, ended.EndedAt, ended.Version), (after.Status, after.EndReason, after.EndedAt, after.Version));
    }

    [Fact]
    public async Task Completing_twice_with_the_same_version_conflicts_and_creates_a_single_activity()
    {
        var (tenant, admin) = await SetUpAsync();
        using var client = await LoginAsync(admin);
        var sequence = await ActiveSequenceAsync(client, "Çift tamamlama", "lead");
        var lead = await LeadAsync(client, "Çift adayı");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        var request = new CompleteSequenceStepRequest(enrollment.Version, "Reached");
        await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/complete", request);
        var second = await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/complete", request);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1, await factory.ScalarAsync<int>(tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [SequenceEnrollmentId] = @e", ("@e", enrollment.Id)));
    }

    [Fact]
    public async Task A_templated_email_step_queues_one_sanitized_mail_completes_the_step_and_a_stale_repeat_queues_nothing()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Tanışma", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        string address = $"aday-{Guid.NewGuid():N}@ornek.com";
        await ConsentAsync(client, address, "Granted");
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads", new SaveLeadRequest("E-postalı aday", LastName: "Yılmaz", Email: address));
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        var draft = (await client.GetFromJsonAsync<SequenceEmailDraftDto>($"{Enrollments}/{enrollment.Id}/email-draft"))!;
        Assert.Equal((template.Id, lead.Id, address), (draft.TemplateId, draft.RecordId, draft.RecipientEmail));

        var request = new SendSequenceEmailRequest(enrollment.Version, "Merhaba", "<p>Tanışalım</p><script>alert(1)</script>");
        var sent = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/send-email", request);
        Assert.Equal((2, true), (sent.Enrollment.CurrentPosition, sent.EmailQueued));
        var activity = (await client.GetFromJsonAsync<ActivityDto>($"/api/crm/activities/{sent.ActivityId}"))!;
        Assert.Equal(("Merhaba", "Sent"), (activity.Subject, activity.Outcome));

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email", request)).StatusCode);
        var mail = Assert.Single(await QueuedAsync(tenant.Id, enrollment.Id));
        Assert.Equal((address, "Merhaba"), (mail.ToAddress, mail.Subject));
        Assert.DoesNotContain("script", mail.HtmlBody);
    }

    [Fact]
    public async Task Rejected_sends_write_nothing_and_the_template_is_only_accepted_on_an_email_step()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        var (_, otherAdmin) = await SetUpEmailAsync();
        using var client = await LoginEmailAsync(admin);
        using var other = await LoginEmailAsync(otherAdmin);
        var template = await TemplateAsync(client, "Geçerli", "crm.lead");
        var draftTemplate = await TemplateAsync(client, "Taslak", "crm.lead", "Draft");
        var foreign = await TemplateAsync(other, "Yabancı", "crm.lead");
        var wrongType = await TemplateAsync(client, "Fırsat türü", "crm.opportunity");

        var task = await PostAsync<SalesSequenceDto>(client, Sequences, new SaveSalesSequenceRequest("Görev sırası", "lead"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync(Steps, new SaveSalesSequenceStepRequest(task.Id, "task", "Görev", EmailTemplateId: template.Id))).StatusCode);

        var withEmail = await PostAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Adresli", LastName: "Ak", Email: $"a-{Guid.NewGuid():N}@ornek.com"));
        var withoutEmail = await LeadAsync(client, "Adressiz");
        // İzin verilir: redlerin nedeni tercih kuralı değil, sınanan doğrulama olsun.
        await ConsentAsync(client, withEmail.Email!, "Granted");

        foreach (var (templateId, leadId, subject, body) in new[]
        {
            (template.Id, withoutEmail.Id, "Konu", "<p>x</p>"),
            (template.Id, withEmail.Id, " ", "<p>x</p>"),
            (template.Id, withEmail.Id, "Konu", "<script>alert(1)</script>"),
            (draftTemplate.Id, withEmail.Id, "Konu", "<p>x</p>"),
            (foreign.Id, withEmail.Id, "Konu", "<p>x</p>"),
            (wrongType.Id, withEmail.Id, "Konu", "<p>x</p>"),
        })
        {
            var (sequence, _) = await EmailSequenceAsync(client, "lead", templateId);
            var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: leadId));
            var response = await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
                new SendSequenceEmailRequest(enrollment.Version, subject, body));
            Assert.False(response.IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
                new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"))).StatusCode);
            var after = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
            Assert.Equal((1, enrollment.Version), (after.CurrentPosition, after.Version));
            Assert.Empty(await QueuedAsync(tenant.Id, enrollment.Id));
            Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id,
                "SELECT COUNT(*) FROM [crm].[Activities] WHERE [SequenceEnrollmentId] = @e", ("@e", enrollment.Id)));
            Assert.Equal(HttpStatusCode.OK,
                (await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/remove", new RemoveSequenceEnrollmentRequest(after.Version))).StatusCode);
        }
    }

    [Fact]
    public async Task Sending_needs_the_target_write_permission_the_template_read_permission_and_a_writable_license()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Yetki şablonu", null);
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Yetki", LastName: "Ak", Email: $"y-{Guid.NewGuid():N}@ornek.com"));
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        var request = new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>");

        foreach (string[] permissions in new string[][]
        {
            [LeadsRead, SequencesRead, ActivitiesRead, CoreModule.Permissions.ReadTemplates],
            [LeadsRead, LeadsUpdate, SequencesRead, ActivitiesRead, ActivitiesWrite],
            [LeadsRead, LeadsUpdate, SequencesRead, ActivitiesRead, CoreModule.Permissions.ReadTemplates],
        })
        {
            var user = await factory.CreateUserAsync(tenant);
            await factory.CreateRoleAsync(tenant.Id, permissions, Scope.All, user);
            using var limited = await LoginEmailAsync(user);
            Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email", request)).StatusCode);
        }

        await factory.SetEntitlementEndAsync(tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        using var expired = await LoginEmailAsync(admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await expired.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email", request)).StatusCode);
        Assert.Empty(await QueuedAsync(tenant.Id, enrollment.Id));
        Assert.Equal(0, await TokenCountAsync(tenant.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Denied")]
    public async Task A_user_who_cannot_update_the_target_gets_403_whatever_the_consent_of_the_recipient(string? consent)
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Sızıntı şablonu", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);
        if (consent is not null)
        {
            await ConsentAsync(client, address, consent);
        }

        // Uca girebilir (bağlantı, aktivite ve şablon izinleri var) ama müşteri adayını güncelleyemez.
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id,
            [LeadsRead, SequencesRead, ActivitiesRead, ActivitiesWrite, CoreModule.Permissions.ReadTemplates], Scope.All, user);
        using var limited = await LoginEmailAsync(user);

        int tokens = await TokenCountAsync(tenant.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"))).StatusCode);
        var after = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
        Assert.Equal((1, enrollment.Version), (after.CurrentPosition, after.Version));
        Assert.Empty(await QueuedAsync(tenant.Id, enrollment.Id));
        Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [SequenceEnrollmentId] = @e", ("@e", enrollment.Id)));
        Assert.Equal(tokens, await TokenCountAsync(tenant.Id));
    }

    [Fact]
    public async Task The_minimal_permission_set_with_template_read_can_send_the_step_email()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Asgari yetki", null);
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Asgari", LastName: "Ak", Email: $"m-{Guid.NewGuid():N}@ornek.com"));
        await ConsentAsync(client, lead.Email!, "Granted");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id,
            [LeadsRead, LeadsUpdate, SequencesRead, ActivitiesRead, ActivitiesWrite, CoreModule.Permissions.ReadTemplates], Scope.All, user);
        using var limited = await LoginEmailAsync(user);

        var sent = await AdvanceAsync(limited, $"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"));
        Assert.True(sent.EmailQueued);
        Assert.Single(await QueuedAsync(tenant.Id, enrollment.Id));
    }

    [Fact]
    public async Task An_opportunity_step_is_sent_to_the_contact_of_the_opportunity()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Fırsat şablonu", "crm.opportunity");
        var (sequence, _) = await EmailSequenceAsync(client, "opportunity", template.Id);
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        string address = $"kisi-{Guid.NewGuid():N}@ornek.com";
        await ConsentAsync(client, address, "Granted");
        var contact = await PostAsync<ContactDto>(client, "/api/crm/contacts", new SaveContactRequest("Ayşe", "Kaya", company.Id, Email: address));
        var opportunity = await PostAsync<OpportunityDto>(client, "/api/crm/opportunities",
            new SaveOpportunityRequest("Fırsat", company.Id, ContactId: contact.Id));
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, OpportunityId: opportunity.Id));

        await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/send-email", new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"));
        var mail = Assert.Single(await QueuedAsync(tenant.Id, enrollment.Id));
        Assert.Equal(address, mail.ToAddress);
        Assert.Contains("/abonelik/", mail.HtmlBody);
    }

    [Fact]
    public async Task A_user_outside_the_record_scope_can_neither_draft_nor_send_the_step_email()
    {
        var (tenant, admin) = await SetUpEmailAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Kapsam şablonu", null);
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Kapsam", LastName: "Ak", Email: $"k-{Guid.NewGuid():N}@ornek.com"));
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        var representative = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [.. AdminPermissions, CoreModule.Permissions.ReadTemplates], Scope.Own, representative);
        using var outsider = await LoginEmailAsync(representative);

        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{Enrollments}/{enrollment.Id}/email-draft")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"))).StatusCode);
        Assert.Empty(await QueuedAsync(tenant.Id, enrollment.Id));
        Assert.Equal(1, (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!.CurrentPosition);
    }

    [Fact]
    public async Task A_sent_step_email_is_written_to_the_audit_log_for_the_enrollment_and_the_activity()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Denetim şablonu", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Denetim", LastName: "Ak", Email: $"d-{Guid.NewGuid():N}@ornek.com"));
        await ConsentAsync(client, lead.Email!, "Granted");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        var sent = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"));

        const string audit = "SELECT COUNT(*) FROM [core].[AuditLog] WHERE [RecordId] = @id AND [Action] = @a AND [UserId] = @u";
        Assert.Equal(1, await factory.ScalarAsync<int>(tenant.Id, audit, ("@id", enrollment.Id), ("@a", 2), ("@u", admin.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(tenant.Id, audit, ("@id", sent.ActivityId!.Value), ("@a", 1), ("@u", admin.Id)));
    }

    [Fact]
    public async Task A_step_email_carries_an_unsubscribe_link_in_the_message_language()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await PostAsync<TemplateDto>(client, "/api/templates", new SaveTemplateRequest("Diller", "crm.lead", null, "Organization", null, "Active",
            [new TemplateTextDto("tr", "Konu", "<p>Merhaba</p>"), new TemplateTextDto("en", "Subject", "<p>Hi</p>"), new TemplateTextDto("az", "Mövzu", "<p>Salam</p>")]));
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);

        foreach (var (language, footer) in new[]
        {
            ("tr", "ret bildirebilirsiniz"),
            ("en", "you can unsubscribe here"),
            ("az", "imtina edə bilərsiniz"),
        })
        {
            var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);
            await ConsentAsync(client, address, "Granted");

            var draft = await DraftAsync(client, enrollment.Id);
            Assert.Equal(("granted", false, true), (draft.ConsentCode, draft.ConsentBlocked, draft.LinkAvailable));

            var sent = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/send-email",
                new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>Metin</p>", language));
            Assert.Equal((2, true), (sent.Enrollment.CurrentPosition, sent.EmailQueued));

            var mail = Assert.Single(await QueuedAsync(tenant.Id, enrollment.Id));
            Assert.Contains($"{PublicUrl}/abonelik/{tenant.Id:N}#t=", mail.HtmlBody);
            Assert.Contains($"{PublicUrl}/abonelik/{tenant.Id:N}#t=", mail.TextBody);
            // HTML'de Latin dışı harfler kodlanır; metin düz gövdede denetlenir.
            Assert.Contains(footer, mail.TextBody);
        }
    }

    [Fact]
    public async Task The_draft_hides_the_block_reason_from_a_user_without_the_communication_read_permission()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Neden şablonu", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);

        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id,
            [LeadsRead, LeadsUpdate, SequencesRead, ActivitiesRead, ActivitiesWrite, CoreModule.Permissions.ReadTemplates], Scope.All, user);
        using var limited = await LoginEmailAsync(user);

        var unknown = await DraftAsync(limited, enrollment.Id);
        Assert.Equal(("unknown", true), (unknown.ConsentCode, unknown.ConsentBlocked));

        await ConsentAsync(client, address, "Granted");
        var granted = await DraftAsync(limited, enrollment.Id);
        Assert.Equal((null, false), (granted.ConsentCode, granted.ConsentBlocked));

        await ConsentAsync(client, address, "Denied");

        var hidden = await DraftAsync(limited, enrollment.Id);
        Assert.Equal((null, true), (hidden.ConsentCode, hidden.ConsentBlocked));
        Assert.Equal("denied", (await DraftAsync(client, enrollment.Id)).ConsentCode);
    }

    [Fact]
    public async Task A_recipient_with_unknown_consent_is_rejected_without_writing_anything()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Bilinmeyen izin", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (_, enrollment) = await EnrolledLeadAsync(client, sequence.Id);

        var draft = await DraftAsync(client, enrollment.Id);
        Assert.Equal(("unknown", true), (draft.ConsentCode, draft.ConsentBlocked));
        await AssertRejectedAsync(client, tenant.Id, enrollment);
    }

    [Theory]
    [InlineData(null, "denied")]
    [InlineData("OptOut", "suppressed:opt-out")]
    [InlineData("HardBounce", "suppressed:hard-bounce")]
    public async Task A_refused_or_blocked_recipient_is_rejected_without_writing_anything(string? suppression, string code)
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Ret şablonu", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);

        // Taslaktan sonra girilen ret gönderimde yakalanır.
        await ConsentAsync(client, address, "Granted");
        Assert.False((await DraftAsync(client, enrollment.Id)).ConsentBlocked);
        if (suppression is null)
        {
            await ConsentAsync(client, address, "Denied");
        }
        else
        {
            var response = await client.PostAsJsonAsync("/api/communication/suppressions", new SaveSuppressionRequest("Email", address, suppression, null, null));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        var draft = await DraftAsync(client, enrollment.Id);
        Assert.Equal((code, true), (draft.ConsentCode, draft.ConsentBlocked));
        await AssertRejectedAsync(client, tenant.Id, enrollment);
    }

    [Fact]
    public async Task Unsubscribing_with_the_link_in_the_message_blocks_the_next_step_email_to_the_same_address()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Çıkış şablonu", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, first) = await EnrolledLeadAsync(client, sequence.Id);
        await ConsentAsync(client, address, "Granted");
        await AdvanceAsync(client, $"{Enrollments}/{first.Id}/send-email", new SendSequenceEmailRequest(first.Version, "Konu", "<p>x</p>"));

        string body = Assert.Single(await QueuedAsync(tenant.Id, first.Id)).TextBody!;
        string token = body[(body.IndexOf("#t=", StringComparison.Ordinal) + 3)..].Trim();
        using var anonymous = factory.SharedHost("public-url", ConfigurePublicUrl).CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var unsubscribed = await anonymous.PostAsJsonAsync($"/api/public/communication/{tenant.Id:N}/unsubscribe", new PublicCommunicationTokenRequest(token));
        Assert.Equal(HttpStatusCode.OK, unsubscribed.StatusCode);

        var (_, second) = await EnrolledLeadAsync(client, sequence.Id, address);
        await AssertRejectedAsync(client, tenant.Id, second);
    }

    [Fact]
    public async Task Without_a_public_address_the_step_email_is_rejected()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginAsync(admin);
        var template = await TemplateAsync(client, "Adressiz host", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);
        await ConsentAsync(client, address, "Granted");

        Assert.False((await DraftAsync(client, enrollment.Id)).LinkAvailable);
        await AssertRejectedAsync(client, tenant.Id, enrollment);
    }

    [Fact]
    public async Task A_refusal_in_another_tenant_does_not_affect_sending_and_that_tenant_cannot_draft_or_send()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        var (_, otherAdmin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        using var other = await LoginEmailAsync(otherAdmin);
        var template = await TemplateAsync(client, "Yalıtım", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);
        await ConsentAsync(client, address, "Granted");
        await ConsentAsync(other, address, "Denied");

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Enrollments}/{enrollment.Id}/email-draft")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"))).StatusCode);
        Assert.False((await DraftAsync(client, enrollment.Id)).ConsentBlocked);
        var sent = await AdvanceAsync(client, $"{Enrollments}/{enrollment.Id}/send-email", new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"));
        Assert.True(sent.EmailQueued);
    }

    [Fact]
    public async Task An_opportunity_step_follows_the_refusal_of_the_contact_address()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Kişi tercihi", "crm.opportunity");
        var (sequence, _) = await EmailSequenceAsync(client, "opportunity", template.Id);
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14]));
        string address = $"kisi-{Guid.NewGuid():N}@ornek.com";
        var contact = await PostAsync<ContactDto>(client, "/api/crm/contacts", new SaveContactRequest("Ayşe", "Kaya", company.Id, Email: address));
        var opportunity = await PostAsync<OpportunityDto>(client, "/api/crm/opportunities",
            new SaveOpportunityRequest("Fırsat", company.Id, ContactId: contact.Id));
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, OpportunityId: opportunity.Id));

        // Fırsatın kendisinde adres yok; ret yalnız kişinin adresine yazıldığında gönderim o kişi için durur.
        await ConsentAsync(client, address, "Denied");

        var draft = await DraftAsync(client, enrollment.Id);
        Assert.Equal(("denied", true), (draft.ConsentCode, draft.ConsentBlocked));
        await AssertRejectedAsync(client, tenant.Id, enrollment);
    }

    [Fact]
    public async Task A_draft_without_a_recipient_address_carries_no_consent_code_and_sending_is_rejected()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Adressiz taslak", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var lead = await LeadAsync(client, "Adressiz taslak adayı");
        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));

        var draft = await DraftAsync(client, enrollment.Id);
        Assert.Equal((null, null, false), (draft.RecipientEmail, draft.ConsentCode, draft.ConsentBlocked));
        await AssertRejectedAsync(client, tenant.Id, enrollment);
    }

    [Fact]
    public async Task An_address_the_mail_syntax_accepts_but_the_normalizer_refuses_is_flagged_invalid_and_rejected()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Geçersiz adres", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads",
            new SaveLeadRequest("Geçersiz adres", LastName: "Ak", Email: $"g-{Guid.NewGuid():N}@ornek.com"));
        // Kayıt doğrulaması "ad@ornek" (noktasız alan adı) adresini almaz; kayıt dışı yazılmış böyle bir adres de gönderimi durdurmalıdır.
        using (var scope = factory.OpenScope(tenant.Id))
        {
            await scope.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Persistence.ModulixDbContext>()
                .Set<Modulix.Modules.Crm.Domain.Lead>().Where(l => l.Id == lead.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.Email, "ad@ornek").SetProperty(l => l.NormalizedEmail, (string?)null));
        }

        var enrollment = await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequence.Id, LeadId: lead.Id));
        var draft = await DraftAsync(client, enrollment.Id);
        Assert.Equal(("invalid-address", true), (draft.ConsentCode, draft.ConsentBlocked));
        await AssertRejectedAsync(client, tenant.Id, enrollment);
    }

    [Fact]
    public async Task A_body_that_fits_alone_but_not_with_the_unsubscribe_footer_is_rejected_and_writes_nothing()
    {
        var (tenant, admin) = await SetUpConsentAsync();
        using var client = await LoginEmailAsync(admin);
        var template = await TemplateAsync(client, "Uzun gövde", "crm.lead");
        var (sequence, _) = await EmailSequenceAsync(client, "lead", template.Id);
        var (address, enrollment) = await EnrolledLeadAsync(client, sequence.Id);
        await ConsentAsync(client, address, "Granted");

        // Sınır 500.000: gövde tek başına 499.907 karakter (sınırın altında), alt bilgiyle aşar.
        string body = "<p>" + new string('a', 499_900) + "</p>";
        int tokens = await TokenCountAsync(tenant.Id);
        var response = await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", body));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("bodyHtml", (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);

        var after = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
        Assert.Equal((1, enrollment.Version), (after.CurrentPosition, after.Version));
        Assert.Empty(await QueuedAsync(tenant.Id, enrollment.Id));
        Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [SequenceEnrollmentId] = @e", ("@e", enrollment.Id)));
        Assert.Equal(tokens, await TokenCountAsync(tenant.Id));
    }

    private static void ConfigurePublicUrl(IWebHostBuilder builder) => builder.UseSetting("App:PublicUrl", PublicUrl);

    // Ret bağlantısı genel adres ister: e-posta gönderen testler bu host'u kullanır.
    private async Task<HttpClient> LoginEmailAsync(ModulixUser user)
    {
        var client = factory.SharedHost("public-url", ConfigurePublicUrl).CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpConsentAsync() => SetUpEmailAsync(
        CoreModule.Permissions.ReadCommunication, CoreModule.Permissions.ManageCommunication, CoreModule.Permissions.SuppressCommunication);

    private static async Task<(string Address, SalesSequenceEnrollmentDto Enrollment)> EnrolledLeadAsync(HttpClient client, Guid sequenceId, string? email = null)
    {
        string address = email ?? $"t-{Guid.NewGuid():N}@ornek.com";
        var lead = await PostAsync<LeadDto>(client, "/api/crm/leads", new SaveLeadRequest("Tercih", LastName: "Ak", Email: address));
        return (address, await PostAsync<SalesSequenceEnrollmentDto>(client, Enrollments, new EnrollSequenceRequest(sequenceId, LeadId: lead.Id)));
    }

    private static async Task ConsentAsync(HttpClient client, string address, string status)
    {
        var response = await client.PutAsJsonAsync("/api/communication/preferences",
            new SaveConsentRequest("Email", address, "Marketing", status, null, "test-kaniti", "test", null, null));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<SequenceEmailDraftDto> DraftAsync(HttpClient client, Guid enrollmentId) =>
        (await client.GetFromJsonAsync<SequenceEmailDraftDto>($"{Enrollments}/{enrollmentId}/email-draft"))!;

    // 422 recipientEmail; adım, sürüm, aktivite, kuyruk ve belirteç değişmez.
    private async Task AssertRejectedAsync(HttpClient client, Guid tenantId, SalesSequenceEnrollmentDto enrollment)
    {
        int tokens = await TokenCountAsync(tenantId);
        var response = await client.PostAsJsonAsync($"{Enrollments}/{enrollment.Id}/send-email",
            new SendSequenceEmailRequest(enrollment.Version, "Konu", "<p>x</p>"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("recipientEmail", (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);
        var after = (await client.GetFromJsonAsync<SalesSequenceEnrollmentDto>($"{Enrollments}/{enrollment.Id}"))!;
        Assert.Equal((1, enrollment.Version), (after.CurrentPosition, after.Version));
        Assert.Empty(await QueuedAsync(tenantId, enrollment.Id));
        Assert.Equal(0, await factory.ScalarAsync<int>(tenantId,
            "SELECT COUNT(*) FROM [crm].[Activities] WHERE [SequenceEnrollmentId] = @e", ("@e", enrollment.Id)));
        Assert.Equal(tokens, await TokenCountAsync(tenantId));
    }

    private async Task<int> TokenCountAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Persistence.ModulixDbContext>();
        return await db.CommunicationLinkTokens.CountAsync();
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpEmailAsync(params string[] extra)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id,
            [.. AdminPermissions, ContactsRead, ContactsWrite, CoreModule.Permissions.ReadTemplates, CoreModule.Permissions.ManageTemplates, .. extra],
            Scope.All, admin);
        return (tenant, admin);
    }

    private static Task<TemplateDto> TemplateAsync(HttpClient client, string name, string? entityKey, string status = "Active") =>
        PostAsync<TemplateDto>(client, "/api/templates",
            new SaveTemplateRequest(name, entityKey, null, "Organization", null, status, [new TemplateTextDto("tr", "Konu", "<p>Merhaba</p>")]));

    private static async Task<(SalesSequenceDto Sequence, SalesSequenceStepDto Step)> EmailSequenceAsync(HttpClient client, string target, Guid templateId)
    {
        string name = $"Sıra {Guid.NewGuid():N}"[..20];
        var draft = await PostAsync<SalesSequenceDto>(client, Sequences, new SaveSalesSequenceRequest(name, target));
        var step = await PostAsync<SalesSequenceStepDto>(client, Steps,
            new SaveSalesSequenceStepRequest(draft.Id, "email", "E-posta", EmailTemplateId: templateId));
        Assert.Equal(templateId, step.EmailTemplateId);
        await PostAsync<SalesSequenceStepDto>(client, Steps, new SaveSalesSequenceStepRequest(draft.Id, "task", "Görev"));
        var activate = await client.PutAsJsonAsync($"{Sequences}/{draft.Id}", new SaveSalesSequenceRequest(name, target, "Active", Version: draft.Version));
        Assert.True(activate.IsSuccessStatusCode, await activate.Content.ReadAsStringAsync());
        return ((await activate.Content.ReadFromJsonAsync<SalesSequenceDto>())!, step);
    }

    private async Task<List<QueuedEmail>> QueuedAsync(Guid tenantId, Guid enrollmentId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Persistence.ModulixDbContext>();
        string prefix = $"crm.sequence-step:{enrollmentId:N}:";
        return await db.EmailMessages.AsNoTracking().Where(e => e.Reference!.StartsWith(prefix)).ToListAsync();
    }

    private static async Task<List<Guid>> EnrollmentIdsAsync(HttpClient client)
    {
        var page = (await client.GetFromJsonAsync<JsonObject>($"{Enrollments}?pageSize=100"))!;
        return [.. page["items"]!.AsArray().Select(i => Guid.Parse(i!["id"]!.GetValue<string>()))];
    }

    // Varsayılan kapsamı verilen, tek kayıt türü için istisnası olan rol (ADR-0030).
    private async Task CreateRoleWithOverrideAsync(Guid tenantId, Scope scope, string entityKey, Scope overrideScope, ModulixUser user)
    {
        var role = await factory.CreateRoleAsync(tenantId, AdminPermissions, scope, user);
        using var opened = factory.OpenScope(tenantId);
        var db = opened.ServiceProvider.GetRequiredService<Modulix.Infrastructure.Persistence.ModulixDbContext>();
        db.RoleScopeOverrides.Add(new RoleScopeOverride(role.Id, entityKey, overrideScope));
        await db.SaveChangesAsync();
    }

    private static async Task<SalesSequenceDto> ActiveSequenceAsync(HttpClient client, string name, string target)
    {
        var draft = await PostAsync<SalesSequenceDto>(client, Sequences, new SaveSalesSequenceRequest(name, target));
        await PostAsync<SalesSequenceStepDto>(client, Steps, new SaveSalesSequenceStepRequest(draft.Id, "call", "Ara", RequireOutcome: true));
        await PostAsync<SalesSequenceStepDto>(client, Steps, new SaveSalesSequenceStepRequest(draft.Id, "email", "E-posta", WaitDays: 2));
        await PostAsync<SalesSequenceStepDto>(client, Steps, new SaveSalesSequenceStepRequest(draft.Id, "task", "Görev"));
        var activate = await client.PutAsJsonAsync($"{Sequences}/{draft.Id}", new SaveSalesSequenceRequest(name, target, "Active", Version: draft.Version));
        Assert.True(activate.IsSuccessStatusCode, await activate.Content.ReadAsStringAsync());
        return (await activate.Content.ReadFromJsonAsync<SalesSequenceDto>())!;
    }

    private static Task<LeadDto> LeadAsync(HttpClient client, string subject) =>
        PostAsync<LeadDto>(client, "/api/crm/leads", new SaveLeadRequest(subject, LastName: "Yılmaz"));

    private static async Task<MyWork> MyWorkAsync(HttpClient client)
    {
        var dto = (await client.GetFromJsonAsync<MyWorkDto>("/api/crm/my-work"))!;
        return new MyWork(dto.Overdue, dto.DueToday, dto.Tomorrow, dto.Later);
    }

    private static async Task<SequenceAdvanceDto> AdvanceAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<SequenceAdvanceDto>())!;
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, AdminPermissions, Scope.All, admin);
        return (tenant, admin);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private sealed record MyWork(
        IReadOnlyList<MyWorkItemDto> Overdue, IReadOnlyList<MyWorkItemDto> DueToday, IReadOnlyList<MyWorkItemDto> Tomorrow, IReadOnlyList<MyWorkItemDto> Later)
    {
        public IEnumerable<MyWorkItemDto> All => Overdue.Concat(DueToday).Concat(Tomorrow).Concat(Later);
    }
}
