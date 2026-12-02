using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// İnsan Kaynakları örnek verisi: departmanlar (Core iş birimleri), çalışan kartları ve görev geçmişi, izin hakları ve talepleri,
/// masraf beyanları, demirbaş ve zimmetler, işe giriş/çıkış süreçleri, duyurular, anketler, blog ve fotoğraf albümleri.
/// Her şey gerçek uçlardan yazılır; onay akışları talep edenin ve onaylayanın kendi oturumuyla yürür. Hesabı olmayan
/// çalışanlar (şoförler, depo personeli …) adına işlemleri İK uzmanı (zeynep) ya da amirleri yapar.
/// </summary>
public sealed partial class HrDemoPart : IDemoSeedPart
{
    private const string Employee = "hr.employee";
    private const string HrUser = "zeynep";

    public string Name => "İnsan Kaynakları";

    public string? ModuleKey => "hr";

    public int Order => 60;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync(Employee, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        Run run = new(context, cancellationToken);
        await SeedUnitsAsync(run);
        await SeedEmployeesAsync(run);
        await SeedLeaveAsync(run);
        await SeedExpensesAsync(run);
        await SeedAssetsAsync(run);
        await SeedChecklistsAsync(run);
        await CloseEmploymentsAsync(run);
        await SeedAnnouncementsAsync(run);
        await SeedSurveysAsync(run);
        await SeedBlogAsync(run);
        await SeedAlbumsAsync(run);
    }

    /// <summary>Bir çalıştırmanın durumu: oluşturulan departman ve çalışan kimlikleri (bölüm nesnesi tenant'lar arasında paylaşılır).</summary>
    private sealed class Run(DemoSeedContext context, CancellationToken ct)
    {
        public DemoSeedContext Context => context;

        public CancellationToken Ct => ct;

        public DateOnly Today => context.Today;

