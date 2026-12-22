using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Templates;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Templates;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0066 dilim d1a: e-posta şablonları. CRUD, katalog, önizleme, doğrulama, eşzamanlılık, tenant izolasyonu, kapsam görünürlüğü ve yetki,
/// deneme e-postası (kuyruk satırı) ve denetim kaydı (gövdesiz). Mailpit gerekmez: kuyruk satırı veritabanından okunur.
/// </summary>
public sealed class EmailTemplateTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates";
    private const string Marker = "GOVDE-ISARETI-7431";

    private sealed record Setup(Guid TenantId, ModulixUser Admin, HttpClient Client);

    private static readonly TemplateTextDto[] TrText = [new("tr", "Merhaba {{alan.subject}}", "<p>Sayın {{alan.subject}}, {{gonderen.ad}}</p>")];

    // ---------- (a) mutlu yol ----------

    [Fact]
    public async Task Create_read_update_preview_and_delete_work_and_a_record_script_is_encoded()
    {
        Setup setup = await SetUpAsync();
        TemplateCatalogDto catalog = await ReadAsync<TemplateCatalogDto>(await setup.Client.GetAsync($"{Api}/catalog"), HttpStatusCode.OK);
        TemplateEntityDto company = Assert.Single(catalog.Entities, e => e.EntityKey == CrmModule.Entities.Lead);
        Assert.NotEmpty(company.Fields);
        Assert.Contains("gonderen.ad", catalog.SenderFields);

        TemplateDto created = await CreateAsync(setup.Client, "Teklif", CrmModule.Entities.Lead);
        Assert.Equal("Organization", created.Scope);
        Assert.Contains(await ReadAsync<List<TemplateDto>>(await setup.Client.GetAsync(Api), HttpStatusCode.OK), t => t.Id == created.Id);

        TemplateDto updated = await ReadAsync<TemplateDto>(await setup.Client.PutAsJsonAsync($"{Api}/{created.Id}",
            Request("Teklif 2", CrmModule.Entities.Lead, version: created.Version)), HttpStatusCode.OK);
        Assert.Equal("Teklif 2", updated.Name);
        Assert.True(updated.Version > created.Version);

        LeadDto record = await CreateCompanyAsync(setup.Client, "<script>alert(1)</script>");
        FilledTemplateDto filled = await ReadAsync<FilledTemplateDto>(
            await setup.Client.PostAsJsonAsync($"{Api}/{created.Id}/preview", new FillTemplateRequest("tr", record.Id)), HttpStatusCode.OK);
        Assert.Contains("&lt;script&gt;", filled.BodyHtml);
        Assert.DoesNotContain("<script", filled.BodyHtml, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Merhaba ", filled.Subject);

        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/{created.Id}?version={updated.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"{Api}/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Body_is_sanitized_when_saved()
    {
        Setup setup = await SetUpAsync();
        TemplateDto created = await ReadAsync<TemplateDto>(await setup.Client.PostAsJsonAsync(Api, Request("Temiz", null,
            texts: [new TemplateTextDto("tr", "Konu", "<p>iyi</p><script>alert(1)</script><a href=\"javascript:alert(1)\">x</a>")])), HttpStatusCode.Created);

        string body = Assert.Single(created.Texts).BodyHtml;
        Assert.Contains("<p>iyi</p>", body);
        Assert.DoesNotContain("script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Preview_uses_the_requested_language_then_falls_back_to_turkish()
    {
        Setup setup = await SetUpAsync();
        TemplateDto created = await ReadAsync<TemplateDto>(await setup.Client.PostAsJsonAsync(Api, Request("Çok dilli", null,
            texts: [new("tr", "Konu TR", "<p>tr</p>"), new("en", "Subject EN", "<p>en</p>")])), HttpStatusCode.Created);

        FilledTemplateDto en = await ReadAsync<FilledTemplateDto>(
            await setup.Client.PostAsJsonAsync($"{Api}/{created.Id}/preview", new FillTemplateRequest("en")), HttpStatusCode.OK);
        FilledTemplateDto az = await ReadAsync<FilledTemplateDto>(
            await setup.Client.PostAsJsonAsync($"{Api}/{created.Id}/preview", new FillTemplateRequest("az")), HttpStatusCode.OK);

        Assert.Equal(("en", "Subject EN"), (en.Language, en.Subject));
        Assert.Equal("tr", az.Language);
    }

    // ---------- (b) doğrulama ----------

    [Fact]
    public async Task Invalid_requests_get_400_with_the_failing_field()
    {
        Setup setup = await SetUpAsync();
        string longBody = "<p>" + new string('a', TemplateRules.BodyMaxLength) + "</p>";
        (SaveTemplateRequest Request, string Field)[] cases =
        [
            (Request("", null), "name"),
            (Request("Ad", null, texts: []), "texts"),
            (Request("Ad", null, texts: [new("de", "Konu", "<p>x</p>")]), "texts"),
            (Request("Ad", null, texts: [new("tr", "", "<p>x</p>")]), "texts"),
            (Request("Ad", null, texts: [new("tr", "Konu", "")]), "texts"),
            (Request("Ad", null, texts: [new("tr", "Konu", longBody)]), "texts"),
            (Request("Ad", null, texts: [new("tr", "Konu", "<p>x</p>"), new("tr", "Konu 2", "<p>y</p>")]), "texts"),
            (Request("Ad", CrmModule.Entities.Lead, texts: [new("tr", "Konu", "<p>{{alan.yok}}</p>")]), "texts"),
            (Request("Ad", "yok.kayit"), "entityKey"),
            (Request("Ad", null) with { Scope = "Garip" }, "scope"),
            (Request("Ad", null) with { Scope = "Team", TeamId = null }, "teamId"),
            (Request("Ad", null) with { Status = "Garip" }, "status"),
            (Request(new string('x', EmailTemplate.NameMaxLength + 1), null), "name"),
        ];

        foreach ((SaveTemplateRequest request, string field) in cases)
        {
            HttpResponseMessage response = await setup.Client.PostAsJsonAsync(Api, request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(field, (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["field"]);
        }
    }

    [Fact]
    public async Task Stale_version_and_duplicate_name_get_409_and_delete_needs_a_version()
    {
        Setup setup = await SetUpAsync();
        TemplateDto first = await CreateAsync(setup.Client, "Aynı ad", null);
        await ReadAsync<TemplateDto>(await setup.Client.PutAsJsonAsync($"{Api}/{first.Id}", Request("Aynı ad", null, version: first.Version)), HttpStatusCode.OK);

        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PutAsJsonAsync($"{Api}/{first.Id}", Request("Aynı ad", null, version: first.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.DeleteAsync($"{Api}/{first.Id}?version={first.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.DeleteAsync($"{Api}/{first.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PostAsJsonAsync(Api, Request("  AYNI   ad ", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await setup.Client.PostAsJsonAsync(Api, Request("Aynı ad", null) with { Scope = "Personal" })).StatusCode);
    }

    [Fact]
    public async Task A_draft_template_cannot_be_previewed()
    {
        Setup setup = await SetUpAsync();
        TemplateDto draft = await ReadAsync<TemplateDto>(await setup.Client.PostAsJsonAsync(Api, Request("Taslak", null) with { Status = "Draft" }), HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync($"{Api}/{draft.Id}/preview", new FillTemplateRequest())).StatusCode);
    }

    // ---------- (c) tenant izolasyonu ----------

    [Fact]
    public async Task Another_tenant_cannot_list_read_change_delete_or_fill_a_template()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        TemplateDto template = await CreateAsync(a.Client, "A şablonu", CrmModule.Entities.Lead);
        LeadDto recordOfA = await CreateCompanyAsync(a.Client, "A firması");

        Assert.DoesNotContain(await ReadAsync<List<TemplateDto>>(await b.Client.GetAsync(Api), HttpStatusCode.OK), t => t.Id == template.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Api}/{template.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PutAsJsonAsync($"{Api}/{template.Id}", Request("Ele geçirildi", null, version: template.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"{Api}/{template.Id}?version={template.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{Api}/{template.Id}/preview", new FillTemplateRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{Api}/{template.Id}/test-email", new FillTemplateRequest())).StatusCode);

        // B'nin kendi şablonu A'nın kaydıyla doldurulamaz.
        TemplateDto own = await CreateAsync(b.Client, "B şablonu", CrmModule.Entities.Lead);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{Api}/{own.Id}/preview", new FillTemplateRequest("tr", recordOfA.Id))).StatusCode);

        // A'nın şablonu etkilenmedi.
        Assert.Equal("A şablonu", (await ReadAsync<TemplateDto>(await a.Client.GetAsync($"{Api}/{template.Id}"), HttpStatusCode.OK)).Name);
    }

    // ---------- (d) yetki ----------

    [Fact]
    public async Task Anonymous_gets_401_and_a_member_without_permission_gets_403()
    {
        Setup setup = await SetUpAsync();
        using HttpClient anonymous = NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Api, Request("x", null))).StatusCode);

        (_, HttpClient nobody) = await AddMemberAsync(setup.TenantId, []);
        TemplateDto template = await CreateAsync(setup.Client, "Yetki", null);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Api}/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Api}/{template.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.PostAsJsonAsync(Api, Request("x", null) with { Scope = "Personal" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.PostAsJsonAsync($"{Api}/{template.Id}/preview", new FillTemplateRequest())).StatusCode);
    }

    [Fact]
    public async Task Read_permission_cannot_write_organization_or_team_templates_but_manages_personal_ones()
    {
        Setup setup = await SetUpAsync();
        TemplateDto organization = await CreateAsync(setup.Client, "Kuruluş", null);
        (_, HttpClient reader) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);

        Assert.Contains(await ReadAsync<List<TemplateDto>>(await reader.GetAsync(Api), HttpStatusCode.OK), t => t.Id == organization.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Api, Request("Okuyucu kuruluş", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Api, Request("Okuyucu ekip", null) with { Scope = "Team", TeamId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Api}/{organization.Id}", Request("Değişti", null, version: organization.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Api}/{organization.Id}?version={organization.Version}")).StatusCode);

        TemplateDto personal = await ReadAsync<TemplateDto>(await reader.PostAsJsonAsync(Api, Request("Kişisel", null) with { Scope = "Personal" }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.OK, (await reader.PutAsJsonAsync($"{Api}/{personal.Id}", Request("Kişisel 2", null, version: personal.Version) with { Scope = "Personal" })).StatusCode);
    }

    [Fact]
    public async Task A_personal_template_is_invisible_to_everyone_else_including_the_administrator()
    {
        Setup setup = await SetUpAsync();
        (ModulixUser _, HttpClient reader) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);
        TemplateDto personal = await ReadAsync<TemplateDto>(await reader.PostAsJsonAsync(Api, Request("Gizli kişisel", null) with { Scope = "Personal" }), HttpStatusCode.Created);
        (_, HttpClient other) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);

        foreach (HttpClient client in new[] { setup.Client, other })
        {
            Assert.DoesNotContain(await ReadAsync<List<TemplateDto>>(await client.GetAsync(Api), HttpStatusCode.OK), t => t.Id == personal.Id);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Api}/{personal.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"{Api}/{personal.Id}", Request("Ele geçirildi", null, version: personal.Version) with { Scope = "Personal" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{Api}/{personal.Id}?version={personal.Version}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"{Api}/{personal.Id}/preview", new FillTemplateRequest())).StatusCode);
        }
    }

    // ---------- (e) kaydı göremeyen kullanıcı ----------

    [Fact]
    public async Task Preview_of_a_record_the_user_cannot_read_is_404()
    {
        Setup setup = await SetUpAsync();
        TemplateDto template = await CreateAsync(setup.Client, "Kayıtlı", CrmModule.Entities.Lead);
        LeadDto record = await CreateCompanyAsync(setup.Client, "Gizli firma");
        (_, HttpClient reader) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);

        Assert.Equal(HttpStatusCode.NotFound, (await reader.PostAsJsonAsync($"{Api}/{template.Id}/preview", new FillTemplateRequest("tr", record.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/preview", new FillTemplateRequest("tr", Guid.NewGuid()))).StatusCode);

        TemplateCatalogDto catalog = await ReadAsync<TemplateCatalogDto>(await reader.GetAsync($"{Api}/catalog"), HttpStatusCode.OK);
        Assert.DoesNotContain(catalog.Entities, e => e.EntityKey == CrmModule.Entities.Lead);
    }

    // ---------- (f) deneme e-postası ----------

    [Fact]
    public async Task Test_email_is_queued_only_for_the_caller_own_address_and_is_rate_limited()
    {
        Setup setup = await SetUpAsync();
        TemplateDto template = await CreateAsync(setup.Client, "Deneme", null);
        string reference = $"core.template-test:{setup.Admin.Id:N}:";

        for (int i = 0; i < TemplateRules.TestEmailPerHour; i++)
        {
            // Alıcı istekten alınmaz; fazladan "to" alanı yok sayılır.
            HttpResponseMessage response = await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/test-email", new { language = "tr", to = "baskasi@example.com" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        List<QueuedMailRow> rows = await QueuedAsync(reference);
        Assert.Equal(TemplateRules.TestEmailPerHour, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(setup.Admin.Email, r.ToAddress);
            Assert.StartsWith(TemplateRules.TestSubjectPrefix, r.Subject);
        });
        Assert.Equal(HttpStatusCode.TooManyRequests, (await setup.Client.PostAsJsonAsync($"{Api}/{template.Id}/test-email", new FillTemplateRequest())).StatusCode);
        Assert.Equal(TemplateRules.TestEmailPerHour, (await QueuedAsync(reference)).Count);
    }

    [Fact]
    public async Task Test_email_is_a_write_and_is_refused_for_an_unauthenticated_or_unauthorized_caller()
    {
        Setup setup = await SetUpAsync();
        TemplateDto template = await CreateAsync(setup.Client, "Deneme yetki", null);
        using HttpClient anonymous = NewClient();
        (_, HttpClient nobody) = await AddMemberAsync(setup.TenantId, []);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync($"{Api}/{template.Id}/test-email", new FillTemplateRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.PostAsJsonAsync($"{Api}/{template.Id}/test-email", new FillTemplateRequest())).StatusCode);
        Assert.Empty(await QueuedAsync($"core.template-test:{setup.Admin.Id:N}:"));
    }

    // ---------- (g) denetim ----------

    [Fact]
    public async Task Writes_are_audited_without_the_body()
    {
        Setup setup = await SetUpAsync();
        TemplateDto created = await ReadAsync<TemplateDto>(await setup.Client.PostAsJsonAsync(Api, Request("Denetimli", null,
            texts: [new("tr", "Gizli konu 8842", $"<p>{Marker}</p>")])), HttpStatusCode.Created);
        TemplateDto updated = await ReadAsync<TemplateDto>(await setup.Client.PutAsJsonAsync($"{Api}/{created.Id}",
            Request("Denetimli 2", null, texts: [new("tr", "Gizli konu 8842", $"<p>{Marker} 2</p>")], version: created.Version)), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/{created.Id}?version={updated.Version}")).StatusCode);

        using IServiceScope scope = TenantScope(setup.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var audit = await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.EmailTemplate && a.RecordId == created.Id).ToListAsync();

        Assert.Equal(3, audit.Count);
        Assert.All(audit, a =>
        {
            Assert.DoesNotContain(Marker, a.Changes);
            Assert.DoesNotContain("8842", a.Changes);
        });
    }

    // ---------- (h) listeden etkinleştirme ve sahip değiştirme (d2) ----------

    [Fact]
    public async Task Deactivate_and_activate_change_only_the_status_and_repeating_is_a_no_op()
    {
        Setup setup = await SetUpAsync();
        TemplateDto created = await CreateAsync(setup.Client, "Aç kapa", null);

        TemplateDto off = await SetStatusAsync(setup.Client, created.Id, "deactivate", created.Version, HttpStatusCode.OK);
        Assert.Equal(("Draft", created.Version + 1), (off.Status, off.Version));
        Assert.Equal(created.Texts, off.Texts);

        // Zaten o durumdaysa eski sürümle de 200; sürüm ve denetim değişmez.
        TemplateDto again = await SetStatusAsync(setup.Client, created.Id, "deactivate", created.Version, HttpStatusCode.OK);
        Assert.Equal(off.Version, again.Version);
        Assert.Equal(2, (await AuditChangesAsync(setup.TenantId, created.Id)).Count);

        Assert.Equal(HttpStatusCode.Conflict,
            (await setup.Client.PostAsJsonAsync($"{Api}/{created.Id}/activate", new SetTemplateStatusRequest(created.Version))).StatusCode);
        TemplateDto on = await SetStatusAsync(setup.Client, created.Id, "activate", off.Version, HttpStatusCode.OK);
        Assert.Equal("Active", on.Status);
    }

    [Fact]
    public async Task Personal_template_handover_moves_visibility_to_the_new_owner_and_is_audited()
    {
        Setup setup = await SetUpAsync();
        (ModulixUser _, HttpClient first) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);
        (ModulixUser second, HttpClient secondClient) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);
        TemplateDto personal = await ReadAsync<TemplateDto>(await first.PostAsJsonAsync(Api, Request("Devir", null) with { Scope = "Personal" }), HttpStatusCode.Created);

        HttpResponseMessage response = await first.PutAsJsonAsync($"{Api}/{personal.Id}/owner", new ChangeTemplateOwnerRequest(second.Id, personal.Version));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync($"{Api}/{personal.Id}")).StatusCode);
        TemplateDto moved = await ReadAsync<TemplateDto>(await secondClient.GetAsync($"{Api}/{personal.Id}"), HttpStatusCode.OK);
        Assert.Equal((second.Id, personal.Version + 1), (moved.OwnerUserId, moved.Version));
        Assert.Contains(await AuditChangesAsync(setup.TenantId, personal.Id), c => c.Contains("ownerUserId") && c.Contains(second.Id.ToString()));
    }

    [Fact]
    public async Task Owner_change_rejects_stale_version_invalid_target_and_name_clash()
    {
        Setup setup = await SetUpAsync();
        Setup other = await SetUpAsync();
        (ModulixUser target, HttpClient targetClient) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);
        (ModulixUser noRead, _) = await AddMemberAsync(setup.TenantId, []);
        (ModulixUser passive, _) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);
        (ModulixUser support, _) = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);
        await SetMembershipStatusAsync(setup.TenantId, passive.Id, MembershipStatus.Disabled);
        await SetMembershipStatusAsync(setup.TenantId, support.Id, MembershipStatus.Support);
        TemplateDto personal = await ReadAsync<TemplateDto>(
            await setup.Client.PostAsJsonAsync(Api, Request("Çakışan", null) with { Scope = "Personal" }), HttpStatusCode.Created);
        TemplateDto organization = await CreateAsync(setup.Client, "Kuruluş devri", null);

        // Boş, üye olmayan, pasif, destek üyesi, başka firmanın kullanıcısı ve (kişiselde) okuma izni olmayan hedef.
        foreach (Guid? owner in new Guid?[] { null, Guid.Empty, Guid.NewGuid(), passive.Id, support.Id, other.Admin.Id, noRead.Id })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await ChangeOwnerAsync(setup.Client, personal.Id, owner, personal.Version)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await ChangeOwnerAsync(setup.Client, personal.Id, target.Id, personal.Version + 5)).StatusCode);
        await ReadAsync<TemplateDto>(await targetClient.PostAsJsonAsync(Api, Request("Çakışan", null) with { Scope = "Personal" }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await ChangeOwnerAsync(setup.Client, personal.Id, target.Id, personal.Version)).StatusCode);

        // Kuruluş şablonunda sahiplik bilgi amaçlıdır: okuma izni aranmaz.
        TemplateDto changed = await ReadAsync<TemplateDto>(await ChangeOwnerAsync(setup.Client, organization.Id, noRead.Id, organization.Version), HttpStatusCode.OK);
        Assert.Equal(noRead.Id, changed.OwnerUserId);
    }

    [Fact]
    public async Task Status_and_owner_changes_are_isolated_by_tenant_and_permission()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        TemplateDto organization = await CreateAsync(a.Client, "A kuruluş", null);
        (ModulixUser reader, HttpClient readerClient) = await AddMemberAsync(a.TenantId, [CoreModule.Permissions.ReadTemplates]);
        TemplateDto personal = await ReadAsync<TemplateDto>(
            await readerClient.PostAsJsonAsync(Api, Request("A kişisel", null) with { Scope = "Personal" }), HttpStatusCode.Created);

        // Başka firma ve (kişiselde) yönetici dahil başkası: 404.
        foreach ((HttpClient client, TemplateDto template) in new[] { (b.Client, organization), (b.Client, personal), (a.Client, personal) })
        {
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.PostAsJsonAsync($"{Api}/{template.Id}/deactivate", new SetTemplateStatusRequest(template.Version))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await ChangeOwnerAsync(client, template.Id, b.Admin.Id, template.Version)).StatusCode);
        }

        // Yönetim izni olmadan kuruluş şablonu: 403.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readerClient.PostAsJsonAsync($"{Api}/{organization.Id}/deactivate", new SetTemplateStatusRequest(organization.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeOwnerAsync(readerClient, organization.Id, reader.Id, organization.Version)).StatusCode);

        // Destek erişimi yazamaz.
        await SetMembershipStatusAsync(a.TenantId, a.Admin.Id, MembershipStatus.Support);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await a.Client.PostAsJsonAsync($"{Api}/{organization.Id}/deactivate", new SetTemplateStatusRequest(organization.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeOwnerAsync(a.Client, organization.Id, reader.Id, organization.Version)).StatusCode);
    }

    // ---------- yardımcılar ----------

    private static async Task<TemplateDto> SetStatusAsync(HttpClient client, Guid id, string action, long version, HttpStatusCode expected) =>
        await ReadAsync<TemplateDto>(await client.PostAsJsonAsync($"{Api}/{id}/{action}", new SetTemplateStatusRequest(version)), expected);

    private static Task<HttpResponseMessage> ChangeOwnerAsync(HttpClient client, Guid id, Guid? ownerUserId, long version) =>
        client.PutAsJsonAsync($"{Api}/{id}/owner", new ChangeTemplateOwnerRequest(ownerUserId, version));

    private async Task SetMembershipStatusAsync(Guid tenantId, Guid userId, MembershipStatus status)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Memberships.Where(m => m.UserId == userId && m.TenantId == tenantId)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, status));
    }

    private async Task<List<string>> AuditChangesAsync(Guid tenantId, Guid templateId)
    {
        using IServiceScope scope = TenantScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.EmailTemplate && a.RecordId == templateId)
            .Select(a => a.Changes).ToListAsync();
    }

    private static SaveTemplateRequest Request(
        string name, string? entityKey, IReadOnlyList<TemplateTextDto>? texts = null, long version = 0) =>
        new(name, entityKey, null, "Organization", null, "Active", texts ?? (entityKey is null ? [new("tr", "Konu", "<p>Merhaba {{gonderen.ad}}</p>")] : TrText), version);

    private static async Task<TemplateDto> CreateAsync(HttpClient client, string name, string? entityKey) =>
        await ReadAsync<TemplateDto>(await client.PostAsJsonAsync(Api, Request(name, entityKey)), HttpStatusCode.Created);

    private static async Task<LeadDto> CreateCompanyAsync(HttpClient client, string name) =>
        await ReadAsync<LeadDto>(await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest(name, FirstName: "Mehmet", LastName: "Kaya")), HttpStatusCode.Created);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, admin, await LoginAsync(admin));
    }

    private async Task<(ModulixUser User, HttpClient Client)> AddMemberAsync(Guid tenantId, IReadOnlyCollection<string> permissions)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        if (permissions.Count > 0)
        {
            await factory.CreateRoleAsync(tenantId, permissions, user);
        }

        return (user, await LoginAsync(user));
    }

    private HttpClient NewClient() =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = NewClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private IServiceScope TenantScope(Guid tenantId)
    {
        IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Modulix.Api.Tenancy.HttpTenantContextAccessor>().Current =
            new Modulix.Core.Contracts.Tenancy.TenantContext(tenantId, Guid.Empty, Guid.Empty);
        return scope;
    }

    private sealed record QueuedMailRow(string ToAddress, string Subject);

    private async Task<List<QueuedMailRow>> QueuedAsync(string referencePrefix)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.EmailMessages.AsNoTracking().Where(e => e.Reference != null && e.Reference.StartsWith(referencePrefix))
            .Select(e => new QueuedMailRow(e.ToAddress, e.Subject)).ToListAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
