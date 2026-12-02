using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>İK örnek verisi: izin hakları, izin talepleri ve masraf beyanları (onay akışları gerçek kişilerin oturumuyla).</summary>
public sealed partial class HrDemoPart
{
    private const string LeaveBalance = "hr.leave-balance";
    private const string LeaveRequest = "hr.leave-request";
    private const string ExpenseClaim = "hr.expense-claim";
    private const string ExpenseLine = "hr.expense-line";

    /// <summary>
    /// İzin talebi. <see cref="Offset"/> bugüne göre başlangıç günü, <see cref="Span"/> takvim günü olarak uzunluk (0: tek gün; çok günlü
    /// talepler pazartesiye hizalanır). <see cref="Outcome"/>: pending, approved, rejected, cancelled (beklerken iptal), revoked (onaydan sonra iptal).
    /// </summary>
    private sealed record DemoLeave(
        string Employee, string Type, int Offset, int Span, string Description, string Outcome, string? Decider = null, string? Reason = null, bool HalfDay = false);

    private static readonly DemoLeave[] LeaveRows =
    [
        new("can", "Annual", -150, 4, "Yaz tatili, aile ziyareti.", "approved", "ayse"),
        new("can", "Annual", 20, 4, "Yıl sonu tatili.", "pending"),
        new("can", "Excuse", -5, 0, "Banka işlemleri için öğleden sonra.", "cancelled", "can", HalfDay: true),
        new("elif", "Sick", -40, 1, "Üst solunum yolu enfeksiyonu; iki günlük rapor ektedir.", "approved", "ayse"),
        new("elif", "Annual", 45, 4, "Kış tatili.", "pending"),
        new("burak", "Annual", -200, 11, "Yıllık izin (iki hafta).", "approved", "ayse"),
        new("burak", "Excuse", -12, 0, "Veli toplantısı.", "approved", "ayse", HalfDay: true),
        new("deniz", "Annual", -95, 4, "Yıllık izin.", "approved", "ayse"),
        new("deniz", "Annual", 10, 2, "Kısa tatil.", "rejected", "ayse",
            "Yıl sonu kapanış dönemi nedeniyle bu tarihlerde izin verilemiyor; ocak ayının ikinci haftası için yeniden talep açabilirsiniz."),
        new("zeynep", "Annual", -60, 2, "Yıllık izin.", "approved", "ayse"),
        new("zeynep", "Excuse", 6, 0, "Taşınma.", "pending"),
        new("ayse", "Annual", -120, 4, "Yıllık izin.", "approved", "zeynep"),
        new("hasan", "Annual", -75, 4, "Memleket ziyareti.", "approved", "burak"),
        new("ibrahim", "Sick", -8, 2, "Bel ağrısı; üç günlük istirahat raporu.", "approved", "zeynep"),
        new("fatma", "Annual", 27, 3, "Yılbaşı öncesi izin.", "pending"),
        new("emre", "Annual", -30, 4, "Yıllık izin.", "revoked", "burak", "Vardiya planı değişti; izin çalışanla anlaşarak ileri tarihe alındı."),
        new("ali", "Excuse", -20, 0, "Özel işler.", "rejected", "burak", "Aynı gün iki kişi izinli; vardiya eksik kalıyor."),
        new("gizem", "Marriage", -110, 2, "Evlilik izni.", "approved", "burak"),
        new("kerem", "Annual", 13, 4, "Yıllık izin.", "pending"),
        new("merve", "Annual", -45, 3, "Yıllık izin.", "approved", "deniz"),
        new("tolga", "Unpaid", 24, 1, "Sınav hazırlığı için ücretsiz izin.", "pending"),
        new("esra", "Annual", -15, 1, "Kısa tatil.", "approved", "can"),
        new("buse", "Annual", 3, 1, "Yıllık izin.", "cancelled", "zeynep", "Çalışan talebini geri çekti."),
        new("murat", "Paternity", -180, 4, "Babalık izni.", "approved", "burak"),
        new("hulya", "Maternity", -60, 80, "Doğum izni (doğum sonrası).", "approved", "zeynep"),
        new("cem", "Annual", -220, 4, "Yıllık izin.", "approved", "burak"),
        new("nihan", "Annual", -130, 4, "Yıllık izin.", "approved", "deniz"),
    ];