        public Dictionary<string, Guid> Units { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Guid> Employees { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, DemoEmployee> Cards { get; } = new(StringComparer.Ordinal);

        public HashSet<(string Employee, int Year)> Balances { get; } = [];

        public bool IsUser(string key) => context.Users.Any(u => u.Key == key);

        public Task<DemoApi> AsAsync(string userKey) => context.AsAsync(userKey);

        /// <summary>Çalışanın kendi oturumu; hesabı yoksa onun adına işlem yapan İK uzmanının oturumu.</summary>
        public Task<DemoApi> OwnAsync(string employeeKey) => context.AsAsync(IsUser(employeeKey) ? employeeKey : HrUser);

        public DateOnly Day(int offset) => Today.AddDays(offset);
    }

    // ---- Departmanlar ----

    private const string Management = "Yönetim";
    private const string Sales = "Satış";
    private const string Operations = "Operasyon";
    private const string Depot = "Depo";
    private const string FleetUnit = "Filo";
    private const string Support = "Müşteri Hizmetleri";
    private const string Finance = "Mali İşler";
    private const string HumanResources = "İnsan Kaynakları";

    private static readonly (string Name, string Code)[] UnitRows =
    [
        (Management, "YON"), (Sales, "SAT"), (Operations, "OPR"), (Depot, "DEP"), (FleetUnit, "FLO"), (Support, "MHZ"), (Finance, "MLI"), (HumanResources, "IK"),
    ];

    // Demo üyelerinin departmanı: çalışan kartı departmanı kullanıcı hesabından alır (ADR-0042 bölüm 22).
    private static readonly (string User, string Unit)[] MemberUnits =
    [
        ("ayse", Management), ("deniz", Finance), ("can", Sales), ("elif", Support), ("burak", Operations), ("zeynep", HumanResources),
    ];

    /// <summary>Departmanları kök birimin altında açar (aynı adla varsa onu kullanır) ve demo üyelerini departmanlarına taşır.</summary>
    private static async Task SeedUnitsAsync(Run run)
    {
        DemoApi api = run.Context.Api;
        JsonArray existing = (await api.GetAsync("/api/business-units", run.Ct))!.AsArray();
        Guid rootId = existing.First(u => u!["parentId"] is null)!["id"]!.GetValue<Guid>();
        foreach ((string name, string code) in UnitRows)
        {
            JsonNode? found = existing.FirstOrDefault(u => string.Equals(u!["name"]!.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                run.Units[name] = found["id"]!.GetValue<Guid>();
                continue;
            }

            bool codeTaken = existing.Any(u => u!["code"]?.GetValue<string>() == code);
            JsonNode created = (await api.PostAsync("/api/business-units", new { parentId = rootId, name, code = codeTaken ? null : code, kind = "Other" }, run.Ct))!;
            run.Units[name] = (created["unit"] ?? created)["id"]!.GetValue<Guid>();
        }

        foreach ((string userKey, string unit) in MemberUnits)
        {
            DemoUser user = run.Context.User(userKey);
            string url = $"/api/users/{user.MembershipId}/business-unit";
            JsonNode? current = await api.GetAsync(url, run.Ct);
            if (current?["id"]?.GetValue<Guid>() != run.Units[unit])
            {
                await api.PutAsync(url, new { businessUnitId = run.Units[unit], reason = "Departman yapısı kuruldu", moveRecordsWithUser = true }, run.Ct);
            }
        }
    }

    // ---- Çalışanlar ----

    /// <summary>Çalışan kartı. <see cref="Title"/> işe girişteki unvandır; sonraki değişiklikler <see cref="Promotions"/> ile gelir.</summary>
    private sealed record DemoEmployee(
        string Key, string FirstName, string LastName, string Title, string Unit, string? Manager, DateOnly HireDate, DateOnly BirthDate,
        string Location, string District, string EmploymentType = "fullTime", string? Notes = null);

    /// <summary>Görev değişikliği: geçerlilik günü ve yeni unvan / departman / çalışma şekli (boş olan değişmez).</summary>
    private sealed record Promotion(string Employee, DateOnly EffectiveDate, string? Title = null, string? Unit = null, string? EmploymentType = null);

    private const string HeadOffice = "Merkez Ofis - Ataşehir";
    private const string GebzeDepot = "Gebze Depo";
    private const string TuzlaGarage = "Tuzla Araç Parkı";

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    /// <summary>Yöneticiler astlarından önce gelir. İlk altı kişi demo üyeleridir (kendi kullanıcı hesaplarına bağlı).</summary>
    private static DemoEmployee[] EmployeeRows(DateOnly today) =>
    [
        new("ayse", "Ayşe", "Yılmaz", "Genel Müdür", Management, null, D(2015, 3, 2), D(1979, 4, 17), HeadOffice, "Kadıköy"),
        new("deniz", "Deniz", "Demir", "Muhasebe Uzmanı", Finance, "ayse", D(2017, 9, 4), D(1984, 11, 2), HeadOffice, "Ataşehir"),
        new("zeynep", "Zeynep", "Arslan", "İnsan Kaynakları Uzman Yardımcısı", HumanResources, "ayse", D(2019, 2, 11), D(1991, 6, 23), HeadOffice, "Üsküdar"),
        new("burak", "Burak", "Çelik", "Depo Sorumlusu", Operations, "ayse", D(2018, 6, 18), D(1986, 1, 9), GebzeDepot, "Gebze"),
        new("can", "Can", "Öztürk", "Satış Temsilcisi", Sales, "ayse", D(2021, 4, 5), D(1993, 8, 30), HeadOffice, "Maltepe"),
        new("elif", "Elif", "Şahin", "Müşteri Destek Uzmanı", Support, "ayse", D(2021, 10, 4), D(1995, 3, 12), HeadOffice, "Kartal"),

        new("murat", "Murat", "Kılıç", "Tır Şoförü", FleetUnit, "burak", D(2019, 4, 15), D(1981, 9, 5), TuzlaGarage, "Tuzla"),
        new("hasan", "Hasan", "Yıldız", "Tır Şoförü", FleetUnit, "murat", D(2020, 1, 13), D(1978, 2, 21), TuzlaGarage, "Pendik", Notes: "SRC-4 ve psikoteknik belgeleri güncel. Uluslararası sefer tecrübesi var."),
        new("ibrahim", "İbrahim", "Koç", "Tır Şoförü", FleetUnit, "murat", D(2021, 5, 24), D(1983, 7, 14), TuzlaGarage, "Tuzla", Notes: "Schengen vizesi mevcut; Balkan hattında çalışıyor."),
        new("ramazan", "Ramazan", "Aksoy", "Tır Şoförü", FleetUnit, "murat", D(2022, 8, 1), D(1987, 12, 3), TuzlaGarage, "Gebze"),
        new("yusuf", "Yusuf", "Polat", "Kamyon Şoförü", FleetUnit, "murat", D(2023, 3, 6), D(1990, 5, 27), TuzlaGarage, "Darıca"),
        new("serkan", "Serkan", "Güneş", "Kamyonet Şoförü", FleetUnit, "murat", D(2024, 9, 16), D(1996, 10, 8), TuzlaGarage, "Çayırova"),
        new("cem", "Cem", "Uçar", "Kamyon Şoförü", FleetUnit, "murat", D(2021, 3, 15), D(1989, 1, 30), TuzlaGarage, "Pendik"),

        new("fatma", "Fatma", "Kara", "Depo Elemanı", Depot, "burak", D(2019, 11, 4), D(1988, 4, 4), GebzeDepot, "Gebze"),
        new("emre", "Emre", "Doğan", "Forklift Operatörü", Depot, "fatma", D(2021, 2, 1), D(1994, 6, 16), GebzeDepot, "Darıca", Notes: "Forklift operatör belgesi (G sınıfı) mevcut."),
        new("ali", "Ali", "Yavuz", "Depo Elemanı", Depot, "fatma", D(2022, 6, 13), D(1997, 9, 19), GebzeDepot, "Gebze"),
        new("hulya", "Hülya", "Erdem", "Depo Elemanı", Depot, "fatma", D(2023, 9, 11), D(1992, 2, 25), GebzeDepot, "Dilovası"),
        new("onur", "Onur", "Tekin", "Depo Elemanı", Depot, "fatma", today.AddDays(-15), D(2001, 7, 7), GebzeDepot, "Gebze", Notes: "Deneme süresinde (2 ay)."),

        new("gizem", "Gizem", "Aktaş", "Müşteri Temsilcisi", Support, "burak", D(2020, 7, 6), D(1992, 11, 11), HeadOffice, "Ümraniye"),
        new("kerem", "Kerem", "Bulut", "Gümrük Operasyon Uzmanı", Operations, "burak", D(2022, 1, 10), D(1990, 3, 3), HeadOffice, "Kadıköy"),
        new("selin", "Selin", "Aydın", "Sevkiyat Planlama Uzmanı", Operations, "burak", D(2023, 5, 2), D(1996, 8, 15), HeadOffice, "Ataşehir"),

        new("merve", "Merve", "Çetin", "Muhasebe Uzmanı", Finance, "deniz", D(2020, 3, 2), D(1991, 12, 20), HeadOffice, "Maltepe"),
        new("tolga", "Tolga", "Şimşek", "Finans Uzmanı", Finance, "deniz", D(2022, 10, 17), D(1993, 5, 6), HeadOffice, "Kartal"),
        new("nihan", "Nihan", "Sezer", "Muhasebe Uzmanı", Finance, "deniz", D(2019, 5, 6), D(1989, 10, 1), HeadOffice, "Kadıköy"),

        new("esra", "Esra", "Korkmaz", "Satış Destek Uzmanı", Sales, "can", D(2023, 1, 9), D(1997, 1, 28), HeadOffice, "Üsküdar"),
        new("buse", "Buse", "Özkan", "Müşteri Temsilcisi", Support, "elif", D(2024, 2, 5), D(1999, 4, 9), HeadOffice, "Sancaktepe"),
        new("ece", "Ece", "Tuna", "İnsan Kaynakları Stajyeri", HumanResources, "zeynep", today.AddDays(-78), D(2003, 9, 13), HeadOffice, "Kadıköy", "intern",
            "Üniversite zorunlu stajı; haftada üç gün."),
    ];

    private static readonly Promotion[] Promotions =
    [
        new("deniz", D(2020, 1, 1), Title: "Mali İşler Müdürü"),
        new("zeynep", D(2021, 7, 1), Title: "İnsan Kaynakları Uzmanı"),
        new("burak", D(2022, 1, 3), Title: "Operasyon ve Depo Sorumlusu"),
        new("murat", D(2021, 9, 1), Title: "Filo Sorumlusu"),
        new("fatma", D(2022, 3, 1), Title: "Depo Vardiya Amiri"),
        new("gizem", D(2023, 1, 2), Title: "Operasyon Uzmanı", Unit: Operations),
        new("hulya", D(2025, 9, 1), EmploymentType: "partTime"),
    ];

    private static async Task SeedEmployeesAsync(Run run)
    {
        DemoApi hr = await run.AsAsync(HrUser);
        DemoEmployee[] rows = EmployeeRows(run.Today);
        for (int i = 0; i < rows.Length; i++)
        {
            DemoEmployee row = rows[i];
            DemoUser? user = run.Context.Users.FirstOrDefault(u => u.Key == row.Key);
            Guid personId = await hr.CreateRecordAsync("core.person", new JsonObject
            {
                ["firstName"] = row.FirstName,
                ["lastName"] = row.LastName,
                ["title"] = row.Title,
                ["email"] = user?.Email ?? $"{Ascii(row.FirstName)}.{Ascii(row.LastName)}@acme.demo",
                ["phone"] = $"0532 555 {20 + i:00} {(i * 37 + 11) % 100:00}",
            }, run.Ct);

            JsonObject card = new()
            {
                ["personId"] = personId.ToString(),
                ["employeeNumber"] = $"P-{i + 1:0000}",
                ["jobTitle"] = row.Title,
                ["employmentType"] = row.EmploymentType,
                ["workLocation"] = row.Location,
                ["hireDate"] = Iso(row.HireDate),
                ["nationalId"] = NationalId(i),
                ["birthDate"] = Iso(row.BirthDate),
                ["homeAddress"] = $"{StreetNames[i % StreetNames.Length]} Mah. {StreetNames[(i + 3) % StreetNames.Length]} Sok. No: {7 + (i * 3)} D: {1 + (i % 9)}, {row.District}",
                ["emergencyContactName"] = $"{RelativeNames[i % RelativeNames.Length]} {row.LastName}",
                ["emergencyContactPhone"] = $"0533 555 {60 + i:00} {(i * 53 + 7) % 100:00}",
                ["iban"] = Iban(i),
                ["notes"] = row.Notes,
            };
            if (user is not null)
            {
                card["userId"] = user.UserId.ToString(); // departman kullanıcının departmanından gelir
            }
            else
            {
                card["businessUnitId"] = run.Units[row.Unit].ToString();
            }

            if (row.Manager is not null)
            {
                card["managerEmployeeId"] = run.Employees[row.Manager].ToString();
            }

            run.Employees[row.Key] = await hr.CreateRecordAsync(Employee, card, run.Ct);
            run.Cards[row.Key] = row;
        }

        // Görev geçmişi: unvan, departman ya da çalışma şekli değişikliği geçerlilik günüyle yeni dönem açar.
        foreach (Promotion change in Promotions)
        {
            JsonObject values = new() { ["positionEffectiveDate"] = Iso(change.EffectiveDate) };
            if (change.Title is not null)
            {
                values["jobTitle"] = change.Title;
            }

            if (change.Unit is not null)
            {
                values["businessUnitId"] = run.Units[change.Unit].ToString();
            }

            if (change.EmploymentType is not null)
            {
                values["employmentType"] = change.EmploymentType;
            }

            await hr.UpdateRecordAsync(Employee, run.Employees[change.Employee], values, run.Ct);
        }
    }

    /// <summary>Ayrılanlar ve uzun izindekiler: diğer adımlar (izin, zimmet iadesi, çıkış süreci) bittikten sonra işaretlenir.</summary>
    private static async Task CloseEmploymentsAsync(Run run)
    {
        DemoApi hr = await run.AsAsync(HrUser);
        await hr.UpdateRecordAsync(Employee, run.Employees["cem"], new JsonObject
        {
            ["status"] = "terminated", ["terminationDate"] = Iso(run.Day(-92)), ["notes"] = "Kendi isteğiyle ayrıldı (istifa). Zimmetleri eksiksiz teslim alındı.",
        }, run.Ct);
        await hr.UpdateRecordAsync(Employee, run.Employees["nihan"], new JsonObject
        {
            ["status"] = "terminated", ["terminationDate"] = Iso(run.Day(-32)), ["notes"] = "Şehir değişikliği nedeniyle ayrıldı; çıkış işlemleri sürüyor.",
        }, run.Ct);
        await hr.UpdateRecordAsync(Employee, run.Employees["hulya"], new JsonObject { ["status"] = "onLeave", ["notes"] = "Doğum izninde." }, run.Ct);
    }

    // ---- Ortak yardımcılar ----

    private static readonly string[] StreetNames = ["Cumhuriyet", "Atatürk", "İnönü", "Fatih", "Barbaros", "Yıldız", "Çınar", "Gül", "Lale", "Menekşe", "Zafer"];

    private static readonly string[] RelativeNames = ["Mehmet", "Ayten", "Hakan", "Sevgi", "Mustafa", "Emine", "Okan", "Derya", "Halil", "Nurcan"];

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static readonly string[] MonthNames =
        ["Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran", "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık"];

    /// <summary>Metin içinde okunur tarih ("5 Ocak 2027").</summary>
    private static string Long(DateOnly date) => $"{date.Day} {MonthNames[date.Month - 1]} {date.Year}";

    private static string Ascii(string text) => text
        .Replace('İ', 'i').Replace('Ç', 'c').Replace('Ğ', 'g').Replace('Ö', 'o').Replace('Ş', 's').Replace('Ü', 'u')
        .Replace('ç', 'c').Replace('ğ', 'g').Replace('ı', 'i').Replace('ö', 'o').Replace('ş', 's').Replace('ü', 'u').ToLowerInvariant();

    /// <summary>Uydurma ama sağlama basamakları geçerli T.C. kimlik numarası.</summary>
    private static string NationalId(int index)
    {
        int[] d = [.. (100_000_000 + ((index + 1) * 73_919_317L % 800_000_000)).ToString(CultureInfo.InvariantCulture).Select(c => c - '0')];
        int odd = d[0] + d[2] + d[4] + d[6] + d[8];
        int even = d[1] + d[3] + d[5] + d[7];
        int tenth = ((((odd * 7) - even) % 10) + 10) % 10;
        int eleventh = (d.Sum() + tenth) % 10;
        return string.Concat(d) + tenth + eleventh;
    }

    private static readonly string[] BankCodes = ["00010", "00012", "00015", "00046", "00062", "00064", "00067", "00111"];

    /// <summary>Uydurma ama mod-97 denetimi geçerli TR IBAN.</summary>
    private static string Iban(int index)
    {
        string bban = BankCodes[index % BankCodes.Length] + "0" + ((index + 1) * 4_173_905_622_911L % 10_000_000_000_000_000L).ToString("D16", CultureInfo.InvariantCulture);
        int check = 98 - (int)(BigInteger.Parse(bban + "292700", CultureInfo.InvariantCulture) % 97); // T=29, R=27
        return $"TR{check:00}{bban}";
    }

    /// <summary>İK iş akışı komutu (onayla, reddet, iade al …): güncel sürümü okur ve eylemi çalıştırır.</summary>
    private static async Task<JsonNode?> ActAsync(DemoApi api, string route, string entityKey, Guid id, string action, string? reason, CancellationToken ct)
    {
        JsonNode? current = await api.GetAsync($"/api/records/{entityKey}/{id}", ct);
        long version = current!["version"]!.GetValue<long>();
        return await api.PostAsync($"/api/hr/{route}/{id}/actions", new { action, version, reason }, ct);
    }
}
