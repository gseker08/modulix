using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Firma kurulumu (yönetim ekranlarından yapılan her şey): firma profili ve logosu, şubeler, ekipler, roller (şablonlardan),
/// döviz kurları, resmi tatiller, numara serileri, firma ilişki rolleri, faaliyet seçimi ve sektöre göre özelleştirme
/// (alt profiller, özel alan, form düzeni). Modül bölümlerinden önce çalışır: kur, tatil ve ekipler onlara lazımdır.
/// </summary>
public sealed partial class OrganizationDemoPart : IDemoSeedPart
{
    public string Name => "Firma kurulumu (profil, şube, ekip, rol, kur, tatil, özelleştirme)";

    public string? ModuleKey => null;

    public int Order => 12;

    public bool AppliesTo(DemoSeedContext context) => true;

    public async Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        await HasTeamsAsync(context, cancellationToken) && !await HasPendingStartersAsync(context, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        Setup setup = Setup.For(context.Tenant.Slug);
        if (await HasTeamsAsync(context, cancellationToken))
        {
            // Kurulum daha önce yazılmış; yalnızca sonradan açılan modüllerle kullanılabilir hale gelen sektör alt profilleri eklenir.
            await SeedSectorAsync(context, setup, cancellationToken);
            return;
        }

        await SeedProfileAsync(context, setup, cancellationToken);
        await SeedBranchesAsync(context, setup, cancellationToken);
        await SeedRolesAsync(context, setup, cancellationToken);
        await SeedExchangeRatesAsync(context, cancellationToken);
        await SeedHolidaysAsync(context, cancellationToken);
        await SeedNumberSeriesAsync(context, cancellationToken);
        await SeedRelationshipsAsync(context, cancellationToken);
        await SeedSectorAsync(context, setup, cancellationToken);
        await SeedCustomizationAsync(context, setup, cancellationToken);

        // Ekipler en sonda: bölümün "dolu" işareti (yarıda kalan çalıştırma yeniden denenebilsin).
        await SeedTeamsAsync(context, setup, cancellationToken);
    }

    private static async Task SeedProfileAsync(DemoSeedContext context, Setup setup, CancellationToken ct)
    {
        Dictionary<string, string> wanted = new()
        {
            ["core.profile.legal-name"] = setup.LegalName,
            ["core.profile.tax-office"] = setup.TaxOffice,
            ["core.profile.tax-number"] = setup.TaxNumber,
            ["core.profile.address"] = setup.Address,
            ["core.profile.phone"] = setup.Phone,
            ["core.profile.email"] = setup.Email,
        };

        JsonNode settings = (await context.Api.GetAsync("/api/settings", ct))!;
        JsonObject values = [];
        foreach (JsonNode? setting in settings["settings"]!.AsArray())
        {
            string key = setting!["key"]!.GetValue<string>();
            if (wanted.TryGetValue(key, out string? value))
            {
                values[key] = new JsonObject { ["value"] = value, ["version"] = setting["version"]!.GetValue<long>() };
            }
        }

        await context.Api.PutAsync("/api/settings", new JsonObject { ["values"] = values }, ct);

        // Logo: firmanın vurgu renginde küçük bir kare (gerçek logo arayüzden yüklenir).
        using ByteArrayContent logo = new(DemoFiles.Png(96, 96, setup.Logo.R, setup.Logo.G, setup.Logo.B));
        logo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using HttpResponseMessage response = await context.Api.Http.PutAsync("/api/settings/logo", logo, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoSeedException($"Örnek veri: logo yüklenemedi ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync(ct)}");
        }
    }

    private static async Task SeedBranchesAsync(DemoSeedContext context, Setup setup, CancellationToken ct)
    {
        JsonArray companies = (await context.Api.GetAsync("/api/companies", ct))!.AsArray();
        Guid companyId = companies.First(c => c!["isDefault"]!.GetValue<bool>())!["id"]!.GetValue<Guid>();

        string[] names = setup.Branches;
        List<Guid> branchIds = [];
        foreach (string name in names)
        {
            branchIds.Add(await context.Api.CreateAsync($"/api/companies/{companyId}/branches", new { name }, ct));
        }

        // Üyeler şirkete ve çalıştıkları şubeye atanır; yönetici merkezde, saha ekibi ikinci şubede.
        for (int i = 0; i < context.Users.Count; i++)
        {
            DemoUser user = context.Users[i];
            Guid branchId = setup.FieldMembers.Contains(user.Key) ? branchIds[1] : branchIds[0];
            await context.Api.PutAsync($"/api/memberships/{user.MembershipId}/companies", new
            {
                assignments = new[] { new { companyId, branchId } },
            }, ct);
        }
    }