    private static async Task SeedLeaveAsync(Run run)
    {
        // Bu yılın ve gelecek yılın hakları: stajyer ve bir yılını doldurmamış çalışan hariç herkes.
        foreach (DemoEmployee card in run.Cards.Values)
        {
            foreach (int year in new[] { run.Today.Year, run.Today.Year + 1 })
            {
                if (card.EmploymentType != "intern" && card.HireDate.AddYears(1) <= new DateOnly(year, 12, 31))
                {
                    await EnsureBalanceAsync(run, card.Key, year);
                }
            }
        }

        foreach (DemoLeave row in LeaveRows)
        {
            Guid id = await CreateLeaveAsync(run, row);
            switch (row.Outcome)
            {
                case "approved":
                    await LeaveActionAsync(run, row.Decider!, id, "approve", null);
                    break;
                case "rejected":
                    await LeaveActionAsync(run, row.Decider!, id, "reject", row.Reason);
                    break;
                case "cancelled":
                    await LeaveActionAsync(run, row.Decider!, id, "cancel", row.Reason);
                    break;
                case "revoked":
                    await LeaveActionAsync(run, row.Decider!, id, "approve", null);
                    await LeaveActionAsync(run, HrUser, id, "cancel", row.Reason);
                    break;
            }
        }
    }

    private static async Task LeaveActionAsync(Run run, string userKey, Guid id, string action, string? reason) =>
        await ActAsync(await run.AsAsync(userKey), "leave-requests", LeaveRequest, id, action, reason, run.Ct);

    /// <summary>Talebi çalışanın oturumuyla açar. Aralık iş gününe denk gelmiyorsa (hafta sonu, resmî tatil) önizlemeyle ileri kaydırılır.</summary>
    private static async Task<Guid> CreateLeaveAsync(Run run, DemoLeave row)
    {
        DemoApi api = await run.OwnAsync(row.Employee);
        Guid employeeId = run.Employees[row.Employee];
        DateOnly start = run.Day(row.Offset);
        if (row.Span > 0)
        {
            start = start.AddDays(((int)DayOfWeek.Monday - (int)start.DayOfWeek + 7) % 7);
        }

        DateOnly end = start;
        for (int attempt = 0; attempt < 14; attempt++)
        {
            end = start.AddDays(row.Span);
            if (end.Year != start.Year)
            {
                end = new DateOnly(start.Year, 12, 31); // talep tek takvim yılında kalır
            }

            JsonNode? preview = await api.PostAsync("/api/hr/leave-requests/preview", new
            {
                employeeId, leaveTypeKey = row.Type, startDate = Iso(start), endDate = Iso(end), halfDay = row.HalfDay,
            }, run.Ct);
            if (preview!["days"]!.GetValue<decimal>() > 0)
            {
                break;
            }

            start = start.AddDays(1);
        }

        if (row.Type == "Annual")
        {
            await EnsureBalanceAsync(run, row.Employee, start.Year);
        }

        return await api.CreateRecordAsync(LeaveRequest, new JsonObject
        {
            ["employeeId"] = employeeId.ToString(),
            ["leaveTypeKey"] = row.Type,
            ["startDate"] = Iso(start),
            ["endDate"] = Iso(end),
            ["halfDay"] = row.HalfDay,
            ["description"] = row.Description,
        }, run.Ct);
    }

    /// <summary>Yıllık izin hakkı (kıdeme göre 14 / 20 / 26 gün; bu yıla bir miktar devir). Aynı çalışan ve yıl için bir kez yazılır.</summary>
    private static async Task EnsureBalanceAsync(Run run, string employeeKey, int year)
    {
        if (!run.Balances.Add((employeeKey, year)))
        {
            return;
        }

        DemoEmployee card = run.Cards[employeeKey];
        int seniority = year - card.HireDate.Year;
        int entitled = seniority >= 15 ? 26 : seniority >= 5 ? 20 : 14;
        int carried = year == run.Today.Year && seniority >= 2 ? card.Key.Length * 3 % 5 : 0;
        DemoApi hr = await run.AsAsync(HrUser);
        await hr.CreateRecordAsync(LeaveBalance, new JsonObject
        {
            ["employeeId"] = run.Employees[employeeKey].ToString(),
            ["year"] = year,
            ["entitledDays"] = entitled,
            ["carriedOverDays"] = carried,
            ["notes"] = carried > 0 ? $"{year - 1} yılından {carried} gün devretti." : null,
        }, run.Ct);
    }

    // ---- Masraf beyanları ----

    /// <summary>Masraf satırı: tutar KDV dahildir; <see cref="VatRate"/> yüzde (yurt dışı fişinde 0).</summary>
    private sealed record DemoExpenseLine(int DaysAgo, string Type, string Description, decimal Amount, int VatRate);

    /// <summary>
    /// Masraf beyanı. <see cref="Creator"/> beyanı giren kullanıcı (çalışanın kendisi ya da onun adına amiri). <see cref="Outcome"/>: draft,
    /// submitted, approved, paid, rejected, returned (düzeltmeye iade), cancelled.
    /// </summary>
    private sealed record DemoClaim(
        string Employee, string Creator, string Title, string? Description, string Outcome, string? Decider, string? Reason, DemoExpenseLine[] Lines,
        string Currency = "TRY");

