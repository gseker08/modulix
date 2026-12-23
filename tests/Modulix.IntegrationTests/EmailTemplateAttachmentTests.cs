using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Crm;
using Modulix.Shared.Templates;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0066 dilim d2: şablon ek dosyaları (uçlar, teklif gönderimi ve deneme e-postası). Otomasyon yolu EmailTemplateAutomationTests'tedir.</summary>
public sealed partial class EmailTemplateUseTests
{
    private static readonly byte[] Pdf = "%PDF-1.4 ornek"u8.ToArray();

    [Fact]
    public async Task Attachments_are_uploaded_downloaded_and_sent_with_the_quote_and_the_test_email()
    {
        Setup s = await SetUpAsync();
        TemplateDto template = await CreateTemplateAsync(s.Admin, "Ekli", null, "Konu", "<p>x</p>");
        TemplateDto first = await ReadAsync<TemplateDto>(await UploadAsync(s.Admin, template.Id, "..\\gizli/fiyat.pdf", Pdf, template.Version), HttpStatusCode.OK);
        TemplateDto both = await ReadAsync<TemplateDto>(await UploadAsync(s.Admin, template.Id, "not.txt", "not"u8.ToArray(), first.Version), HttpStatusCode.OK);
        Assert.Equal(["fiyat.pdf", "not.txt"], both.Attachments!.Select(a => a.FileName));
        Assert.True(both.Version > first.Version);
        Guid pdf = both.Attachments![0].Id;

        // Depo anahtarı hiçbir yanıtta yoktur.
        Assert.DoesNotContain("storageKey", await s.Admin.GetStringAsync($"{Api}/{template.Id}"), StringComparison.OrdinalIgnoreCase);

        using HttpResponseMessage download = await s.Admin.GetAsync($"{Api}/{template.Id}/attachments/{pdf}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync());

        QuoteDto quote = await PresentedQuoteAsync(s);
        string all = NewAddress();
        string some = NewAddress();
        string none = NewAddress();
        foreach ((string to, Guid[]? ids) in new (string, Guid[]?)[] { (all, null), (some, [pdf]), (none, []) })
        {
            await ReadAsync<QuoteShareLinkCreatedDto>(await SendWithAsync(s.Admin, quote.Id, to, template.Id, ids), HttpStatusCode.Created);
        }

        Assert.Equal(["fiyat.pdf", "not.txt"], await QueuedFilesAsync(all));
        Assert.Equal(["fiyat.pdf"], await QueuedFilesAsync(some));
        Assert.Empty(await QueuedFilesAsync(none));

        // Başka şablonun (ya da uydurma) ek kimliği reddedilir.
        TemplateDto other = await CreateTemplateAsync(s.Admin, "Diğer", null, "Konu", "<p>x</p>");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendWithAsync(s.Admin, quote.Id, NewAddress(), other.Id, [pdf])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.GetAsync($"{Api}/{other.Id}/attachments/{pdf}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.DeleteAsync($"{Api}/{other.Id}/attachments/{pdf}?version={other.Version}")).StatusCode);

        await ReadAsync<FilledTemplateDto>(await s.Admin.PostAsJsonAsync($"{Api}/{template.Id}/test-email", new FillTemplateRequest("tr")), HttpStatusCode.OK);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            QueuedEmail test = await db.EmailMessages.AsNoTracking().SingleAsync(e => e.TenantId == s.TenantId && e.Reference!.StartsWith("core.template-test:"));
            Assert.Equal(2, await db.EmailAttachments.CountAsync(a => a.TenantId == s.TenantId && a.EmailMessageId == test.Id));
        }

        // Silme sürüm ister; şablonun eki kalkar, kuyruktaki eklerin satırı kalır.
        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.DeleteAsync($"{Api}/{template.Id}/attachments/{pdf}?version={first.Version}")).StatusCode);
        TemplateDto after = await ReadAsync<TemplateDto>(
            await s.Admin.DeleteAsync($"{Api}/{template.Id}/attachments/{pdf}?version={both.Version}"), HttpStatusCode.OK);
        Assert.Equal("not.txt", Assert.Single(after.Attachments!).FileName);
        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"{Api}/{template.Id}?version={after.Version}")).StatusCode);
        Assert.Equal(["fiyat.pdf"], await QueuedFilesAsync(some));
    }

    [Fact]
    public async Task Attachment_count_total_size_type_and_version_are_checked()
    {
        Setup s = await SetUpAsync();
        TemplateDto template = await CreateTemplateAsync(s.Admin, "Sınır", null, "Konu", "<p>x</p>");

        foreach ((string name, byte[] content) in new[]
                 {
                     ("zararli.exe", Pdf), ("sahte.pdf", "metin"u8.ToArray()), ("bos.pdf", Array.Empty<byte>()), ("buyuk.pdf", Big(10 * 1024 * 1024 + 1)),
                 })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(s.Admin, template.Id, name, content, template.Version)).StatusCode);
        }

        TemplateDto current = await ReadAsync<TemplateDto>(
            await UploadAsync(s.Admin, template.Id, "a.pdf", Big(6 * 1024 * 1024), template.Version), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(s.Admin, template.Id, "b.pdf", Big(5 * 1024 * 1024), current.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await UploadAsync(s.Admin, template.Id, "b.pdf", Pdf, template.Version)).StatusCode);

        for (int i = 2; i <= 5; i++)
        {
            current = await ReadAsync<TemplateDto>(await UploadAsync(s.Admin, template.Id, $"{i}.pdf", Pdf, current.Version), HttpStatusCode.OK);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(s.Admin, template.Id, "6.pdf", Pdf, current.Version)).StatusCode);
        Assert.Equal(5, (await s.Admin.GetFromJsonAsync<TemplateDto>($"{Api}/{template.Id}"))!.Attachments!.Count);
    }

    [Fact]
    public async Task Attachments_follow_tenant_isolation_and_template_permissions()
    {
        Setup s = await SetUpAsync();
        Setup other = await SetUpAsync();
        TemplateDto organization = await CreateTemplateAsync(s.Admin, "Kurum", null, "Konu", "<p>x</p>");
        TemplateDto personal = await CreateTemplateAsync(s.Admin, "Kişisel", null, "Konu", "<p>x</p>", scope: "Personal");
        TemplateDto withFile = await ReadAsync<TemplateDto>(await UploadAsync(s.Admin, organization.Id, "a.pdf", Pdf, organization.Version), HttpStatusCode.OK);
        TemplateDto mine = await ReadAsync<TemplateDto>(await UploadAsync(s.Admin, personal.Id, "b.pdf", Pdf, personal.Version), HttpStatusCode.OK);
        string url = $"{Api}/{organization.Id}/attachments/{withFile.Attachments![0].Id}";

        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.DeleteAsync($"{url}?version={withFile.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(other.Admin, organization.Id, "c.pdf", Pdf, withFile.Version)).StatusCode);

        using HttpClient reader = await MemberAsync(s.TenantId, [QuotesRead, CoreModule.Permissions.ReadTemplates]);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, organization.Id, "c.pdf", Pdf, withFile.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{url}?version={withFile.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"{Api}/{personal.Id}/attachments/{mine.Attachments![0].Id}")).StatusCode);

        using HttpClient nobody = await MemberAsync(s.TenantId, [QuotesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(url)).StatusCode);
    }

    internal static MultipartFormDataContent Upload(string fileName, byte[] content, long version)
    {
        ByteArrayContent file = new(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent { { new StringContent(version.ToString(System.Globalization.CultureInfo.InvariantCulture)), "version" }, { file, "file", fileName } };
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid templateId, string fileName, byte[] content, long version)
    {
        using MultipartFormDataContent form = Upload(fileName, content, version);
        return await client.PostAsync($"{Api}/{templateId}/attachments", form);
    }

    private static byte[] Big(int size)
    {
        byte[] content = new byte[size];
        Pdf.CopyTo(content, 0);
        return content;
    }

    private static Task<HttpResponseMessage> SendWithAsync(HttpClient client, Guid quoteId, string to, Guid templateId, Guid[]? attachmentIds) =>
        client.PostAsJsonAsync($"/api/crm/quotes/{quoteId}/share-links", new CreateQuoteShareLinkRequest(
            RecipientEmail: to, SendEmail: true, TemplateId: templateId, Subject: "Konu", BodyHtml: "<p>x</p>", AttachmentIds: attachmentIds));

    private async Task<string[]> QueuedFilesAsync(string address)
    {
        QueuedEmail queued = await QueuedAsync(address);
        using IServiceScope scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EmailAttachments.AsNoTracking()
            .Where(a => a.EmailMessageId == queued.Id).OrderBy(a => a.FileName).Select(a => a.FileName).ToArrayAsync();
    }
}
