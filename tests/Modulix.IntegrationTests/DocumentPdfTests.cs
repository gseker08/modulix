using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Modules;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Account;
using Modulix.Shared.Auth;
using Modulix.Shared.Templates;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0066 dilim d4: PDF üreticisi ve örnek PDF ucu (mutlu yol, doğrulama, tenant izolasyonu, yetki).</summary>
public sealed partial class DocumentPdfTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/templates/documents";

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWpBywAAAABJRU5ErkJggg==");

    private sealed record Setup(Guid TenantId, HttpClient Client);

    [Fact]
    public async Task Sample_pdf_has_labels_watermark_logo_header_footer_and_page_number()
    {
        Setup setup = await SetUpAsync();
        ByteArrayContent logo = new(Png);
        logo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        Assert.True((await setup.Client.PutAsync("/api/settings/logo", logo)).IsSuccessStatusCode);
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Teklif mektubu") with
        {
            Texts =
            [
                new("tr", "<h1>Iğdır şubesi İş</h1><p>{{alan.subject}}</p><table><tr><td><ul><li>{{sirket.ad}}</li></ul></td></tr></table>",
                    "<b>düz üst</b>", "alt bilgi {{sirket.ad}}"),
                new("az", "<p>Əməkdaşlıq təklifi ə Ə ğ ş ı İ ₺</p>"),
            ],
        });
        string company = await CompanyNameAsync(setup.TenantId);
        DocumentTemplateCatalogDto catalog = (await setup.Client.GetFromJsonAsync<DocumentTemplateCatalogDto>($"{Api}/catalog"))!;
        string label = catalog.Entities.Single(e => e.EntityKey == CrmModule.Entities.Lead).Fields.Single(f => f.Name == "subject").Label;

        // Taslakta da çalışır.
        HttpResponseMessage response = await setup.Client.GetAsync($"{Api}/{template.Id}/sample-pdf?language=tr");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        byte[] pdf = await response.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        string text = Extract(pdf);
        foreach (string expected in new[] { "Iğdır şubesi İş", $"[{label}]", company, "<b>düz üst</b>", "alt bilgi " + company, "ÖRNEK", "Sayfa 1 / 1" })
        {
            Assert.Contains(Compact(expected), text, StringComparison.Ordinal);
        }

        Assert.Contains("/Subtype /Image", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);

        string az = Extract(await setup.Client.GetByteArrayAsync($"{Api}/{template.Id}/sample-pdf?language=az"));
        Assert.Contains(Compact("Əməkdaşlıq təklifi ə Ə ğ ş ı İ ₺"), az, StringComparison.Ordinal);
        Assert.Contains(Compact("Səhifə 1 / 1"), az, StringComparison.Ordinal);

        // Örnek çıktı denetime yazılmaz (yalnızca oluşturma kaydı vardır).
        using IServiceScope scope = TenantScope(setup.TenantId);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().AuditLog.CountAsync(a => a.RecordId == template.Id));
    }

    [Fact]
    public async Task Too_long_too_complex_and_unknown_language_are_rejected_and_broken_html_renders()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateDto longer = await CreateAsync(setup.Client, Request("Uzun", "<p>x" + string.Concat(Enumerable.Repeat("<br>", 1500)) + "</p>"));
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.GetAsync($"{Api}/{longer.Id}/sample-pdf")).StatusCode);
        DocumentTemplateDto deep = await CreateAsync(setup.Client, Request("Derin", string.Concat(Enumerable.Repeat("<ul><li>a", 9))));
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.GetAsync($"{Api}/{deep.Id}/sample-pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.GetAsync($"{Api}/{deep.Id}/sample-pdf?language=de")).StatusCode);

        DocumentTemplateDto broken = await CreateAsync(setup.Client, Request(
            "Bozuk", "<table><tr><td><b>a</p></td></table></ul><li>b " + new string('w', 2000)));
        HttpResponseMessage response = await setup.Client.GetAsync($"{Api}/{broken.Id}/sample-pdf");
        Assert.True(response.StatusCode is HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

        // Hiçbir gömülü yazı tipinde olmayan karakter sessizce düşmez.
        DocumentTemplateDto emoji = await CreateAsync(setup.Client, Request("Emoji", "<p>😀</p>"));
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.GetAsync($"{Api}/{emoji.Id}/sample-pdf")).StatusCode);
    }

    [Fact]
    public async Task Characters_missing_in_Lato_use_the_fallback_font()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Manat") with
        {
            Texts = [new("tr", "<p>Tutar: 10 ₼ <b>20 ₼</b> <i>30 ₼</i></p>", "üst ₼", "alt ₼")],
        });

        HttpResponseMessage response = await setup.Client.GetAsync($"{Api}/{template.Id}/sample-pdf");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        byte[] pdf = await response.Content.ReadAsByteArrayAsync();
        string text = Extract(pdf);
        foreach (string expected in new[] { "Tutar: 10 ₼ 20 ₼ 30 ₼", "üst ₼", "alt ₼" })
        {
            Assert.Contains(Compact(expected), text, StringComparison.Ordinal);
        }

        Assert.Contains("NotoSans", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_labels_follow_the_ui_language_and_sample_labels_follow_the_document_language()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateDto template = await CreateAsync(setup.Client, Request("Dil") with
        {
            Texts = [new("tr", "<p>{{alan.subject}}</p>"), new("en", "<p>{{alan.subject}}</p>")],
        });
        ITextCatalog texts = factory.Services.GetRequiredService<ITextCatalog>();
        string key = MetadataTexts.FieldKey(CrmModule.Entities.Lead, "subject");
        string english = texts.Bundle("en")[key];
        TemplateCatalogDto source = (await setup.Client.GetFromJsonAsync<TemplateCatalogDto>("/api/templates/catalog"))!;
        TemplateEntityDto turkish = source.Entities.Single(e => e.EntityKey == CrmModule.Entities.Lead);
        Assert.NotEqual(turkish.Fields.Single(f => f.Name == "subject").Label, english);

        // Belge dili arayüz dilinden (tr) bağımsızdır.
        Assert.Contains(Compact($"[{english}]"), Extract(await setup.Client.GetByteArrayAsync($"{Api}/{template.Id}/sample-pdf?language=en")), StringComparison.Ordinal);

        foreach (string language in new[] { "tr", "en" })
        {
            Assert.True((await setup.Client.PutAsJsonAsync("/api/account/language", new UpdateLanguageRequest(language))).IsSuccessStatusCode);
            foreach (string url in new[] { $"{Api}/catalog", "/api/templates/catalog" })
            {
                DocumentTemplateCatalogDto catalog = (await setup.Client.GetFromJsonAsync<DocumentTemplateCatalogDto>(url))!;
                TemplateEntityDto lead = catalog.Entities.Single(e => e.EntityKey == CrmModule.Entities.Lead);
                // Türkçede koddaki kaynak metin değişmez.
                bool tr = language == "tr";
                Assert.Equal(tr ? turkish.Fields.Single(f => f.Name == "subject").Label : english, lead.Fields.Single(f => f.Name == "subject").Label);
                Assert.Equal(tr ? "Müşteri adayı" : texts.Bundle(language)[MetadataTexts.EntityKey(CrmModule.Entities.Lead)], lead.DisplayName);
            }
        }
    }

    [Fact]
    public async Task Page_limit_counts_the_real_pages()
    {
        IDocumentRenderer renderer = factory.Services.GetRequiredService<IDocumentRenderer>();
        DocumentRenderModel Model(int rows) => new(
            "x", "<table>" + string.Concat(Enumerable.Repeat("<tr><td>satır<br>iki<br>üç</td></tr>", rows)) + "</table>",
            string.Empty, string.Empty, 20, [1, 2, 3], "{0}/{1}", null);

        // Bozuk logo belgeyi engellemez; uzun tablo sayfalara bölünür.
        byte[] pdf = await renderer.RenderAsync(Model(100), CancellationToken.None);
        int pages = PageObject().Count(Encoding.Latin1.GetString(pdf));
        Assert.InRange(pages, 2, IDocumentRenderer.MaxPages);
        Assert.Contains($"{pages}/{pages}", Extract(pdf), StringComparison.Ordinal);
        await Assert.ThrowsAsync<TemplateValidationException>(() => renderer.RenderAsync(Model(500), CancellationToken.None));
    }

    [Fact]
    public async Task Oversized_body_is_rejected_before_drawing()
    {
        IDocumentRenderer renderer = factory.Services.GetRequiredService<IDocumentRenderer>();

        // Emoji çizime ulaşsaydı "belge oluşturulamadı" dönerdi; ön sınır iletisi çizilmediğini gösterir.
        foreach (string body in new[]
        {
            "<p>😀" + new string('a', DocumentHtml.MaxBodyLength) + "</p>",
            "<p>😀" + string.Concat(Enumerable.Repeat("<br>", DocumentHtml.MaxElements)) + "</p>",
        })
        {
            TemplateValidationException ex = await Assert.ThrowsAsync<TemplateValidationException>(() =>
                renderer.RenderAsync(new("x", body, string.Empty, string.Empty, 20, null, null, null), CancellationToken.None));
            Assert.Equal(TemplateMessages.DocumentTooManyPages(IDocumentRenderer.MaxPages).Text, ex.Message);
        }
    }

    [Fact]
    public async Task Sample_pdf_is_isolated_between_tenants()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        ByteArrayContent logo = new(Png);
        logo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        Assert.True((await a.Client.PutAsync("/api/settings/logo", logo)).IsSuccessStatusCode);
        using (IServiceScope scope = TenantScope(a.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Companies.ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Gizli A Firması"));
        }

        DocumentTemplateDto ofA = await CreateAsync(a.Client, Request("Belge", "<p>{{sirket.ad}}</p>"));
        DocumentTemplateDto ofB = await CreateAsync(b.Client, Request("Belge", "<p>{{sirket.ad}}</p>"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Api}/{ofA.Id}/sample-pdf")).StatusCode);

        byte[] pdf = await b.Client.GetByteArrayAsync($"{Api}/{ofB.Id}/sample-pdf");
        Assert.DoesNotContain(Compact("Gizli A"), Extract(pdf), StringComparison.Ordinal);
        Assert.Contains(Compact(await CompanyNameAsync(b.TenantId)), Extract(pdf), StringComparison.Ordinal);
        Assert.DoesNotContain("/Subtype /Image", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sample_pdf_requires_read_permission_and_visibility()
    {
        Setup setup = await SetUpAsync();
        DocumentTemplateDto organization = await CreateAsync(setup.Client, Request("Ortak"));
        DocumentTemplateDto personal = await CreateAsync(setup.Client, Request("Kişisel") with { Scope = "Personal" });
        HttpClient outsider = await AddMemberAsync(setup.TenantId, []);
        HttpClient reader = await AddMemberAsync(setup.TenantId, [CoreModule.Permissions.ReadTemplates]);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{Api}/{organization.Id}/sample-pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Api}/{organization.Id}/sample-pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"{Api}/{personal.Id}/sample-pdf")).StatusCode);
    }

    private static SaveDocumentTemplateRequest Request(string name, string body = "<p>{{alan.subject}}</p>") =>
        new(name, CrmModule.Entities.Lead, null, "Organization", null, "Draft", [new("tr", body)]);

    private static async Task<DocumentTemplateDto> CreateAsync(HttpClient client, SaveDocumentTemplateRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(Api, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<DocumentTemplateDto>())!;
    }

    private async Task<string> CompanyNameAsync(Guid tenantId)
    {
        using IServiceScope scope = TenantScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Companies
            .OrderByDescending(c => c.IsDefault).ThenBy(c => c.Name).Select(c => c.Name).FirstAsync();
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, await LoginAsync(admin));
    }

    private async Task<HttpClient> AddMemberAsync(Guid tenantId, IReadOnlyCollection<string> permissions)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        if (permissions.Count > 0)
        {
            await factory.CreateRoleAsync(tenantId, permissions, user);
        }

        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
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

    private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    // Test için küçük metin çıkarımı (ek paket yok): sayfa akışlarındaki glif kodları, yazı tipinin ToUnicode eşlemesiyle harfe çevrilir.
    // Harf aralıkları ve satır sonları güvenilmez olduğu için sonuç boşluksuzdur.
    private static string Extract(byte[] pdf)
    {
        string raw = Encoding.Latin1.GetString(pdf);
        Dictionary<string, string> objects = PdfObject().Matches(raw).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Dictionary<string, Dictionary<int, string>> fonts = [];
        foreach (Match reference in FontReference().Matches(raw))
        {
            if (objects.TryGetValue(reference.Groups[2].Value, out string? font) && ToUnicode().Match(font) is { Success: true } map)
            {
                fonts[reference.Groups[1].Value] = CharacterMap(Inflate(objects[map.Groups[1].Value]));
            }
        }

        StringBuilder text = new();
        Dictionary<int, string>? current = null;
        foreach (string body in objects.Values.Where(o => o.Contains("stream", StringComparison.Ordinal)))
        {
            foreach (Match token in TextToken().Matches(Inflate(body)))
            {
                if (token.Groups[1].Success)
                {
                    current = fonts.GetValueOrDefault(token.Groups[1].Value);
                }
                else if (current is not null)
                {
                    string hex = token.Groups[2].Value;
                    for (int i = 0; i + 4 <= hex.Length; i += 4)
                    {
                        text.Append(current.GetValueOrDefault(Convert.ToInt32(hex.Substring(i, 4), 16), "?"));
                    }
                }
            }
        }

        return Compact(text.ToString());
    }

    private static string Inflate(string body)
    {
        int start = body.IndexOf("stream", StringComparison.Ordinal);
        int end = body.LastIndexOf("endstream", StringComparison.Ordinal);
        if (start < 0 || end < 0 || !body.Contains("/FlateDecode", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        start += "stream".Length;
        while (body[start] is '\r' or '\n')
        {
            start++;
        }

        using ZLibStream zlib = new(new MemoryStream(Encoding.Latin1.GetBytes(body[start..end])), CompressionMode.Decompress);
        using MemoryStream output = new();
        zlib.CopyTo(output);
        return Encoding.Latin1.GetString(output.ToArray());
    }

    private static Dictionary<int, string> CharacterMap(string cmap)
    {
        Dictionary<int, string> map = [];
        static string Unicode(string hex) => Encoding.BigEndianUnicode.GetString(Convert.FromHexString(hex));
        foreach (Match section in CharSection().Matches(cmap))
        {
            foreach (Match pair in HexPair().Matches(section.Groups[1].Value))
            {
                map[Convert.ToInt32(pair.Groups[1].Value, 16)] = Unicode(pair.Groups[2].Value);
            }
        }

        foreach (Match section in RangeSection().Matches(cmap))
        {
            foreach (Match range in HexRange().Matches(section.Groups[1].Value))
            {
                int first = Convert.ToInt32(range.Groups[1].Value, 16);
                int target = Convert.ToInt32(range.Groups[3].Value, 16);
                for (int code = first; code <= Convert.ToInt32(range.Groups[2].Value, 16); code++)
                {
                    map[code] = char.ConvertFromUtf32(target + code - first);
                }
            }
        }

        return map;
    }

    [GeneratedRegex(@"/Type\s*/Page(?![A-Za-z])")]
    private static partial Regex PageObject();

    [GeneratedRegex(@"(?<![0-9])(\d+) 0 obj(.*?)endobj", RegexOptions.Singleline)]
    private static partial Regex PdfObject();

    [GeneratedRegex(@"/(F\d+) (\d+) 0 R")]
    private static partial Regex FontReference();

    [GeneratedRegex(@"/ToUnicode (\d+) 0 R")]
    private static partial Regex ToUnicode();

    [GeneratedRegex(@"/(F\d+) [\d.]+ Tf|<([0-9A-Fa-f]+)>")]
    private static partial Regex TextToken();

    [GeneratedRegex(@"beginbfchar(.*?)endbfchar", RegexOptions.Singleline)]
    private static partial Regex CharSection();

    [GeneratedRegex(@"beginbfrange(.*?)endbfrange", RegexOptions.Singleline)]
    private static partial Regex RangeSection();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex HexPair();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex HexRange();
}