    private static async Task SeedTeamsAsync(DemoSeedContext context, Setup setup, CancellationToken ct)
    {
        (string Name, string Description, string[] Members)[] teams = setup.Teams;

        // Departman açılınca varsayılan departman ekibi departmanın adını alır (ADR-0068); elle kurulan demo ekibi aynı adı
        // taşıyorsa "… Ekibi" adıyla açılır, yoksa ad çakışması seed'i düşürür.
        JsonArray existing = (await context.Api.GetAsync("/api/teams", ct))!.AsArray();
        foreach ((string baseName, string description, string[] members) in teams)
        {
            string name = existing.Any(t => t!["name"]!.GetValue<string>() == baseName) ? $"{baseName} Ekibi" : baseName;
            Guid teamId = await context.Api.CreateAsync("/api/teams", new { name, description }, ct);
            await context.Api.PutAsync($"/api/teams/{teamId}/members", new
            {
                membershipIds = members.Select(m => context.User(m).MembershipId).ToArray(),
            }, ct);
        }
    }

    /// <summary>
    /// Hazır rol şablonlarından roller oluşturur ve üyelere görevlerine uyan rolü (Yönetici rolüne ek olarak) atar. Bir role menü
    /// düzeni ve kayıt türüne özel kapsam verilir; kök departmana da bir rol bağlanır.
    /// </summary>
    private static async Task SeedRolesAsync(DemoSeedContext context, Setup setup, CancellationToken ct)
    {
        JsonArray templates = (await context.Api.GetAsync("/api/roles/templates", ct))!.AsArray();
        JsonArray existing = (await context.Api.GetAsync("/api/roles", ct))!.AsArray();
        HashSet<string> names = [.. existing.Select(r => r!["name"]!.GetValue<string>())];
        JsonArray scopeTypes = (await context.Api.GetAsync("/api/roles/scope-types", ct))!.AsArray();

        Dictionary<string, Guid> roles = new(StringComparer.Ordinal);
        foreach (JsonNode? template in templates)
        {
            string name = template!["name"]!.GetValue<string>();
            if (names.Contains(name))
            {
                continue;
            }

            JsonObject request = new()
            {
                ["name"] = name,
                ["permissions"] = template["permissions"]!.DeepClone(),
                ["scope"] = template["scope"]!.DeepClone(),
            };
            roles[template["key"]!.GetValue<string>()] = await context.Api.CreateAsync("/api/roles", request, ct);
        }

        // Üyenin görevine en uygun şablon: anahtar ya da adında geçen sözcüğe göre (şablon kümesi açık modüllere bağlıdır).
        (string User, string[] Hints)[] wanted =
        [
            ("can", ["sales", "satis", "satış"]),
            ("elif", ["support", "destek"]),
            ("burak", ["warehouse", "depo", "logistics", "lojistik", "operasyon", "operation"]),
            ("zeynep", ["hr", "insan", "ik-"]),
            ("hakan", ["logistics", "lojistik", "operasyon", "operation", "dispatch", "sevk"]),
        ];
        Guid adminRoleId = existing.First(r => r!["isSystem"]!.GetValue<bool>())!["id"]!.GetValue<Guid>();
        foreach ((string userKey, string[] hints) in wanted)
        {
            DemoUser? user = context.FindUser(userKey);
            JsonNode? match = templates.FirstOrDefault(t => hints.Any(h =>
                t!["key"]!.GetValue<string>().Contains(h, StringComparison.OrdinalIgnoreCase)
                || t["name"]!.GetValue<string>().Contains(h, StringComparison.OrdinalIgnoreCase)));
            if (user is null || match is null || !roles.TryGetValue(match["key"]!.GetValue<string>(), out Guid roleId))
            {
                continue;
            }

            await context.Api.PutAsync($"/api/memberships/{user.MembershipId}/roles", new { roleIds = new[] { adminRoleId, roleId } }, ct);
        }

        // Saha rolü: her modülde yalnızca okuma, kayıtlarda "ekibinin kayıtları"; iki kayıt türünde daha dar kapsam ve sade bir menü.
        JsonArray permissions = (await context.Api.GetAsync("/api/roles/permissions", ct))!.AsArray();
        string[] readOnly =
        [
            .. permissions.Select(p => p!["key"]!.GetValue<string>()).Where(k => k.EndsWith(".read", StringComparison.Ordinal) && !k.StartsWith("core.", StringComparison.Ordinal)),
        ];
        JsonObject overrides = [];
        foreach (JsonNode? type in scopeTypes.Take(2))
        {
            overrides[type!["entityKey"]!.GetValue<string>()] = 3; // RecordScope.Own
        }

        Guid fieldRoleId = await context.Api.CreateAsync("/api/roles", new JsonObject
        {
            ["name"] = setup.FieldRoleName,
            ["permissions"] = new JsonArray([.. readOnly.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["scope"] = 2, // RecordScope.Team
            ["assignLevel"] = 3, // RoleAssignLevel.Both: kullanıcıya ve departmana atanabilir
            ["scopeOverrides"] = overrides,
        }, ct);

        string[] menuKeys = setup.FieldRoleMenu;
        await context.Api.PutAsync($"/api/roles/{fieldRoleId}/menu", new
        {
            items = menuKeys.Select((key, index) => new { itemKey = key, order = (int?)(index + 1), hidden = false }).ToArray(),
        }, ct);

        JsonArray units = (await context.Api.GetAsync("/api/business-units", ct))!.AsArray();
        Guid rootId = units.First(u => u!["parentId"] is null)!["id"]!.GetValue<Guid>();
        await context.Api.PutAsync($"/api/business-units/{rootId}/roles", new
        {
            roles = new[] { new { roleId = fieldRoleId, inheritToChildren = true } },
        }, ct);
    }

    /// <summary>Son 45 günün iş günleri için USD, EUR ve GBP → TRY kurları (uydurma ama tutarlı, hafif dalgalı seri).</summary>
    private static async Task SeedExchangeRatesAsync(DemoSeedContext context, CancellationToken ct)
    {
        (string Currency, decimal Base, decimal DailyDrift)[] series = [("USD", 42.60m, 0.018m), ("EUR", 49.85m, 0.022m), ("GBP", 56.90m, 0.020m)];
        int step = 0;
        for (int back = 45; back >= 0; back--)
        {
            DateOnly day = context.Today.AddDays(-back);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            step++;
            foreach ((string currency, decimal baseRate, decimal drift) in series)
            {
                // Küçük, öngörülebilir dalga: tekrar çalıştırmada aynı değerler.
                decimal wave = ((step * 7 + currency[0]) % 11 - 5) * 0.012m;
                decimal rate = Math.Round(baseRate + step * drift + wave, 4);
                await context.Api.CreateRecordAsync("core.exchange-rate", new JsonObject
                {
                    ["fromCurrency"] = currency,
                    ["toCurrency"] = "TRY",
                    ["rate"] = rate,
                    ["validOn"] = day.ToString("yyyy-MM-dd"),
                    ["note"] = back == 0 ? "Güncel kur (elle girildi)" : null,
                }, ct);
            }
        }
    }

    private static async Task SeedNumberSeriesAsync(DemoSeedContext context, CancellationToken ct)
    {
        JsonArray series = (await context.Api.GetAsync("/api/numbering/series", ct))!.AsArray();

        // İlk seri firmaya özel biçime çekilir (6 hane); diğerleri varsayılanında kalır.
        JsonNode? first = series.FirstOrDefault();
        if (first is null)
        {
            return;
        }

        await context.Api.PutAsync($"/api/numbering/series/{first["key"]!.GetValue<string>()}", new
        {
            prefix = first["prefix"]!.GetValue<string>(),
            digits = 6,
            reset = first["reset"]!.GetValue<string>(),
            version = first["version"]!.GetValue<long>(),
        }, ct);
    }

    /// <summary>Firmaların ilişki rolleri (müşteri, taşıyıcı, tedarikçi …) ve rol başına ilişki kaydı. CRM kapalı firmada ana veri bölümü yazar.</summary>
    private static async Task SeedRelationshipsAsync(DemoSeedContext context, CancellationToken ct)
    {
        if (!context.HasModule("crm"))
        {
            return;
        }

        foreach (DemoCompany company in DemoMasterData.For(context.Tenant.Slug))
        {
            Guid partyId = await context.Api.RequireRecordAsync("core.party", company.Name, ct);
            string[] roles = DemoMasterData.RolesOf(company);
            await context.Api.UpdateRecordAsync("core.party", partyId, new JsonObject
            {
                ["relationshipRoles"] = new JsonArray([.. roles.Select(r => (JsonNode?)JsonValue.Create(r))]),
            }, ct);

            foreach (string role in roles)
            {
                await context.Api.CreateRecordAsync("core.partyrelationship", new JsonObject
                {
                    ["partyId"] = partyId.ToString(),
                    ["roleCode"] = role,
                    ["status"] = DemoMasterData.RelationshipStatusOf(company),
                    ["startDate"] = context.Today.AddMonths(-(6 + company.Name.Length % 30)).ToString("yyyy-MM-dd"),
                    ["notes"] = DemoMasterData.RelationshipNote(company, role),
                }, ct);
            }
        }
    }

    /// <summary>Elle kurulan ekip var mı? Departmanın otomatik varsayılan ekibi (ADR-0068) firma açılırken oluştuğu için sayılmaz.</summary>
    private static async Task<bool> HasTeamsAsync(DemoSeedContext context, CancellationToken ct) =>
        (await context.Api.GetAsync("/api/teams", ct))!.AsArray().Any(t => t!["isDepartmentDefault"]?.GetValue<bool>() != true);

    /// <summary>İstenen alt profil başlangıcı artık eklenebilir (modülleri açık) ama henüz eklenmemiş mi?</summary>
    private static async Task<bool> HasPendingStartersAsync(DemoSeedContext context, CancellationToken ct)
    {
        string[] wanted = Setup.For(context.Tenant.Slug).Starters;
        JsonArray starters = (await context.Api.GetAsync("/api/customization/sub-profiles/starters", ct))!.AsArray();
        return starters.Any(s => wanted.Contains(s!["key"]!.GetValue<string>())
            && s["missingModules"]!.AsArray().Count == 0 && !s["added"]!.GetValue<bool>());
    }

    /// <summary>Faaliyet seçimi (lojistik kataloğundan) ve hazır alt profiller; alt profili etkinleştirmek özel alanlarını kurar.</summary>
    private static async Task SeedSectorAsync(DemoSeedContext context, Setup setup, CancellationToken ct)
    {
        JsonNode catalog = (await context.Api.GetAsync("/api/sectors/catalog", ct))!;
        JsonArray nodes = catalog is JsonArray array ? array : catalog["nodes"]!.AsArray();
        string[] codes = setup.SectorCodes;
        Guid[] selected =
        [
            .. nodes.Where(n => codes.Contains(n!["code"]!.GetValue<string>())).Select(n => n!["id"]!.GetValue<Guid>()),
        ];
        if (selected.Length > 0)
        {
            await context.Api.PutAsync("/api/sectors/selection", new { nodeIds = selected }, ct);
        }

        JsonArray starters = (await context.Api.GetAsync("/api/customization/sub-profiles/starters", ct))!.AsArray();
        string[] wanted = setup.Starters;
        foreach (JsonNode? starter in starters)
        {
            string key = starter!["key"]!.GetValue<string>();
            bool usable = starter["missingModules"]!.AsArray().Count == 0 && !starter["added"]!.GetValue<bool>();
            if (!wanted.Contains(key) || !usable)
            {
                continue;
            }

            JsonNode created = (await context.Api.PostAsync($"/api/customization/sub-profiles/starters/{key}", null, ct))!;
            await context.Api.PostAsync($"/api/customization/sub-profiles/{created["id"]!.GetValue<Guid>()}/status", new
            {
                status = "Active",
                revision = created["revision"]!.GetValue<long>(),
            }, ct);
        }
    }

    /// <summary>Firmaya özel alan, arama ayarı ve form düzeni: ana kayıt türünde (CRM firması ya da sevkiyat) birer örnek.</summary>
    private static async Task SeedCustomizationAsync(DemoSeedContext context, Setup setup, CancellationToken ct)
    {
        string entityKey = context.HasModule("crm") ? "crm.company" : "logistics.shipment";
        await context.Api.PostAsync("/api/customization/fields", new
        {
            entityKey,
            label = context.HasModule("crm") ? "Müşteri segmenti" : "Yük sınıfı",
            type = 6, // CustomFieldType.Choice
            required = false,
            showInList = true,
            options = (context.HasModule("crm") ? new[] { "A (stratejik)", "B (gelişen)", "C (standart)" } : new[] { "Paletli", "Dökme", "Soğuk zincir", "Tehlikeli madde (ADR)" })
                .Select(label => new { key = (string?)null, label, active = true }).ToArray(),
        }, ct);
        await context.Api.PostAsync("/api/customization/fields", new
        {
            entityKey,
            label = context.HasModule("crm") ? setup.NumberFieldLabel : "Sigorta poliçe no",
            type = context.HasModule("crm") ? 3 : 1, // Number / Text
            required = false,
            showInList = false,
        }, ct);

        // Seçim listesi: firmaya özel bir değer eklenir (mevcut değerler aynen korunur).
        JsonArray lists = (await context.Api.GetAsync("/api/customization/lists", ct))!.AsArray();
        JsonNode? list = lists.FirstOrDefault(l => l!["key"]!.GetValue<string>() == "crm.company-source") ?? lists.FirstOrDefault();
        if (list is not null)
        {
            JsonArray values = [];
            foreach (JsonNode? value in list["values"]!.AsArray())
            {
                values.Add(new JsonObject
                {
                    ["key"] = value!["key"]!.GetValue<string>(),
                    ["label"] = value["label"]!.GetValue<string>(),
                    ["category"] = value["category"]?.DeepClone(),
                    ["active"] = value["active"]!.GetValue<bool>(),
                });
            }

            string? category = list["values"]!.AsArray().LastOrDefault()?["category"]?.GetValue<string>();
            values.Add(new JsonObject { ["key"] = null, ["label"] = setup.SourceListValue, ["category"] = category, ["active"] = true });
            await context.Api.PutAsync($"/api/customization/lists/{list["key"]!.GetValue<string>()}", new JsonObject { ["values"] = values }, ct);
        }

        JsonArray lookups = (await context.Api.GetAsync("/api/lookups", ct))!.AsArray();
        if (lookups.FirstOrDefault() is { } lookup)
        {
            await context.Api.PutAsync($"/api/customization/lookups/{lookup["key"]!.GetValue<string>()}", new
            {
                searchable = true,
                version = lookup["version"]!.GetValue<long>(),
            }, ct);
        }

        // Form düzeni: varsayılan düzen aynen kaydedilir, yalnızca ilk özel alan zorunlu olmayan tam genişliğe çekilir ("özelleştirilmiş" olur).
        JsonNode layout = (await context.Api.GetAsync($"/api/customization/form-layouts/{entityKey}", ct))!;
        JsonArray fields = layout["fields"]!.AsArray();
        JsonArray saved = [];
        bool widened = false;
        foreach (JsonNode? field in fields)
        {
            int span = field!["span"]!.GetValue<int>();
            if (!widened && field["key"]!.GetValue<string>().StartsWith("custom", StringComparison.OrdinalIgnoreCase))
            {
                span = 12;
                widened = true;
            }

            saved.Add(new JsonObject
            {
                ["key"] = field["key"]!.GetValue<string>(),
                ["section"] = field["section"]!.GetValue<string>(),
                ["span"] = span,
                ["required"] = field["required"]!.GetValue<bool>(),
                ["visible"] = field["visible"]!.GetValue<bool>(),
            });
        }

        await context.Api.PutAsync($"/api/customization/form-layouts/{entityKey}", new JsonObject
        {
            ["tabs"] = layout["tabs"]!.DeepClone(),
            ["sections"] = layout["sections"]!.DeepClone(),
            ["fields"] = saved,
            ["version"] = layout["version"]!.GetValue<long>(),
        }, ct);
    }

    /// <summary>
    /// Firmaya göre değişen kurulum değerleri: profil, şubeler (ikincisi saha şubesidir; <see cref="FieldMembers"/> oraya atanır), ekipler,
    /// salt okunur saha rolü ve menüsü, faaliyet seçimi (lojistik kataloğundan; katalogda karşılığı olmayan sektörde boş) ve özelleştirme örnekleri.
    /// Ekip üyeleri firmanın kendi üye anahtarlarıdır.
    /// </summary>
    private sealed record Setup(
        string LegalName, string TaxOffice, string TaxNumber, string Address, string Phone, string Email, (byte R, byte G, byte B) Logo,
        string[] Branches, string[] FieldMembers, (string Name, string Description, string[] Members)[] Teams, string FieldRoleName,
        string[] FieldRoleMenu, string[] SectorCodes, string[] Starters, string NumberFieldLabel, string SourceListValue)
    {
        public static Setup For(string slug) => slug switch
        {
            "acme" => Acme,
            "boyss" => Boyss,
            _ => Beta,
        };

        private static readonly Setup Acme = new(
            "Acme Lojistik ve Antrepo Hizmetleri A.Ş.", "Tuzla", "5490089346", "Aydınlı Mah. Lojistik Cad. No: 42\nTuzla / İstanbul", "0216 555 40 40",
            "info@acmelojistik.demo", (14, 116, 144), ["Tuzla Merkez", "Gebze Antrepo", "Mersin Liman Ofisi"], ["burak"],
            [
                ("Yönetim", "Genel müdürlük ve mali işler", ["ayse", "deniz"]),
                ("Satış", "Kurumsal satış ve teklif ekibi", ["can", "ayse"]),
                ("Operasyon ve Depo", "Sevkiyat planlama, filo ve antrepo operasyonu", ["burak"]),
                ("Müşteri Hizmetleri", "Destek talepleri ve müşteri iletişimi", ["elif"]),
                ("İnsan Kaynakları", "İşe alım, izin ve masraf süreçleri", ["zeynep"]),
            ],
            "Saha Personeli (salt okuma)", ["crm.companies", "crm.contacts", "crm.activities"], ["karayolu-tasimaciligi", "gumruklu-antrepo"],
            ["kara-tasimaciligi", "gumruklu-antrepo"], "Yıllık sevkiyat adedi (tahmini)", "Lojistik fuarı (LogiTrans)");

        private static readonly Setup Beta = new(
            "Beta Taşımacılık Ticaret Ltd. Şti.", "Kazımkarabekir", "1750066914", "Nakliyeciler Sitesi C Blok No: 21\nYakutiye / Erzurum", "0442 555 60 60",
            "bilgi@betatasimacilik.demo", (180, 83, 9), ["Erzurum Merkez", "Trabzon Aktarma"], ["hakan"],
            [
                ("Yönetim", "Firma yönetimi ve mali işler", ["mehmet", "deniz"]),
                ("Sevkiyat Planlama", "Sefer planlama ve sürücü koordinasyonu", ["hakan", "mehmet"]),
            ],
            "Sürücü Koordinatörü (salt okuma)", ["logistics.shipments", "logistics.trips", "logistics.drivers"], ["karayolu-tasimaciligi"],
            ["kara-tasimaciligi"], "Yıllık sevkiyat adedi (tahmini)", "Lojistik fuarı (LogiTrans)");

        // Boyss Petrokimya: merkez ofis Ümraniye'de, stok Tuzla ve Çayırova'daki depolarda (firmanın web sitesindeki genel bilgi);
        // vergi numarası, telefon ve e-posta uydurmadır (vergi numarası rastgele üretildi, yalnızca denetim hanesi geçerlidir; firmanın gerçek numarası değildir).
        private static readonly Setup Boyss = new(
            "Boyss Petrokimya San. ve Tic. A.Ş.", "Ümraniye", "6271045866", "Tatlısu Mah. Erkaya Sok. No: 1\nÜmraniye / İstanbul", "0216 555 70 70",
            "info@boysspetrokimya.demo", (23, 37, 84), ["Ümraniye Merkez Ofis", "Tuzla Depo", "Çayırova Antrepo"], ["volkan"],
            [
                ("Yönetim", "Genel müdürlük ve finans", ["kerem", "nilay"]),
                ("Satış – Polimerler ve Kauçuk", "Polimer, sentetik kauçuk ve plastifiyan satışları", ["baris", "kerem"]),
                ("Satış – Katkılar ve Özel Kimyasallar", "Peroksit, stabilizatör, alev geciktirici, silan ve katalizör satışları", ["ozge", "baris"]),
                ("Tedarik Zinciri ve Lojistik", "İthalat, gümrük, depo ve sevkiyat planlama", ["volkan"]),
                ("Müşteri Hizmetleri", "Sipariş takibi, numune ve teknik doküman talepleri", ["irem"]),
            ],
            "Depo Görevlisi (salt okuma)", ["crm.companies", "crm.contacts", "crm.activities"], [], [],
            "Yıllık hammadde tüketimi (ton, tahmini)", "Plastik ve kauçuk fuarı (PlastEurasia)");
    }
}
