using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Teklif satırı ürün ailesi özellik değerleri (katalog dilimi 5B): tanım ucu, varsayılan/normalleşmiş yazma, doğrulama,
/// ürün değişimi, revizyon/çoğaltma kopyası, silme, anlık kopya, satır kilidi, tenant izolasyonu ve yetki.
/// </summary>
public class QuoteLinePropertyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lines = "/api/crm/quote-lines";

    [Fact]
    public async Task Definitions_return_only_active_visible_properties_and_values_are_defaulted_normalized_and_replaced()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);

        // Gizli ve pasif özellikler tanım ucunda görünmez; seçenekler sıralı gelir.
        QuoteLinePropertyDefinitionDto[] defs = (await admin.GetFromJsonAsync<QuoteLinePropertyDefinitionDto[]>(
            $"/api/crm/quotes/line-property-definitions?productId={f.Product.Id}"))!;
        Assert.Equal(new[] { f.Color.Key, f.Weight.Key, f.Note.Key }.OrderBy(k => k).ToArray(), defs.Select(d => d.Key).OrderBy(k => k).ToArray());
        QuoteLinePropertyDefinitionDto color = defs.Single(d => d.Key == f.Color.Key);
        Assert.True(color.IsRequired);
        Assert.Equal(f.Red.Key, color.DefaultValue);
        Assert.Equal(2, color.Options.Count);

        // properties verilmeden eklenince varsayılanlar yazılır (zorunlu Choice varsayılanı; diğerlerinin varsayılanı yok).
        QuoteLineDto line = await AddLineAsync(admin, quote.Id, f.Product.Id);
        QuoteLinePropertyValueDto[] values = await ValuesAsync(admin, quote.Id);
        QuoteLinePropertyValueDto def = Assert.Single(values);
        Assert.Equal((line.Id, f.Color.Key, "Renk", "Choice", f.Red.Key, "Kirmizi"), (def.QuoteLineId, def.PropertyKey, def.PropertyName, def.DataType, def.Value, def.OptionLabel));

        // properties ile eklenince tam küme saklanır; Choice için OptionLabel dolu, sayı normalleşir.
        QuoteLineDto line2 = await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.50"), (f.Note.Key, "  merhaba ")));
        QuoteLinePropertyValueDto[] second = (await ValuesAsync(admin, quote.Id)).Where(v => v.QuoteLineId == line2.Id).ToArray();
        Assert.Equal(3, second.Length);
        QuoteLinePropertyValueDto blue = second.Single(v => v.PropertyKey == f.Color.Key);
        Assert.Equal((f.Blue.Key, "Mavi"), (blue.Value, blue.OptionLabel));
        QuoteLinePropertyValueDto weight = second.Single(v => v.PropertyKey == f.Weight.Key);
        Assert.Equal(5.5m, decimal.Parse(weight.Value!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain(" ", weight.Value);
        QuoteLinePropertyValueDto note = second.Single(v => v.PropertyKey == f.Note.Key);
        Assert.Equal("merhaba", note.Value);
        Assert.Null(note.OptionLabel);

        // PUT'ta properties yoksa (yalnız miktar) değerler korunur.
        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line2.Id}"))!;
        HttpResponseMessage qty = await admin.PutAsJsonAsync($"{Lines}/{line2.Id}", Save(current) with { Quantity = 3m });
        Assert.True(qty.IsSuccessStatusCode, await qty.Content.ReadAsStringAsync());
        Assert.Equal(3, (await ValuesAsync(admin, quote.Id)).Count(v => v.QuoteLineId == line2.Id));

        // properties tam küme olarak değiştirir: eksik anahtar silinir (Note, Weight boşalır; Color zorunlu).
        current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line2.Id}"))!;
        HttpResponseMessage replace = await admin.PutAsJsonAsync($"{Lines}/{line2.Id}", Save(current) with { Properties = Props((f.Color.Key, f.Red.Key), (f.Note.Key, "yeni")) });
        Assert.True(replace.IsSuccessStatusCode, await replace.Content.ReadAsStringAsync());
        QuoteLinePropertyValueDto[] replaced = (await ValuesAsync(admin, quote.Id)).Where(v => v.QuoteLineId == line2.Id).ToArray();
        Assert.Equal(new[] { f.Color.Key, f.Note.Key }.OrderBy(k => k).ToArray(), replaced.Select(v => v.PropertyKey).OrderBy(k => k).ToArray());
        Assert.Equal("yeni", replaced.Single(v => v.PropertyKey == f.Note.Key).Value);
    }

    [Fact]
    public async Task Invalid_property_values_are_rejected_with_422()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);

        // Zorunlu + varsayılansız özellik boş: ikinci zorunlu özellik (varsayılansız) ekle.
        ProductFamilyPropertyDto code = await PostAsync<ProductFamilyPropertyDto>(admin, "/api/crm/product-family-properties",
            new SaveProductFamilyPropertyRequest(f.Root.Id, "Kod", "Text", IsRequired: true, SortOrder: 9));
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, f.Product.Id)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, f.Product.Id, Props((f.Color.Key, f.Red.Key), (code.Key, "")))), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, f.Product.Id, Props((f.Color.Key, f.Red.Key), (code.Key, "K1")))), HttpStatusCode.Created);

        // Aralık dışı sayı, geçersiz seçenek, bilinmeyen / gizli / pasif anahtar, tekrar eden anahtar.
        (string Key, string? Value)[][] bad =
        [
            [(f.Color.Key, f.Red.Key), (code.Key, "K"), (f.Weight.Key, "500")],
            [(f.Color.Key, f.Red.Key), (code.Key, "K"), (f.Weight.Key, "abc")],
            [(code.Key, "K"), (f.Color.Key, "yok")],
            [(f.Color.Key, f.Red.Key), (code.Key, "K"), ("bilinmeyen", "x")],
            [(f.Color.Key, f.Red.Key), (code.Key, "K"), (f.Hidden.Key, "x")],
            [(f.Color.Key, f.Red.Key), (code.Key, "K"), (f.Inactive.Key, "x")],
            [(f.Color.Key, f.Red.Key), (code.Key, "K"), (code.Key, "K2")],
        ];
        foreach ((string Key, string? Value)[] set in bad)
        {
            await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, f.Product.Id, Props(set))), HttpStatusCode.UnprocessableEntity);
        }

        // Ürünsüz satıra ve ailesiz ürüne dolu properties.
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, null, Props(("x", "y")))), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, f.Plain.Id, Props(("x", "y")))), HttpStatusCode.UnprocessableEntity);
        // Ailesiz ürün properties olmadan eklenebilir ve değer yazmaz.
        QuoteLineDto plain = await AddLineAsync(admin, quote.Id, f.Plain.Id);
        Assert.DoesNotContain(await ValuesAsync(admin, quote.Id), v => v.QuoteLineId == plain.Id);
    }

    [Fact]
    public async Task Changing_the_product_drops_old_values_and_writes_the_new_products_defaults()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto line = await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Note.Key, "x")));
        Assert.Equal(2, (await ValuesAsync(admin, quote.Id)).Length);

        // Ailesiz ürüne geçiş: eski değerler silinir, yenisi yazılmaz.
        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}", Save(current) with { ProductId = f.Plain.Id }), HttpStatusCode.OK);
        Assert.Empty(await ValuesAsync(admin, quote.Id));

        // Aileli ürüne dönüş, properties yok: varsayılanlar yazılır.
        current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}", Save(current) with { ProductId = f.Product.Id }), HttpStatusCode.OK);
        QuoteLinePropertyValueDto only = Assert.Single(await ValuesAsync(admin, quote.Id));
        Assert.Equal((f.Color.Key, f.Red.Key), (only.PropertyKey, only.Value));
    }

    [Fact]
    public async Task Values_are_copied_on_revise_and_duplicate_removed_with_the_line_and_keep_their_snapshot()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto v1 = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto line = await AddLineAsync(admin, v1.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Note.Key, "not")));
        QuoteLineDto extra = await AddLineAsync(admin, v1.Id, f.Product.Id, Props((f.Color.Key, f.Red.Key)));

        // Tanım silinse / yeniden adlandırılsa da kayıtlı satır değeri anlık kopya olarak aynı kalır.
        Assert.True((await admin.DeleteAsync($"/api/crm/product-family-properties/{f.Note.Id}?version={f.Note.Version}")).IsSuccessStatusCode);
        ProductFamilyPropertyOptionDto blueNow = (await admin.GetFromJsonAsync<ProductFamilyPropertyOptionDto>($"/api/crm/product-family-property-options/{f.Blue.Id}"))!;
        HttpResponseMessage rename = await admin.PutAsJsonAsync($"/api/crm/product-family-property-options/{f.Blue.Id}",
            new SaveProductFamilyPropertyOptionRequest(f.Color.Id, "Lacivert", blueNow.SortOrder, true, blueNow.Version));
        Assert.True(rename.IsSuccessStatusCode, await rename.Content.ReadAsStringAsync());
        QuoteLinePropertyValueDto[] kept = (await ValuesAsync(admin, v1.Id)).Where(v => v.QuoteLineId == line.Id).ToArray();
        Assert.Equal(2, kept.Length);
        Assert.Equal("Mavi", kept.Single(v => v.PropertyKey == f.Color.Key).OptionLabel);
        Assert.Equal("Not", kept.Single(v => v.PropertyKey == f.Note.Key).PropertyName);

        // Revizyon ve çoğaltma değerleri yeni satır kimlikleriyle kopyalar.
        QuoteDto presented = await PresentAsync(admin, v1.Id);
        QuoteDto v2 = await PostAsync<QuoteDto>(admin, $"/api/crm/quotes/{v1.Id}/revise", new ReviseQuoteRequest("Değişiklik"), HttpStatusCode.Created);
        QuoteLinePropertyValueDto[] revised = await ValuesAsync(admin, v2.Id);
        Assert.Equal(3, revised.Length);
        Assert.All(revised, v => Assert.DoesNotContain(v.QuoteLineId, new[] { line.Id, extra.Id }));
        Assert.Equal("Mavi", revised.Single(v => v.PropertyKey == f.Color.Key && v.Value == f.Blue.Key).OptionLabel);

        HttpResponseMessage copy = await admin.PostAsync($"/api/crm/quotes/{v1.Id}/duplicate", null);
        Assert.Equal(HttpStatusCode.Created, copy.StatusCode);
        QuoteDto dup = (await copy.Content.ReadFromJsonAsync<QuoteDto>())!;
        Assert.Equal(3, (await ValuesAsync(admin, dup.Id)).Length);
        Assert.Equal(3, (await ValuesAsync(admin, v1.Id)).Length);

        // Satır silinince değerleri de gider (taslak revizyonda).
        List<QuoteLineDto> v2Lines = await LinesAsync(admin, v2.Id);
        QuoteLineDto toDelete = v2Lines.Single(l => (l.Name ?? string.Empty) == (extra.Name ?? string.Empty) && l.StableKey == extra.StableKey);
        Assert.True((await admin.DeleteAsync($"{Lines}/{toDelete.Id}?version={toDelete.Version}")).IsSuccessStatusCode);
        Assert.DoesNotContain(await ValuesAsync(admin, v2.Id), v => v.QuoteLineId == toDelete.Id);
        Assert.Equal(2, (await ValuesAsync(admin, v2.Id)).Length);

        // Teklif silinebilir (değerler FK cascade ile gider).
        HttpResponseMessage del = await admin.DeleteAsync($"/api/crm/quotes/{dup.Id}?version={(await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{dup.Id}"))!.Version}");
        Assert.True(del.IsSuccessStatusCode, $"{del.StatusCode}: {await del.Content.ReadAsStringAsync()}");
        Assert.NotNull(presented);
    }

    [Fact]
    public async Task Line_properties_cannot_change_on_a_presented_quote()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto line = await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Red.Key)));
        await PresentAsync(admin, quote.Id);

        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}", Save(current) with { Properties = Props((f.Color.Key, f.Blue.Key)) }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(admin.PostAsJsonAsync(Lines, Line(quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key)))), HttpStatusCode.UnprocessableEntity);
        QuoteLinePropertyValueDto value = Assert.Single(await ValuesAsync(admin, quote.Id));
        Assert.Equal(f.Red.Key, value.Value);
    }

    [Fact]
    public async Task Property_changes_appear_in_the_line_audit_history()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto line = await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.5")));
        const string initial = "Ağırlık: 5.5; Renk: Mavi";
        const string changed = "Renk: Kirmizi";
        Assert.Equal(initial, line.PropertySummary);

        List<AuditFieldChangeDto> history = await SummaryChangesAsync(admin, line.Id);
        AuditFieldChangeDto created = Assert.Single(history);
        Assert.Equal((null, initial, "Özellikler"), (created.Old, created.New, created.Label));

        // properties gönderilmeyen ya da aynı küme gönderilen güncelleme özet farkı üretmez.
        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        Assert.Equal(initial, current.PropertySummary);
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}", Save(current) with { Quantity = 2m }), HttpStatusCode.OK);
        current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}",
            Save(current) with { Properties = Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.50")) }), HttpStatusCode.OK);
        Assert.Single(await SummaryChangesAsync(admin, line.Id));

        // Geçersiz değer denetim kaydı yazmaz.
        int before = (await HistoryAsync(admin, line.Id)).TotalCount;
        current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}", Save(current) with { Properties = Props((f.Color.Key, "yok")) }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(before, (await HistoryAsync(admin, line.Id)).TotalCount);

        // Yalnız properties değişince eski ve yeni özet görünür.
        await AssertStatusAsync(admin.PutAsJsonAsync($"{Lines}/{line.Id}", Save(current) with { Properties = Props((f.Color.Key, f.Red.Key)) }), HttpStatusCode.OK);
        AuditFieldChangeDto updated = (await SummaryChangesAsync(admin, line.Id))[0];
        Assert.Equal((initial, changed), (updated.Old, updated.New));

        // Başka tenant ve izinsiz kullanıcı satırın geçmişini göremez.
        S other = await SetUpAsync();
        using HttpClient otherAdmin = await LoginAsync(other.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"{Lines}/{line.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/records/crm.quote-line/{line.Id}/history")).StatusCode);
        ModulixUser outsider = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [ContactsRead], Scope.All, outsider);
        using HttpClient outsiderClient = await LoginAsync(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/records/crm.quote-line/{line.Id}/history")).StatusCode);
    }

    [Fact]
    public async Task Client_sent_property_summary_cannot_change_the_stored_summary()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto line = await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.5")));
        const string initial = "Ağırlık: 5.5; Renk: Mavi";

        // Salt okunur özet gövdede gönderilirse ya yok sayılır ya da reddedilir; her iki durumda saklı özet değişmez.
        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        JsonObject body = JsonSerializer.SerializeToNode(Save(current) with { Quantity = 2m }, JsonSerializerOptions.Web)!.AsObject();
        body["propertySummary"] = "Sahte: özet";
        HttpResponseMessage put = await admin.PutAsJsonAsync($"{Lines}/{line.Id}", body);
        Assert.True(put.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
            $"{put.StatusCode}: {await put.Content.ReadAsStringAsync()}");

        QuoteLineDto after = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        Assert.Equal(initial, after.PropertySummary);
        Assert.DoesNotContain("Sahte", after.PropertySummary ?? string.Empty);
        Assert.DoesNotContain(await SummaryChangesAsync(admin, line.Id), c => c.New is not null && c.New.Contains("Sahte"));
    }

    [Fact]
    public async Task Deleting_a_line_with_property_values_keeps_the_old_summary_in_its_audit_entry()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        QuoteLineDto line = await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.5")));
        const string initial = "Ağırlık: 5.5; Renk: Mavi";

        QuoteLineDto current = (await admin.GetFromJsonAsync<QuoteLineDto>($"{Lines}/{line.Id}"))!;
        HttpResponseMessage del = await admin.DeleteAsync($"{Lines}/{line.Id}?version={current.Version}");
        Assert.True(del.IsSuccessStatusCode, $"{del.StatusCode}: {await del.Content.ReadAsStringAsync()}");

        // Silinmiş satırın geçmiş uçu 404 döner; denetim kaydı veritabanında okunur (Changes: alan -> {old, new}).
        using var scope = factory.OpenScope(s.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string changes = await db.AuditLog.AsNoTracking()
            .Where(a => a.RecordId == line.Id && a.Action == Modulix.Core.Records.AuditAction.Deleted)
            .Select(a => a.Changes).SingleAsync();
        JsonObject summary = (JsonNode.Parse(changes)!["propertySummary"] as JsonObject)!;
        Assert.Equal(initial, summary["old"]!.GetValue<string>());
        Assert.Null(summary["new"]);
    }

    private static async Task<AuditPageResponse> HistoryAsync(HttpClient client, Guid lineId) =>
        (await client.GetFromJsonAsync<AuditPageResponse>($"/api/records/crm.quote-line/{lineId}/history"))!;

    // Özet alanının değişiklikleri, en yeni önce.
    private static async Task<List<AuditFieldChangeDto>> SummaryChangesAsync(HttpClient client, Guid lineId) =>
        (await HistoryAsync(client, lineId)).Items.SelectMany(i => i.Changes).Where(c => c.Field == "propertySummary").ToList();

    [Fact]
    public async Task Line_properties_never_cross_tenants()
    {
        S a = await SetUpAsync();
        S b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        F fa = await NewFamilyAsync(adminA, a);
        QuoteDto quoteA = await NewQuoteAsync(adminA, a.CompanyId);
        await AddLineAsync(adminA, quoteA.Id, fa.Product.Id);
        QuoteDto quoteB = await NewQuoteAsync(adminB, b.CompanyId);

        Assert.Equal(HttpStatusCode.OK, (await adminA.GetAsync($"/api/crm/quotes/{quoteA.Id}/line-properties")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/crm/quotes/{quoteA.Id}/line-properties")).StatusCode);

        // A'nın ürün kimliğiyle tanım ucu B için boş dizi.
        QuoteLinePropertyDefinitionDto[] defs = (await adminB.GetFromJsonAsync<QuoteLinePropertyDefinitionDto[]>(
            $"/api/crm/quotes/line-property-definitions?productId={fa.Product.Id}"))!;
        Assert.Empty(defs);

        // B, A'nın ürününe ve özellik anahtarına dayanarak değer yazamaz; kendi teklifinde de A'nın satırı oluşmaz.
        await AssertStatusAsync(adminB.PostAsJsonAsync(Lines, Line(quoteB.Id, fa.Product.Id, Props((fa.Color.Key, fa.Red.Key)))), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(adminB.PostAsJsonAsync(Lines, Line(quoteA.Id, fa.Product.Id, Props((fa.Color.Key, fa.Red.Key)))), HttpStatusCode.UnprocessableEntity);
        Assert.Empty(await ValuesAsync(adminB, quoteB.Id));
        Assert.Single(await ValuesAsync(adminA, quoteA.Id));
    }

    [Fact]
    public async Task Line_properties_need_the_quote_permissions_and_scope()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        await AddLineAsync(admin, quote.Id, f.Product.Id);

        Core.Platform.Tenant tenant = s.Tenant;
        ModulixUser reader = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [QuotesRead], Scope.All, reader);
        ModulixUser outsider = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [ContactsRead], Scope.All, outsider);
        ModulixUser own = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [QuotesRead], Scope.Own, own);
        using HttpClient readerClient = await LoginAsync(reader);
        using HttpClient outsiderClient = await LoginAsync(outsider);
        using HttpClient ownClient = await LoginAsync(own);

        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"/api/crm/quotes/{quote.Id}/line-properties")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readerClient.GetAsync($"/api/crm/quotes/line-property-definitions?productId={f.Product.Id}")).StatusCode);
        await AssertStatusAsync(readerClient.PostAsJsonAsync(Lines, Line(quote.Id, f.Product.Id, Props((f.Color.Key, f.Red.Key)))), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/crm/quotes/{quote.Id}/line-properties")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/crm/quotes/line-property-definitions?productId={f.Product.Id}")).StatusCode);

        // Kapsam dışı (başkasının teklifi, Own kapsamlı kullanıcı) 404.
        Assert.Equal(HttpStatusCode.NotFound, (await ownClient.GetAsync($"/api/crm/quotes/{quote.Id}/line-properties")).StatusCode);
    }

    [Fact]
    public async Task Presented_document_and_public_view_carry_filled_line_properties_with_option_labels()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto quote = await NewQuoteAsync(admin, s.CompanyId);
        await AddLineAsync(admin, quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.5")));
        await AddLineAsync(admin, quote.Id, f.Plain.Id);
        await PresentAsync(admin, quote.Id);

        QuoteDocumentDto document = Assert.Single((await admin.GetFromJsonAsync<List<QuoteDocumentDto>>($"/api/crm/quotes/{quote.Id}/documents"))!);
        Assert.Equal(4, document.TemplateVersion);
        byte[] pdf = await admin.GetByteArrayAsync($"/api/crm/quotes/{quote.Id}/documents/{document.Id}/file");
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));

        HttpResponseMessage link = await admin.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/share-links", new CreateQuoteShareLinkRequest());
        Assert.True(link.StatusCode == HttpStatusCode.Created, await link.Content.ReadAsStringAsync());
        string token = (await link.Content.ReadFromJsonAsync<QuoteShareLinkCreatedDto>())!.Token;
        using HttpClient anonymous = factory.CreateClient();
        HttpResponseMessage viewResponse = await anonymous.PostAsJsonAsync($"/api/public/quotes/{s.Tenant.Slug}/view", new PublicQuoteTokenRequest(token));
        Assert.True(viewResponse.StatusCode == HttpStatusCode.OK, await viewResponse.Content.ReadAsStringAsync());
        PublicQuoteView view = (await viewResponse.Content.ReadFromJsonAsync<PublicQuoteView>())!;

        PublicQuoteLine withProps = view.Content!.Lines.Single(l => l.Properties is { Count: > 0 });
        Assert.Equal(2, withProps.Properties!.Count);
        LinePropertyCopyDto color = withProps.Properties.Single(p => p.Key == f.Color.Key);
        Assert.Equal((f.Blue.Key, "Mavi", "Choice"), (color.Value, color.OptionLabel, color.DataType));
        Assert.DoesNotContain(withProps.Properties, p => p.Key == f.Note.Key || string.IsNullOrWhiteSpace(p.Value));
        Assert.Null(view.Content.Lines.Single(l => !ReferenceEquals(l, withProps)).Properties);
    }

    [Fact]
    public async Task Accepted_quote_becomes_orders_with_a_property_snapshot_on_every_partial_line_and_in_the_handover()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto accepted = await AcceptedQuoteAsync(admin, s, f);

        AcceptedQuoteDto handover = (await admin.GetFromJsonAsync<AcceptedQuoteDto>($"/api/crm/quotes/{accepted.Id}/handover"))!;
        AcceptedQuoteLineDto handoverLine = handover.Lines.Single(l => l.Name == "Cihaz");
        Assert.Equal(2, handoverLine.Properties!.Count);
        Assert.Equal("Mavi", handoverLine.Properties!.Single(p => p.Key == f.Color.Key).OptionLabel);
        Assert.Null(handover.Lines.Single(l => l.Name == "Düz").Properties);

        OrderSourceDto preview = (await admin.GetFromJsonAsync<OrderSourceDto>($"/api/orders/from-quote/{accepted.Id}"))!;
        Guid device = preview.Lines.Single(l => l.Name == "Cihaz").StableKey;
        Guid plain = preview.Lines.Single(l => l.Name == "Düz").StableKey;

        OrderDto first = await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest("Partial", [new(device, 1m)]));
        OrderDto second = await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest("Partial", [new(device, 3m), new(plain, 1m)]));

        OrderLineDto firstLine = (await OrderLinesAsync(admin, first.Id)).Single();
        OrderLineDto secondDevice = (await OrderLinesAsync(admin, second.Id)).Single(l => l.Name == "Cihaz");
        OrderLineDto secondPlain = (await OrderLinesAsync(admin, second.Id)).Single(l => l.Name == "Düz");
        Assert.False(string.IsNullOrWhiteSpace(firstLine.PropertiesJson));
        Assert.Equal(firstLine.PropertiesJson, secondDevice.PropertiesJson);
        Assert.Null(secondPlain.PropertiesJson);

        IReadOnlyList<LinePropertyCopyDto> copies = LinePropertySnapshot.Parse(firstLine.PropertiesJson);
        Assert.Equal(new[] { f.Color.Key, f.Weight.Key }.OrderBy(k => k, StringComparer.Ordinal).ToArray(), copies.Select(c => c.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        LinePropertyCopyDto blue = copies.Single(c => c.Key == f.Color.Key);
        Assert.Equal((f.Blue.Key, "Mavi", "Renk"), (blue.Value, blue.OptionLabel, blue.Name));
        Assert.Equal("5.5", copies.Single(c => c.Key == f.Weight.Key).Value);
    }

    [Fact]
    public async Task Accepted_quote_becomes_a_contract_with_a_property_snapshot_on_the_line()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto accepted = await AcceptedQuoteAsync(admin, s, f);

        ContractDto contract = await CreateContractAsync(admin, accepted.Id);
        List<ContractLineDto> lines = await ContractLinesAsync(admin, contract.Id);
        ContractLineDto device = lines.Single(l => l.Name == "Cihaz");
        IReadOnlyList<LinePropertyCopyDto> copies = LinePropertySnapshot.Parse(device.PropertiesJson);
        Assert.Equal(2, copies.Count);
        Assert.Equal("Mavi", copies.Single(c => c.Key == f.Color.Key).OptionLabel);
        Assert.Null(lines.Single(l => l.Name == "Düz").PropertiesJson);
    }

    [Fact]
    public async Task Order_and_contract_line_snapshots_cannot_be_changed_through_updates()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto accepted = await AcceptedQuoteAsync(admin, s, f);
        const string forged = "[{\"key\":\"sahte\",\"name\":\"Sahte\",\"dataType\":\"Text\",\"value\":\"x\",\"optionLabel\":null}]";

        OrderDto order = await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        OrderLineDto orderLine = (await OrderLinesAsync(admin, order.Id)).Single(l => l.Name == "Cihaz");
        string? orderBefore = orderLine.PropertiesJson;
        HttpResponseMessage orderPut = await admin.PutAsJsonAsync($"/api/orders/order-lines/{orderLine.Id}",
            new { version = orderLine.Version, description = "Not", propertiesJson = forged });
        Assert.True((int)orderPut.StatusCode < 500, await orderPut.Content.ReadAsStringAsync());
        OrderLineDto orderAfter = (await OrderLinesAsync(admin, order.Id)).Single(l => l.Name == "Cihaz");
        Assert.Equal(orderBefore, orderAfter.PropertiesJson);
        Assert.DoesNotContain("sahte", orderAfter.PropertiesJson);
        Assert.Null((await OrderLinesAsync(admin, order.Id)).Single(l => l.Name == "Düz").PropertiesJson);

        ContractDto contract = await CreateContractAsync(admin, accepted.Id);
        ContractLineDto contractLine = (await ContractLinesAsync(admin, contract.Id)).Single(l => l.Name == "Cihaz");
        HttpResponseMessage contractPut = await admin.PutAsJsonAsync($"/api/contracts/contract-lines/{contractLine.Id}",
            new
            {
                contractId = contract.Id, name = contractLine.Name, kind = contractLine.Kind, quantity = contractLine.Quantity, unitPrice = contractLine.UnitPrice,
                taxRatePercent = contractLine.TaxRatePercent, version = contractLine.Version, propertiesJson = forged,
            });
        Assert.True((int)contractPut.StatusCode < 500, await contractPut.Content.ReadAsStringAsync());
        ContractLineDto contractAfter = (await ContractLinesAsync(admin, contract.Id)).Single(l => l.Name == "Cihaz");
        Assert.Equal(contractLine.PropertiesJson, contractAfter.PropertiesJson);
        Assert.DoesNotContain("sahte", contractAfter.PropertiesJson);
        Assert.Null((await ContractLinesAsync(admin, contract.Id)).Single(l => l.Name == "Düz").PropertiesJson);

        // Elle eklenen sözleşme kaleminde de sistem alanı istemciden yazılamaz.
        HttpResponseMessage manual = await admin.PostAsJsonAsync("/api/contracts/contract-lines",
            new { contractId = contract.Id, name = "Elle kalem", kind = "Service", quantity = 1m, unitPrice = 10m, taxRatePercent = 20m, propertiesJson = forged });
        Assert.True((int)manual.StatusCode < 500, await manual.Content.ReadAsStringAsync());
        Assert.All(await ContractLinesAsync(admin, contract.Id), l => Assert.DoesNotContain("sahte", l.PropertiesJson ?? string.Empty));
    }

    [Fact]
    public async Task Order_contract_and_handover_snapshots_never_cross_tenants()
    {
        S a = await SetUpAsync();
        S b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        F f = await NewFamilyAsync(adminA, a);
        QuoteDto accepted = await AcceptedQuoteAsync(adminA, a, f);
        OrderDto order = await PostAsync<OrderDto>(adminA, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        ContractDto contract = await CreateContractAsync(adminA, accepted.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/crm/quotes/{accepted.Id}/handover")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/orders/orders/{order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/contracts/contracts/{contract.Id}")).StatusCode);

        string orderLines = await adminB.GetStringAsync($"/api/orders/order-lines?orderId={order.Id}");
        string orderList = await adminB.GetStringAsync("/api/orders/order-lines");
        string contractLines = await adminB.GetStringAsync($"/api/contracts/contract-lines?contractId={contract.Id}");
        string contractList = await adminB.GetStringAsync("/api/contracts/contract-lines");
        foreach (string body in new[] { orderLines, orderList, contractLines, contractList })
        {
            Assert.DoesNotContain(f.Blue.Key, body);
            Assert.DoesNotContain("Mavi", body);
            Assert.DoesNotContain("Cihaz", body);
        }
    }

    [Fact]
    public async Task Snapshot_lines_need_read_permissions_of_their_own_module()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto accepted = await AcceptedQuoteAsync(admin, s, f);
        OrderDto order = await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        ContractDto contract = await CreateContractAsync(admin, accepted.Id);

        // Yalnız CRM kişi izni olan kullanıcı sipariş, sözleşme ve teklif devrini okuyamaz.
        ModulixUser outsider = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [ContactsRead], Scope.All, outsider);
        using HttpClient outsiderClient = await LoginAsync(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/orders/order-lines?orderId={order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/contracts/contract-lines?contractId={contract.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.GetAsync($"/api/crm/quotes/{accepted.Id}/handover")).StatusCode);

        // Yalnız teklif okuyan devri görür ama sipariş ve sözleşme satırını görmez.
        ModulixUser quoteReader = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [QuotesRead], Scope.All, quoteReader);
        using HttpClient quoteReaderClient = await LoginAsync(quoteReader);
        Assert.Equal(HttpStatusCode.OK, (await quoteReaderClient.GetAsync($"/api/crm/quotes/{accepted.Id}/handover")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await quoteReaderClient.GetAsync($"/api/orders/order-lines?orderId={order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await quoteReaderClient.GetAsync($"/api/contracts/contract-lines?contractId={contract.Id}")).StatusCode);
    }

    [Fact]
    public async Task Order_contract_and_public_snapshots_stay_unchanged_when_the_catalog_changes_later()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto accepted = await AcceptedQuoteAsync(admin, s, f);
        OrderDto order = await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        ContractDto contract = await CreateContractAsync(admin, accepted.Id);
        string? orderBefore = (await OrderLinesAsync(admin, order.Id)).Single(l => l.Name == "Cihaz").PropertiesJson;
        string? contractBefore = (await ContractLinesAsync(admin, contract.Id)).Single(l => l.Name == "Cihaz").PropertiesJson;
        Assert.Contains("Mavi", orderBefore);

        // Katalogda seçenek etiketi değişir, özellik adı değişir ve özellik silinir.
        ProductFamilyPropertyOptionDto blueNow = (await admin.GetFromJsonAsync<ProductFamilyPropertyOptionDto>($"/api/crm/product-family-property-options/{f.Blue.Id}"))!;
        HttpResponseMessage rename = await admin.PutAsJsonAsync($"/api/crm/product-family-property-options/{f.Blue.Id}",
            new SaveProductFamilyPropertyOptionRequest(f.Color.Id, "Lacivert", blueNow.SortOrder, true, blueNow.Version));
        Assert.True(rename.IsSuccessStatusCode, await rename.Content.ReadAsStringAsync());
        ProductFamilyPropertyDto weightNow = (await admin.GetFromJsonAsync<ProductFamilyPropertyDto>($"/api/crm/product-family-properties/{f.Weight.Id}"))!;
        Assert.True((await admin.DeleteAsync($"/api/crm/product-family-properties/{f.Weight.Id}?version={weightNow.Version}")).IsSuccessStatusCode);

        Assert.Equal(orderBefore, (await OrderLinesAsync(admin, order.Id)).Single(l => l.Name == "Cihaz").PropertiesJson);
        Assert.Equal(contractBefore, (await ContractLinesAsync(admin, contract.Id)).Single(l => l.Name == "Cihaz").PropertiesJson);
        AcceptedQuoteDto handover = (await admin.GetFromJsonAsync<AcceptedQuoteDto>($"/api/crm/quotes/{accepted.Id}/handover"))!;
        Assert.Equal(2, handover.Lines.Single(l => l.Name == "Cihaz").Properties!.Count);
        Assert.Equal("Mavi", handover.Lines.Single(l => l.Name == "Cihaz").Properties!.Single(p => p.Key == f.Color.Key).OptionLabel);
        Assert.DoesNotContain("Lacivert", orderBefore + contractBefore);
    }

    [Fact]
    public async Task Tenant_export_carries_the_snapshot_columns_of_order_and_contract_lines()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        F f = await NewFamilyAsync(admin, s);
        QuoteDto accepted = await AcceptedQuoteAsync(admin, s, f);
        await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        await CreateContractAsync(admin, accepted.Id);
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>().ExportAsync(s.Tenant.Id, directory, CancellationToken.None);
            string[] withColumn = Directory.GetFiles(directory, "*.json")
                .Where(file => File.ReadAllText(file).Contains("\"PropertiesJson\"", StringComparison.Ordinal) && File.ReadAllText(file).Contains("Mavi", StringComparison.Ordinal))
                .Select(Path.GetFileName).OfType<string>().ToArray();
            Assert.Contains(withColumn, n => n.StartsWith("orders.", StringComparison.Ordinal));
            Assert.Contains(withColumn, n => n.StartsWith("contracts.", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // ---- yardımcılar

    private sealed record S(Core.Platform.Tenant Tenant, ModulixUser Admin, Guid CompanyId);

    private sealed record F(
        ProductCategoryDto Root, ProductCategoryDto Child, ProductDto Product, ProductDto Plain,
        ProductFamilyPropertyDto Color, ProductFamilyPropertyDto Weight, ProductFamilyPropertyDto Note,
        ProductFamilyPropertyDto Hidden, ProductFamilyPropertyDto Inactive,
        ProductFamilyPropertyOptionDto Red, ProductFamilyPropertyOptionDto Blue);

    // Kök: zorunlu Choice "Renk" (Kirmizi/Mavi, varsayılan Kirmizi), gizli ve pasif Text; alt: Decimal "Ağırlık" (1-100) ve Text "Not".
    private static async Task<F> NewFamilyAsync(HttpClient client, S s)
    {
        ProductCategoryDto root = await PostAsync<ProductCategoryDto>(client, "/api/crm/product-categories", new SaveProductCategoryRequest("Kök"));
        ProductCategoryDto child = await PostAsync<ProductCategoryDto>(client, "/api/crm/product-categories", new SaveProductCategoryRequest("Alt", root.Id));
        ProductFamilyPropertyDto color = await PostAsync<ProductFamilyPropertyDto>(client, "/api/crm/product-family-properties",
            new SaveProductFamilyPropertyRequest(root.Id, "Renk", "Choice", IsRequired: true, SortOrder: 1));
        ProductFamilyPropertyOptionDto red = await PostAsync<ProductFamilyPropertyOptionDto>(client, "/api/crm/product-family-property-options",
            new SaveProductFamilyPropertyOptionRequest(color.Id, "Kirmizi", 1));
        ProductFamilyPropertyOptionDto blue = await PostAsync<ProductFamilyPropertyOptionDto>(client, "/api/crm/product-family-property-options",
            new SaveProductFamilyPropertyOptionRequest(color.Id, "Mavi", 2));
        HttpResponseMessage put = await client.PutAsJsonAsync($"/api/crm/product-family-properties/{color.Id}",
            new SaveProductFamilyPropertyRequest(root.Id, "Renk", "Choice", DefaultValue: red.Key, IsRequired: true, SortOrder: 1, Version: color.Version));
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        color = (await put.Content.ReadFromJsonAsync<ProductFamilyPropertyDto>())!;

        ProductFamilyPropertyDto hidden = await PostAsync<ProductFamilyPropertyDto>(client, "/api/crm/product-family-properties",
            new SaveProductFamilyPropertyRequest(root.Id, "Gizli", "Text", IsHidden: true, SortOrder: 5));
        ProductFamilyPropertyDto inactive = await PostAsync<ProductFamilyPropertyDto>(client, "/api/crm/product-family-properties",
            new SaveProductFamilyPropertyRequest(root.Id, "Pasif", "Text", IsActive: false, SortOrder: 6));
        ProductFamilyPropertyDto weight = await PostAsync<ProductFamilyPropertyDto>(client, "/api/crm/product-family-properties",
            new SaveProductFamilyPropertyRequest(child.Id, "Ağırlık", "Decimal", MinValue: 1m, MaxValue: 100m, SortOrder: 2));
        ProductFamilyPropertyDto note = await PostAsync<ProductFamilyPropertyDto>(client, "/api/crm/product-family-properties",
            new SaveProductFamilyPropertyRequest(child.Id, "Not", "Text", MaxLength: 50, SortOrder: 3));

        MeasureUnitDto unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest("ADT", "Adet", "count"));
        ProductDto product = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("QLP-1", "Aileli ürün", unit.Id, Status: "Active", CategoryId: child.Id));
        ProductDto plain = await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest("QLP-2", "Ailesiz ürün", unit.Id, Status: "Active"));
        return new F(root, child, product, plain, color, weight, note, hidden, inactive, red, blue);
    }

    // Kabul edilmiş teklif: "Cihaz" (4 adet, Mavi + 5.5; Not boş) ve özelliksiz "Düz" satırı.
    private static async Task<QuoteDto> AcceptedQuoteAsync(HttpClient client, S s, F f)
    {
        QuoteDto quote = await NewQuoteAsync(client, s.CompanyId);
        await PostAsync<QuoteLineDto>(client, Lines, Line(quote.Id, f.Product.Id, Props((f.Color.Key, f.Blue.Key), (f.Weight.Key, "5.5"), (f.Note.Key, ""))) with { Name = "Cihaz", Quantity = 4m });
        await PostAsync<QuoteLineDto>(client, Lines, Line(quote.Id, f.Plain.Id) with { Name = "Düz" });
        await PresentAsync(client, quote.Id);
        QuoteDto presented = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{quote.Id}/record-accepted", new QuoteTransitionRequest(presented.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task<ContractDto> CreateContractAsync(HttpClient client, Guid quoteId) =>
        await PostAsync<ContractDto>(client, $"/api/contracts/from-quote/{quoteId}",
            new CreateContractFromQuoteRequest(StartDate: new DateOnly(2026, 11, 1), TermMonths: 12, RenewalMode: "Manual", RenewalPeriodMonths: 12, NoticePeriodDays: 60));

    private static async Task<List<OrderLineDto>> OrderLinesAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<PagedResult<OrderLineDto>>($"/api/orders/order-lines?orderId={orderId}"))!.Items.ToList();

    private static async Task<List<ContractLineDto>> ContractLinesAsync(HttpClient client, Guid contractId) =>
        (await client.GetFromJsonAsync<PagedResult<ContractLineDto>>($"/api/contracts/contract-lines?contractId={contractId}"))!.Items.ToList();

    private static IReadOnlyList<QuoteLinePropertyInputDto> Props(params (string Key, string? Value)[] items) =>
        items.Select(i => new QuoteLinePropertyInputDto(i.Key, i.Value)).ToList();

    private static SaveQuoteLineRequest Line(Guid quoteId, Guid? productId, IReadOnlyList<QuoteLinePropertyInputDto>? properties = null) =>
        new(quoteId, "Kalem", productId is null ? "Free" : "Product", productId, 1m, 100m, null, TaxRatePercent: 0m, Properties: properties);

    private static async Task<QuoteLineDto> AddLineAsync(HttpClient client, Guid quoteId, Guid productId, IReadOnlyList<QuoteLinePropertyInputDto>? properties = null) =>
        await PostAsync<QuoteLineDto>(client, Lines, Line(quoteId, productId, properties));

    private static SaveQuoteLineRequest Save(QuoteLineDto l) => new(
        l.QuoteId, l.Name, l.Kind, l.ProductId, l.Quantity, l.UnitPrice, l.UnitId, l.DiscountKind, l.DiscountValue, l.TaxRatePercent, l.TaxCode,
        l.Role, l.IsSelected, l.ParentStableKey, l.RecurringPeriod, l.Description, l.GroupName, l.Position, l.UnitCost, l.Version);

    private static async Task<QuoteLinePropertyValueDto[]> ValuesAsync(HttpClient client, Guid quoteId)
    {
        HttpResponseMessage response = await client.GetAsync($"/api/crm/quotes/{quoteId}/line-properties");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<QuoteLinePropertyValueDto[]>())!;
    }

    private static async Task<List<QuoteLineDto>> LinesAsync(HttpClient client, Guid quoteId) =>
        (await client.GetFromJsonAsync<CrmPage<QuoteLineDto>>($"{Lines}?quoteId={quoteId}"))!.Items.ToList();

    private static async Task<QuoteDto> NewQuoteAsync(HttpClient client, Guid companyId) =>
        await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));

    private static async Task<QuoteDto> PresentAsync(HttpClient client, Guid id)
    {
        QuoteDto quote = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/present", new QuoteTransitionRequest(quote.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task AssertStatusAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        HttpResponseMessage response = await request;
        Assert.True(response.StatusCode == expected, $"{expected} beklenirken {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<S> SetUpAsync()
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "contracts", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using HttpClient client = await LoginAsync(admin);
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return new S(tenant, admin, company.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