    private static readonly DemoClaim[] ClaimRows =
    [
        new("can", "can", "Ankara müşteri ziyareti (Anka Gıda)", "İki günlük ziyaret; sözleşme yenileme görüşmesi.", "paid", "ayse", "EFT-2026-1184",
        [
            new(41, "Flight", "İstanbul–Ankara gidiş dönüş uçak bileti", 3450.00m, 10),
            new(41, "Hotel", "Ankara, 1 gece konaklama", 2800.00m, 10),
            new(41, "Meal", "Akşam yemeği", 640.00m, 10),
            new(40, "Taxi", "Havalimanı – müşteri – otel", 780.00m, 20),
        ]),
        new("can", "can", "Bursa lojistik fuarı katılımı", "Fuar ziyareti ve iki müşteri görüşmesi.", "approved", "ayse", null,
        [
            new(12, "Fuel", "İstanbul–Bursa gidiş dönüş yakıt", 2150.00m, 20),
            new(12, "Parking", "Osmangazi Köprüsü ve otoyol geçişleri", 1385.00m, 20),
            new(12, "Hospitality", "Müşteri öğle yemeği (4 kişi)", 3600.00m, 10),
        ]),
        new("can", "can", "Kasım ayı müşteri ziyaretleri", null, "submitted", null, null,
        [
            new(9, "Fuel", "Şehir içi ziyaretler yakıt", 1420.00m, 20),
            new(7, "Parking", "Otopark (Levent, Maslak)", 360.00m, 20),
            new(4, "Meal", "Öğle yemeği", 380.00m, 10),
        ]),
        new("burak", "burak", "Gebze depo denetimi", "Aylık depo sayımı ve İSG denetimi.", "paid", "ayse", "EFT-2026-1102",
        [
            new(55, "Fuel", "Ataşehir–Gebze yakıt", 1450.00m, 20),
            new(55, "Parking", "Otoyol geçişi (HGS)", 240.00m, 20),
            new(55, "Meal", "Ekip öğle yemeği", 1620.00m, 10),
        ]),
        new("burak", "burak", "Depo sarf malzemeleri", "Acil ihtiyaç; nakit alındı.", "submitted", null, null,
        [
            new(3, "Office", "Etiket rulosu ve koli bandı", 1980.00m, 20),
            new(3, "Other", "İş eldiveni (20 çift)", 2750.00m, 20),
        ]),
        new("elif", "elif", "İzmir müşteri ziyareti", "Şikâyet yönetimi toplantısı.", "approved", "ayse", null,
        [
            new(21, "Flight", "İstanbul–İzmir gidiş dönüş uçak bileti", 2980.00m, 10),
            new(21, "Hotel", "İzmir, 1 gece konaklama", 3100.00m, 10),
            new(20, "Taxi", "Şehir içi ulaşım", 540.00m, 20),
            new(20, "Meal", "Yemek", 470.00m, 10),
        ]),
        new("elif", "elif", "Çağrı merkezi kulaklık alımı", null, "rejected", "ayse",
            "Donanım alımları masraf beyanıyla değil satın alma talebiyle yapılmalıdır.",
        [
            new(30, "Other", "Mikrofonlu kulaklık (2 adet)", 3780.00m, 20),
        ]),
        new("deniz", "deniz", "Mali mevzuat semineri (Ankara)", "Yeni e-belge düzenlemeleri eğitimi.", "paid", "ayse", "EFT-2026-0967",
        [
            new(70, "Flight", "İstanbul–Ankara gidiş dönüş uçak bileti", 3250.00m, 10),
            new(70, "Hotel", "Ankara, 2 gece konaklama", 5600.00m, 10),
            new(69, "Meal", "Yemek", 890.00m, 10),
            new(69, "Other", "Seminer katılım ücreti", 4800.00m, 20),
        ]),
        new("zeynep", "zeynep", "İK zirvesi katılımı", "Henüz tamamlanmadı; fişler bekleniyor.", "draft", null, null,
        [
            new(2, "PublicTransport", "Metro ve Marmaray", 180.00m, 10),
            new(2, "Meal", "Öğle yemeği", 540.00m, 10),
        ]),
        new("hasan", "burak", "İstanbul–Mersin seferi yol masrafları", "Konteyner teslimi; iki günlük sefer.", "paid", "ayse", "EFT-2026-1140",
        [
            new(34, "Fuel", "Motorin (2 dolum)", 18400.00m, 20),
            new(34, "Parking", "Otoyol ve köprü geçişleri", 2860.00m, 20),
            new(33, "Meal", "Yol yemekleri", 1150.00m, 10),
            new(33, "Hotel", "Mersin, 1 gece konaklama", 1400.00m, 10),
        ]),
        new("ibrahim", "burak", "Bulgaristan seferi (Kapıkule–Sofya)", "Yurt dışı fişleri; KDV yok.", "approved", "ayse", null,
        [
            new(18, "Fuel", "Motorin (Sofya)", 620.00m, 0),
            new(18, "Parking", "Otoyol vinyeti ve TIR parkı", 85.00m, 0),
            new(17, "Meal", "Yol yemekleri", 96.00m, 0),
        ], "EUR"),
        new("ramazan", "burak", "İstanbul–İzmir seferi yol masrafları", null, "submitted", null, null,
        [
            new(5, "Fuel", "Motorin", 9650.00m, 20),
            new(5, "Parking", "Otoyol ve Osmangazi Köprüsü", 2140.00m, 20),
            new(5, "Meal", "Yol yemeği", 420.00m, 10),
        ]),
        new("gizem", "zeynep", "Gümrük müdürlüğü evrak takibi", null, "cancelled", "zeynep", "Mükerrer beyan; masraf operasyon avansından karşılandı.",
        [
            new(25, "Taxi", "Ofis – Erenköy Gümrük Müdürlüğü", 460.00m, 20),
            new(25, "Parking", "Otopark", 150.00m, 20),
        ]),
        new("kerem", "zeynep", "Ambarlı liman operasyonu", "Konteyner muayenesine eşlik.", "returned", "burak", "Otopark fişi eksik; ekleyip yeniden gönderin.",
        [
            new(10, "Fuel", "Yakıt", 980.00m, 20),
            new(10, "Meal", "Öğle yemeği", 420.00m, 10),
            new(10, "Parking", "Liman otoparkı", 310.00m, 20),
        ]),
        new("murat", "burak", "Araç muayene ve egzoz ölçümü", "Çekici periyodik muayenesi.", "paid", "ayse", "EFT-2026-1071",
        [
            new(62, "Other", "Araç muayene ücreti", 3288.00m, 20),
            new(62, "Other", "Egzoz emisyon ölçümü", 460.00m, 20),
        ]),
        new("esra", "zeynep", "Müşteri ağırlama", "Yeni dönem fiyat görüşmesi.", "submitted", null, null,
        [
            new(6, "Hospitality", "Akşam yemeği (5 kişi)", 4840.00m, 10),
        ]),
    ];

    private static async Task SeedExpensesAsync(Run run)
    {
        foreach (DemoClaim row in ClaimRows)
        {
            DemoApi creator = await run.AsAsync(row.Creator);
            Guid claimId = await creator.CreateRecordAsync(ExpenseClaim, new JsonObject
            {
                ["employeeId"] = run.Employees[row.Employee].ToString(),
                ["title"] = row.Title,
                ["currency"] = row.Currency,
                ["description"] = row.Description,
            }, run.Ct);

            foreach (DemoExpenseLine line in row.Lines)
            {
                await creator.CreateRecordAsync(ExpenseLine, new JsonObject
                {
                    ["claimId"] = claimId.ToString(),
                    ["expenseDate"] = Iso(run.Day(-line.DaysAgo)),
                    ["expenseTypeKey"] = line.Type,
                    ["description"] = line.Description,
                    ["amount"] = line.Amount,
                    ["vatAmount"] = line.VatRate == 0 ? null : Math.Round(line.Amount * line.VatRate / (100 + line.VatRate), 2),
                }, run.Ct);
            }

            if (row.Outcome == "draft")
            {
                continue;
            }

            await ClaimActionAsync(run, row.Creator, claimId, "submit", null);
            switch (row.Outcome)
            {
                case "approved":
                    await ClaimActionAsync(run, row.Decider!, claimId, "approve", null);
                    break;
                case "paid":
                    // Ödemeyi mali işler işaretler; kendi beyanını işaretleyemez. Gerekçe alanı ödeme referansıdır.
                    await ClaimActionAsync(run, row.Decider!, claimId, "approve", null);
                    await ClaimActionAsync(run, row.Employee == "deniz" ? "ayse" : "deniz", claimId, "pay", row.Reason);
                    break;
                case "rejected":
                    await ClaimActionAsync(run, row.Decider!, claimId, "reject", row.Reason);
                    break;
                case "returned":
                    await ClaimActionAsync(run, row.Decider!, claimId, "return", row.Reason);
                    break;
                case "cancelled":
                    await ClaimActionAsync(run, row.Decider!, claimId, "cancel", row.Reason);
                    break;
            }
        }
    }

    private static async Task ClaimActionAsync(Run run, string userKey, Guid id, string action, string? reason) =>
        await ActAsync(await run.AsAsync(userKey), "expense-claims", ExpenseClaim, id, action, reason, run.Ct);
}
