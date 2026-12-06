using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Hr;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Hr;
using Modulix.Shared.Records;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0063 dilim 1: bordro. Mutlu yol (mevzuat şablonu, ücret kartları, dönem, çalışanları getir, izinden öner, hesap, kilit, CSV, kümülatif matrah),
/// doğrulama (kart/dönem tekilliği, gün toplamı, eksik kart, ay sırası, kilitli dönemin değişmezliği, gerekçe, taslak CSV), tenant izolasyonu
/// ve yetki (izinsiz 403, yalnız okuma, dışa aktarma izni, kendi kartı/satırı, T.C. sütunu, rol şablonları).
/// </summary>
public class HrPayrollTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Employees = "/api/records/hr.employee";
    private const string People = "/api/records/core.person";
    private const string Cards = "/api/records/hr.salary-card";
    private const string Sets = "/api/records/hr.payroll-parameter-set";
    private const string Periods = "/api/records/hr.payroll-period";
    private const string Lines = "/api/records/hr.payroll-line";
    private const string Items = "/api/records/hr.payroll-line-item";
    private const string Leaves = "/api/records/hr.leave-request";
    private const string Balances = "/api/records/hr.leave-balance";
    private const string Api = "/api/hr/payroll";
    private const string Bom = "﻿";

    [Fact]
    public async Task Payroll_flows_from_template_to_locked_period_csv_and_cumulative_base()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);

        var bora = await EmployeeAsync(admin, "Bora", "Asgari", null, "B-1", "10000000146");
        var ali = await EmployeeAsync(admin, "Ali", "Net", null, "A-1", null);
        await PostAsync(admin, Cards, Card(bora, "2026-01-01", "gross", 33030m));
        await PostAsync(admin, Cards, Card(ali, "2026-01-01", "net", 28075.50m));

        // Ali'nin onaylı yıllık (2 gün) ve ücretsiz (2 gün) izni vardır.
        await PostAsync(admin, Balances, new JsonObject { ["employeeId"] = ali.ToString(), ["year"] = 2026, ["entitledDays"] = 14 });
        await ApproveLeaveAsync(admin, ali, "Annual", "2026-01-19", "2026-01-20");
        await ApproveLeaveAsync(admin, ali, "Unpaid", "2026-01-12", "2026-01-13");

        var period = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        Assert.Equal("draft", Text(period, "status"));

        var fetch = await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/fetch-employees");
        Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
        var fetched = (await fetch.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, fetched["added"]!.GetValue<int>());
        var again = (await (await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/fetch-employees")).Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal((0, 2), (again["added"]!.GetValue<int>(), again["existing"]!.GetValue<int>()));

        var suggest = await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/suggest-leaves");
        Assert.Equal(HttpStatusCode.OK, suggest.StatusCode);
        var suggested = (await suggest.Content.ReadFromJsonAsync<JsonObject>())!["lines"]!.AsArray().Single(l => l!["employeeId"]!.GetValue<string>() == ali.ToString())!;
        Assert.Equal((2m, 2m, 27m), (suggested["paidLeaveDays"]!.GetValue<decimal>(), suggested["unpaidLeaveDays"]!.GetValue<decimal>(), suggested["workedDays"]!.GetValue<decimal>()));

        var calculation = await CalculationAsync(admin, period.Id);
        Assert.All(calculation["lines"]!.AsArray(), l => Assert.False(l!["cardMissing"]!.GetValue<bool>()));
        var boraLine = CalcLine(calculation, bora);
        Assert.Equal(28075.50m, boraLine["result"]!["netPay"]!.GetValue<decimal>());
        Assert.Equal(33030m, CalcLine(calculation, ali)["monthlyGross"]!.GetValue<decimal>());

        // Kilit: sonuçlar satırlara dondurulur; hesap artık dondurulmuş sonuçtan okunur.
        var current = await GetAsync(admin, $"{Periods}/{period.Id}");
        var lockResponse = await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/lock", new { version = current.Version });
        Assert.True(lockResponse.StatusCode == HttpStatusCode.OK, await lockResponse.Content.ReadAsStringAsync());
        Assert.Equal("locked", Text(await GetAsync(admin, $"{Periods}/{period.Id}"), "status"));
        var frozen = await CalculationAsync(admin, period.Id);
        Assert.True(frozen["frozen"]!.GetValue<bool>());
        Assert.Equal(28075.50m, CalcLine(frozen, bora)["result"]!["netPay"]!.GetValue<decimal>());

        // CSV: BOM, ';' ayırıcı, başlık + 2 satır, virgüllü ondalık.
        var csv = await admin.GetAsync($"{Api}/periods/{period.Id}/export.csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var bytes = await csv.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes)[1..];
        var rows = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, rows.Length);
        Assert.StartsWith("Çalışan;Sicil no;T.C. kimlik no;", rows[0]);
        var boraRow = rows.Single(r => r.StartsWith("Bora Asgari;", StringComparison.Ordinal));
        Assert.Contains("28075,5", boraRow);
        Assert.DoesNotContain('.', boraRow);

        // Kümülatif: ocak kilitli, şubat dönemi ocağın matrahını içerir.
        var feb = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 2));
        await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/fetch-employees");
        var janGv = boraLine["result"]!["gvBase"]!.GetValue<decimal>();
        var febLine = CalcLine(await CalculationAsync(admin, feb.Id), bora)["result"]!;
        Assert.Equal(janGv + febLine["gvBase"]!.GetValue<decimal>(), febLine["cumulativeGvBase"]!.GetValue<decimal>());
        Assert.True(febLine["cumulativeGvBase"]!.GetValue<decimal>() > febLine["gvBase"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Invalid_payroll_input_and_locked_period_changes_are_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);
        var bora = await EmployeeAsync(admin, "Bora", "Asgari", null, null, null);
        var cem = await EmployeeAsync(admin, "Cem", "Kartsız", null, null, null);
        var card = await PostAsync(admin, Cards, Card(bora, "2026-01-01", "gross", 33030m));

        // Aynı çalışan + başlangıç ikinci kart; ayın ilk günü olmayan mevzuat kaydı; aynı yıl/ay ikinci dönem.
        var duplicateCard = await ValidationProblemAsync(await admin.PostAsJsonAsync(Cards, new RecordWriteRequest(Card(bora, "2026-01-01", "net", 20000m))));
        Assert.True(duplicateCard.Errors.ContainsKey("effectiveFrom"));
        var jan = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        var duplicatePeriod = await ValidationProblemAsync(await admin.PostAsJsonAsync(Periods, new RecordWriteRequest(Period(s.CompanyId, 2026, 1))));
        Assert.True(duplicatePeriod.Errors.ContainsKey("month"));

        // Gün toplamı ayı (31) aşamaz.
        var over = await ValidationProblemAsync(await admin.PostAsJsonAsync(Lines, new RecordWriteRequest(Line(jan.Id, bora, 20m, 10m, 5m))));
        Assert.True(over.Errors.ContainsKey("workedDays"));

        // Kartsız çalışan: kilit 409 ve eksik çalışan listesi.
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/fetch-employees")).StatusCode);
        var missing = await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/lock", new { version = (await GetAsync(admin, $"{Periods}/{jan.Id}")).Version });
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        var problem = (await missing.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(cem.ToString(), problem["missingEmployees"]!.AsArray().Single()!["employeeId"]!.GetValue<string>());

        // Şubat yalnızca kartı olan çalışanla kilitlenir; ocak artık kilitlenemez (sonraki ay kilitli).
        var feb = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 2));
        var febLine = await PostAsync(admin, Lines, Line(feb.Id, bora, 28m, 0m, 0m));
        var febLock = await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/lock", new { version = (await GetAsync(admin, $"{Periods}/{feb.Id}")).Version });
        Assert.True(febLock.StatusCode == HttpStatusCode.OK, await febLock.Content.ReadAsStringAsync());
        var lateJan = await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/lock", new { version = (await GetAsync(admin, $"{Periods}/{jan.Id}")).Version });
        Assert.Equal(HttpStatusCode.Conflict, lateJan.StatusCode);

        // Kilitli dönemin satırı, kalemi ve kartı değişmez.
        var lockedLine = await GetAsync(admin, $"{Lines}/{febLine.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Lines}/{febLine.Id}",
            new RecordWriteRequest(new JsonObject { ["workedDays"] = 20m }, lockedLine.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Lines}/{febLine.Id}?version={lockedLine.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Items, new RecordWriteRequest(
            new JsonObject { ["lineId"] = febLine.Id.ToString(), ["kind"] = "addition", ["description"] = "Prim", ["amount"] = 100m }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(Lines, new RecordWriteRequest(Line(feb.Id, cem, 28m, 0m, 0m)))).StatusCode);
        var usedCard = await GetAsync(admin, $"{Cards}/{card.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await PostCommandAsync(admin, $"{Api}/salary-cards/{card.Id}/cancel",
            new { version = usedCard.Version, reason = "Hatalı" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Cards}/{card.Id}",
            new RecordWriteRequest(new JsonObject { ["amount"] = 40000m }, usedCard.Version))).StatusCode);

        // Taslak dönemin CSV'si yok; iptalde gerekçe zorunlu.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync($"{Api}/periods/{jan.Id}/export.csv")).StatusCode);
        var janNow = await GetAsync(admin, $"{Periods}/{jan.Id}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/cancel", new { version = janNow.Version, reason = " " })).StatusCode);
        var cancelled = await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/cancel", new { version = janNow.Version, reason = "Yanlış dönem" });
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal("cancelled", Text(await GetAsync(admin, $"{Periods}/{jan.Id}"), "status"));
    }

    [Fact]
    public async Task Another_tenants_payroll_is_out_of_reach()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await CreateParameterSetAsync(adminA);
        var emp = await EmployeeAsync(adminA, "Bora", "Asgari", null, null, null);
        var card = await PostAsync(adminA, Cards, Card(emp, "2026-01-01", "gross", 33030m));
        var period = await PostAsync(adminA, Periods, Period(a.CompanyId, 2026, 1));
        await PostCommandAsync(adminA, $"{Api}/periods/{period.Id}/fetch-employees");
        var line = (await ListAsync(adminA, Lines, $"periodId={period.Id}")).Single();
        var lockedVersion = (await GetAsync(adminA, $"{Periods}/{period.Id}")).Version;
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(adminA, $"{Api}/periods/{period.Id}/lock", new { version = lockedVersion })).StatusCode);

        Assert.Empty(await ListAsync(adminB, Cards, null));
        Assert.Empty(await ListAsync(adminB, Periods, null));
        Assert.Empty(await ListAsync(adminB, Lines, null));
        Assert.Empty(await ListAsync(adminB, Sets, null));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Cards}/{card.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Periods}/{period.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Lines}/{line.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Api}/periods/{period.Id}/calculation")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Api}/periods/{period.Id}/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(adminB, $"{Api}/periods/{period.Id}/lock", new { version = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(adminB, $"{Api}/periods/{period.Id}/fetch-employees")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(adminB, $"{Api}/periods/{period.Id}/suggest-leaves")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(adminB, $"{Api}/periods/{period.Id}/cancel", new { version = 1, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(adminB, $"{Api}/salary-cards/{card.Id}/cancel", new { version = 1, reason = "x" })).StatusCode);

        // B, A'nın çalışanına kart ya da A'nın dönemine satır açamaz.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await adminB.PostAsJsonAsync(Cards, new RecordWriteRequest(Card(emp, "2026-02-01", "gross", 1000m)))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await adminB.PostAsJsonAsync(Lines, new RecordWriteRequest(Line(period.Id, emp, 1m, 0m, 0m)))).StatusCode);
    }

    [Fact]
    public async Task Payroll_permissions_and_segregation_of_duties_are_enforced()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);
        var selfUser = await factory.CreateUserAsync(await TenantAsync(s));
        var reader = await factory.CreateUserAsync(await TenantAsync(s));
        var noExport = await factory.CreateUserAsync(await TenantAsync(s));
        var noPayroll = await factory.CreateUserAsync(await TenantAsync(s));
        var specialist = await factory.CreateUserAsync(await TenantAsync(s));
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollView, PayrollManage, PayrollExport], Scope.All, selfUser, specialist);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollView], Scope.All, reader);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollView, PayrollManage], Scope.All, noExport);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, EmployeesPersonal], Scope.All, noPayroll);
        foreach (var user in new[] { selfUser, reader, noExport, noPayroll, specialist })
        {
            await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(user.Id, s.TenantId), s.CompanyId);
        }

        var bora = await EmployeeAsync(admin, "Bora", "Asgari", null, "B-1", "10000000146");
        var selin = await EmployeeAsync(admin, "Selin", "Kendi", selfUser.Id, "S-1", null);
        var boraCard = await PostAsync(admin, Cards, Card(bora, "2026-01-01", "gross", 33030m));
        var selinCard = await PostAsync(admin, Cards, Card(selin, "2026-01-01", "gross", 40000m));
        var period = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/fetch-employees");
        var lines = await ListAsync(admin, Lines, $"periodId={period.Id}");
        var selinLine = lines.Single(l => Text(l, "employeeId") == selin.ToString());
        var periodVersion = (await GetAsync(admin, $"{Periods}/{period.Id}")).Version;

        // Bordro izni olmayan kullanıcı hiçbir bordro ucuna erişemez.
        using var none = await LoginAsync(noPayroll);
        foreach (var url in new[] { Cards, Periods, Lines, Items, Sets })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(url)).StatusCode);
        }

        Assert.Contains((await none.GetAsync($"{Periods}/{period.Id}")).StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Api}/periods/{period.Id}/calculation")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Api}/periods/{period.Id}/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(none, $"{Api}/periods/{period.Id}/lock", new { version = periodVersion })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(none, $"{Api}/periods/{period.Id}/fetch-employees")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(none, $"{Api}/parameter-sets/template/preview", new { year = 2026 })).StatusCode);

        // Yalnız okuyan kullanıcı görür ama yazamaz.
        using var read = await LoginAsync(reader);
        Assert.Equal(HttpStatusCode.OK, (await read.GetAsync(Cards)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await read.GetAsync($"{Api}/periods/{period.Id}/calculation")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await read.PostAsJsonAsync(Cards, new RecordWriteRequest(Card(bora, "2026-03-01", "gross", 50000m)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await read.PostAsJsonAsync(Periods, new RecordWriteRequest(Period(s.CompanyId, 2026, 5)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await read.PostAsJsonAsync(Lines, new RecordWriteRequest(Line(period.Id, bora, 1m, 0m, 0m)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(read, $"{Api}/periods/{period.Id}/lock", new { version = periodVersion })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(read, $"{Api}/periods/{period.Id}/fetch-employees")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(read, $"{Api}/salary-cards/{boraCard.Id}/cancel", new { version = boraCard.Version, reason = "x" })).StatusCode);

        // Kendi kartına bağlı kullanıcı kendi kartını ve satırını yazamaz, kendi satırı olan dönemi kilitleyemez.
        using var self = await LoginAsync(selfUser);
        Assert.Equal(HttpStatusCode.Forbidden, (await self.PostAsJsonAsync(Cards, new RecordWriteRequest(Card(selin, "2026-02-01", "gross", 90000m)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await self.PutAsJsonAsync($"{Cards}/{selinCard.Id}",
            new RecordWriteRequest(new JsonObject { ["amount"] = 90000m }, selinCard.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(self, $"{Api}/salary-cards/{selinCard.Id}/cancel", new { version = selinCard.Version, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await self.PutAsJsonAsync($"{Lines}/{selinLine.Id}",
            new RecordWriteRequest(new JsonObject { ["overtimeHours"] = 50m }, selinLine.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await self.PostAsJsonAsync(Items, new RecordWriteRequest(
            new JsonObject { ["lineId"] = selinLine.Id.ToString(), ["kind"] = "addition", ["description"] = "Prim", ["amount"] = 1000m }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCommandAsync(self, $"{Api}/periods/{period.Id}/lock", new { version = periodVersion })).StatusCode);
        var selfFetch = (await (await PostCommandAsync(self, $"{Api}/periods/{period.Id}/fetch-employees")).Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(0, selfFetch["added"]!.GetValue<int>());

        // Dışa aktarma izni olmayan CSV alamaz; kilit sonrası.
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/lock", new { version = periodVersion })).StatusCode);
        using var nx = await LoginAsync(noExport);
        Assert.Equal(HttpStatusCode.Forbidden, (await nx.GetAsync($"{Api}/periods/{period.Id}/export.csv")).StatusCode);

        // T.C. sütunu: özlük izni olan dolu, olmayan boş.
        var withNationalId = await CsvRowsAsync(admin, period.Id);
        var withoutNationalId = await CsvRowsAsync(await LoginAsync(specialist), period.Id);
        Assert.Contains("10000000146", withNationalId.Single(r => r.StartsWith("Bora Asgari;", StringComparison.Ordinal)).Split(';')[2]);
        Assert.Equal(string.Empty, withoutNationalId.Single(r => r.StartsWith("Bora Asgari;", StringComparison.Ordinal)).Split(';')[2]);
    }

    [Fact]
    public async Task Suggested_leave_days_are_calendar_days_and_sum_to_the_employed_days()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var emp = await EmployeeAsync(admin, "Ece", "Takvim", null, null, null);

        // Cuma-Pazartesi ücretsiz izin: hafta sonu dahil 4 takvim günü (iş günü olarak 2).
        await ApproveLeaveAsync(admin, emp, "Unpaid", "2026-01-16", "2026-01-19");
        var period = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/fetch-employees");
        var suggested = (await (await PostCommandAsync(admin, $"{Api}/periods/{period.Id}/suggest-leaves")).Content.ReadFromJsonAsync<JsonObject>())!["lines"]!.AsArray().Single()!;
        Assert.Equal((0m, 4m, 27m), (suggested["paidLeaveDays"]!.GetValue<decimal>(), suggested["unpaidLeaveDays"]!.GetValue<decimal>(), suggested["workedDays"]!.GetValue<decimal>()));
        Assert.Equal(31m, suggested["paidLeaveDays"]!.GetValue<decimal>() + suggested["unpaidLeaveDays"]!.GetValue<decimal>() + suggested["workedDays"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Locked_period_cannot_be_cancelled_while_a_later_month_is_locked_and_keeps_frozen_results()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);
        var bora = await EmployeeAsync(admin, "Bora", "Asgari", null, null, null);
        await PostAsync(admin, Cards, Card(bora, "2026-01-01", "gross", 33030m));
        var jan = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        var feb = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 2));
        foreach (var p in new[] { jan, feb })
        {
            await PostCommandAsync(admin, $"{Api}/periods/{p.Id}/fetch-employees");
        }

        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/lock", new { version = (await GetAsync(admin, $"{Periods}/{jan.Id}")).Version })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/lock", new { version = (await GetAsync(admin, $"{Periods}/{feb.Id}")).Version })).StatusCode);

        // Şubat kilitliyken ocak iptal edilemez; önce şubat iptal edilir.
        var blocked = await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/cancel", new { version = (await GetAsync(admin, $"{Periods}/{jan.Id}")).Version, reason = "Hatalı" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("locked", Text(await GetAsync(admin, $"{Periods}/{jan.Id}"), "status"));
        var febCancel = await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/cancel", new { version = (await GetAsync(admin, $"{Periods}/{feb.Id}")).Version, reason = "Hatalı" });
        Assert.Equal(HttpStatusCode.OK, febCancel.StatusCode);

        // İptal edilmiş ama kilitlenmiş dönemde dondurulmuş sonuç gösterilir.
        var febView = await CalculationAsync(admin, feb.Id);
        Assert.True(febView["frozen"]!.GetValue<bool>());
        Assert.NotNull(CalcLine(febView, bora)["result"]);

        var janCancel = await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/cancel", new { version = (await GetAsync(admin, $"{Periods}/{jan.Id}")).Version, reason = "Hatalı" });
        Assert.Equal(HttpStatusCode.OK, janCancel.StatusCode);
        Assert.True((await CalculationAsync(admin, jan.Id))["frozen"]!.GetValue<bool>());

        // Taslak dönemin iptali serbesttir ve canlı hesap kalır.
        var mar = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 3));
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{mar.Id}/cancel", new { version = mar.Version, reason = "Vazgeçildi" })).StatusCode);
        Assert.False((await CalculationAsync(admin, mar.Id))["frozen"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Company_scoped_payroll_user_cannot_reach_another_companys_payroll_or_cumulative_base()
    {
        var s = await SetUpAsync();
        var tenant = tenants[s.TenantId];
        var companyB = await factory.CreateCompanyAsync(s.TenantId, "İkinci Şirket");
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);

        var clerk = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollView, PayrollManage, PayrollExport], Scope.All, clerk);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(clerk.Id, s.TenantId), s.CompanyId);

        var bora = await EmployeeAsync(admin, "Bora", "Asgari", null, null, null);
        await PostAsync(admin, Cards, Card(bora, "2026-01-01", "gross", 33030m));

        // B şirketi ocak dönemi kilitli; A şirketi şubat dönemi taslak.
        var periodB = await PostAsync(admin, Periods, Period(companyB.Id, 2026, 1));
        await PostCommandAsync(admin, $"{Api}/periods/{periodB.Id}/fetch-employees");
        var lineB = (await ListAsync(admin, Lines, $"periodId={periodB.Id}")).Single();
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{periodB.Id}/lock", new { version = periodB.Version })).StatusCode);
        var periodA = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 2));
        await PostCommandAsync(admin, $"{Api}/periods/{periodA.Id}/fetch-employees");

        using var scoped = await LoginAsync(clerk);
        Assert.DoesNotContain(await ListAsync(scoped, Periods, null), p => Text(p, "companyId") == companyB.Id.ToString());
        Assert.DoesNotContain(await ListAsync(scoped, Lines, null), l => l.Id == lineB.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await scoped.GetAsync($"{Periods}/{periodB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await scoped.GetAsync($"{Lines}/{lineB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await scoped.GetAsync($"{Api}/periods/{periodB.Id}/calculation")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await scoped.GetAsync($"{Api}/periods/{periodB.Id}/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(scoped, $"{Api}/periods/{periodB.Id}/fetch-employees")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostCommandAsync(scoped, $"{Api}/periods/{periodB.Id}/cancel", new { version = 1, reason = "x" })).StatusCode);
        // Kapsam dışı şirketin taslak dönemindeki satıra kalem eklenemez (hiçbir şey yazılmaz).
        var draftB = await PostAsync(admin, Periods, Period(companyB.Id, 2026, 3));
        await PostCommandAsync(admin, $"{Api}/periods/{draftB.Id}/fetch-employees");
        var draftLineB = (await ListAsync(admin, Lines, $"periodId={draftB.Id}")).Single();
        var foreignItem = await scoped.PostAsJsonAsync(Items, new RecordWriteRequest(
            new JsonObject { ["lineId"] = draftLineB.Id.ToString(), ["kind"] = "addition", ["description"] = "Prim", ["amount"] = 1m }));
        Assert.NotEqual(HttpStatusCode.Created, foreignItem.StatusCode);
        Assert.Empty(await ListAsync(admin, Items, $"lineId={draftLineB.Id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await scoped.PutAsJsonAsync($"{Lines}/{draftLineB.Id}",
            new RecordWriteRequest(new JsonObject { ["workedDays"] = 1m }, draftLineB.Version))).StatusCode);

        // Kümülatif matrah B şirketinin kilitli ocak satırını saymaz.
        var febResult = CalcLine(await CalculationAsync(scoped, periodA.Id), bora)["result"]!;
        Assert.Equal(febResult["gvBase"]!.GetValue<decimal>(), febResult["cumulativeGvBase"]!.GetValue<decimal>());
    }

    [Fact]
    public void Only_the_payroll_specialist_role_template_carries_payroll_permissions()
    {
        var templates = ((IModule)new HrModule()).RoleTemplates;
        var payroll = new[] { PayrollView, PayrollManage, PayrollExport };
        var holders = templates.Where(t => t.Permissions.Any(payroll.Contains)).Select(t => t.Key).ToList();
        Assert.Equal(["hr.payroll-specialist"], holders);
    }

    [Fact]
    public async Task Employee_downloads_only_own_locked_payslip_and_payroll_officer_gets_payslips_with_audit()
    {
        var s = await SetUpAsync();
        var tenant = tenants[s.TenantId];
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);

        var bora = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollOwnPayslips], Scope.Own, bora);
        var boraEmployee = await EmployeeAsync(admin, "Bora", "Asgari", bora.Id, "B-1", "10000000146");
        var aliEmployee = await EmployeeAsync(admin, "Ali", "Net", null, "A-1", null);
        await PostAsync(admin, Cards, Card(boraEmployee, "2026-01-01", "gross", 33030m));
        await PostAsync(admin, Cards, Card(aliEmployee, "2026-01-01", "gross", 40000m));

        var jan = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/fetch-employees");
        var janLines = await ListAsync(admin, Lines, $"periodId={jan.Id}");
        var boraJan = janLines.Single(l => Text(l, "employeeId") == boraEmployee.ToString());
        var aliJan = janLines.Single(l => Text(l, "employeeId") == aliEmployee.ToString());

        // Taslak dönemde: kendi listesi boş, pusula 404; yetkili için 409.
        using var own = await LoginAsync(bora);
        Assert.Empty((await own.GetFromJsonAsync<JsonArray>($"{Api}/my-payslips"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Api}/my-payslips/{boraJan.Id}.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync($"{Api}/lines/{boraJan.Id}/payslip.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync($"{Api}/periods/{jan.Id}/payslips.pdf")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{jan.Id}/lock", new { version = jan.Version })).StatusCode);

        var mine = (await own.GetFromJsonAsync<JsonArray>($"{Api}/my-payslips"))!;
        var row = Assert.Single(mine)!;
        Assert.Equal((2026, 1, boraJan.Id.ToString()), (row["year"]!.GetValue<int>(), row["month"]!.GetValue<int>(), row["lineId"]!.GetValue<string>()));
        var pdf = await own.GetAsync($"{Api}/my-payslips/{boraJan.Id}.pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        Assert.Equal("%PDF", Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..4]));

        // Başkasının satırı ve olmayan satır aynı 404'tür; kendi pusulam yolu yetkili ucunu açmaz.
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Api}/my-payslips/{aliJan.Id}.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Api}/my-payslips/{Guid.NewGuid()}.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"{Api}/lines/{boraJan.Id}/payslip.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await own.GetAsync($"{Api}/periods/{jan.Id}/payslips.pdf")).StatusCode);

        // Şubat: kilitlenip iptal edilen dönem listede yok ve çalışan için 404; yetkili için pusula "İPTAL" başlığıyla gelir.
        var feb = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 2));
        await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/fetch-employees");
        var boraFeb = (await ListAsync(admin, Lines, $"periodId={feb.Id}")).Single(l => Text(l, "employeeId") == boraEmployee.ToString());
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/lock", new { version = feb.Version })).StatusCode);
        Assert.Equal(2, (await own.GetFromJsonAsync<JsonArray>($"{Api}/my-payslips"))!.Count);
        var febVersion = (await GetAsync(admin, $"{Periods}/{feb.Id}")).Version;
        Assert.Equal(HttpStatusCode.OK, (await PostCommandAsync(admin, $"{Api}/periods/{feb.Id}/cancel", new { version = febVersion, reason = "Hatalı" })).StatusCode);
        Assert.Single((await own.GetFromJsonAsync<JsonArray>($"{Api}/my-payslips"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Api}/my-payslips/{boraFeb.Id}.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Api}/lines/{boraFeb.Id}/payslip.pdf")).StatusCode);

        // Yetkili: satır ve toplu PDF.
        var linePdf = await admin.GetAsync($"{Api}/lines/{boraJan.Id}/payslip.pdf");
        Assert.Equal(HttpStatusCode.OK, linePdf.StatusCode);
        Assert.Equal("%PDF", Encoding.ASCII.GetString((await linePdf.Content.ReadAsByteArrayAsync())[..4]));
        var bulk = await admin.GetAsync($"{Api}/periods/{jan.Id}/payslips.pdf");
        Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
        Assert.Equal("application/pdf", bulk.Content.Headers.ContentType!.MediaType);

        // Denetim: kendi indirme (1) + yetkili satır (2) + toplu (1) = en az 4 dışa aktarma kaydı; tutar yazılmaz.
        var audit = (await admin.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=hr.payroll-line&pageSize=50"))!;
        var exported = audit.Items.Where(i => i.Action == AuditOperation.Exported).ToList();
        Assert.True(exported.Count >= 4, $"Dışa aktarma kaydı sayısı: {exported.Count}");
        Assert.DoesNotContain(exported, e => e.Changes.Any(c => $"{c.Old}{c.New}".Contains("28075", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Payslip_endpoints_require_the_right_permissions_and_company_scope()
    {
        var s = await SetUpAsync();
        var tenant = tenants[s.TenantId];
        var companyB = await factory.CreateCompanyAsync(s.TenantId, "İkinci Şirket");
        using var admin = await LoginAsync(s.Admin);
        await CreateParameterSetAsync(admin);
        var bora = await EmployeeAsync(admin, "Bora", "Asgari", null, null, null);
        await PostAsync(admin, Cards, Card(bora, "2026-01-01", "gross", 33030m));

        var periodA = await PostAsync(admin, Periods, Period(s.CompanyId, 2026, 1));
        await PostCommandAsync(admin, $"{Api}/periods/{periodA.Id}/fetch-employees");
        var lineA = (await ListAsync(admin, Lines, $"periodId={periodA.Id}")).Single();
        await PostCommandAsync(admin, $"{Api}/periods/{periodA.Id}/lock", new { version = periodA.Version });
        var periodB = await PostAsync(admin, Periods, Period(companyB.Id, 2026, 1));
        await PostCommandAsync(admin, $"{Api}/periods/{periodB.Id}/fetch-employees");
        var lineB = (await ListAsync(admin, Lines, $"periodId={periodB.Id}")).Single();
        await PostCommandAsync(admin, $"{Api}/periods/{periodB.Id}/lock", new { version = periodB.Version });

        // Yalnız görüntüleme: satır PDF'i 200, toplu PDF (dışa aktarma izni yok) 403; şirket kapsamı dışındaki satır 404.
        var viewer = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollView], Scope.All, viewer);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(viewer.Id, s.TenantId), s.CompanyId);
        using var viewerClient = await LoginAsync(viewer);
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync($"{Api}/lines/{lineA.Id}/payslip.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.GetAsync($"{Api}/periods/{periodA.Id}/payslips.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewerClient.GetAsync($"{Api}/lines/{lineB.Id}/payslip.pdf")).StatusCode);

        // Dışa aktarma var, görüntüleme yok: ücret içerdiği için toplu PDF 403; satır PDF'i de 403.
        var exporter = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead, PayrollExport], Scope.All, exporter);
        using var exporterClient = await LoginAsync(exporter);
        Assert.Equal(HttpStatusCode.Forbidden, (await exporterClient.GetAsync($"{Api}/periods/{periodA.Id}/payslips.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await exporterClient.GetAsync($"{Api}/lines/{lineA.Id}/payslip.pdf")).StatusCode);

        // Hiçbir bordro izni olmayan (yalnız personel rolü gibi): kendi pusulam uçları da 403.
        var nobody = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(s.TenantId, [EmployeesRead], Scope.Own, nobody);
        using var nobodyClient = await LoginAsync(nobody);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobodyClient.GetAsync($"{Api}/my-payslips")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobodyClient.GetAsync($"{Api}/my-payslips/{lineA.Id}.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobodyClient.GetAsync($"{Api}/lines/{lineA.Id}/payslip.pdf")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_payslips_are_not_found()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        await CreateParameterSetAsync(adminA);
        var userA = await factory.CreateUserAsync(tenants[a.TenantId]);
        await factory.CreateRoleAsync(a.TenantId, [EmployeesRead, PayrollOwnPayslips], Scope.Own, userA);
        var employeeA = await EmployeeAsync(adminA, "Bora", "Asgari", userA.Id, null, null);
        await PostAsync(adminA, Cards, Card(employeeA, "2026-01-01", "gross", 33030m));
        var period = await PostAsync(adminA, Periods, Period(a.CompanyId, 2026, 1));
        await PostCommandAsync(adminA, $"{Api}/periods/{period.Id}/fetch-employees");
        var line = (await ListAsync(adminA, Lines, $"periodId={period.Id}")).Single();
        await PostCommandAsync(adminA, $"{Api}/periods/{period.Id}/lock", new { version = period.Version });

        using var adminB = await LoginAsync(b.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Api}/lines/{line.Id}/payslip.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Api}/periods/{period.Id}/payslips.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Api}/my-payslips/{line.Id}.pdf")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<JsonArray>($"{Api}/my-payslips"))!);

        // A tenant'ının çalışanı kendi pusulasını görür (karşı kontrol).
        using var ownA = await LoginAsync(userA);
        Assert.Equal(HttpStatusCode.OK, (await ownA.GetAsync($"{Api}/my-payslips/{line.Id}.pdf")).StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, Guid CompanyId, ModulixUser Admin);

    private readonly Dictionary<Guid, Tenant> tenants = [];

    private Task<Tenant> TenantAsync(Setup s) => Task.FromResult(tenants[s.TenantId]);

    /// <summary>Hr modülü açık tenant, varsayılan şirket ve yönetici (sistem rolü: bütün izinler, bütün şirketler).</summary>
    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        tenants[tenant.Id] = tenant;
        await factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, company.Id, admin);
    }

    private async Task CreateParameterSetAsync(HttpClient client)
    {
        var preview = await PostCommandAsync(client, $"{Api}/parameter-sets/template/preview", new { year = 2026 });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var values = (JsonObject)(await preview.Content.ReadFromJsonAsync<JsonObject>())!["values"]!.DeepClone();
        Assert.Equal(33030m, values["minWageGross"]!.GetValue<decimal>());
        await PostAsync(client, Sets, values);
    }

    private async Task<Guid> EmployeeAsync(HttpClient client, string first, string last, Guid? userId, string? number, string? nationalId)
    {
        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = first, ["lastName"] = last });
        return (await PostAsync(client, Employees, new JsonObject
        {
            ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01", ["userId"] = userId?.ToString(),
            ["employeeNumber"] = number, ["nationalId"] = nationalId,
        })).Id;
    }

    private async Task ApproveLeaveAsync(HttpClient client, Guid employeeId, string type, string start, string end)
    {
        var request = await PostAsync(client, Leaves, new JsonObject
        {
            ["employeeId"] = employeeId.ToString(), ["leaveTypeKey"] = type, ["startDate"] = start, ["endDate"] = end,
        });
        var response = await client.PostAsJsonAsync($"/api/hr/leave-requests/{request.Id}/actions", new RunHrActionRequest("approve", request.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static JsonObject Card(Guid employeeId, string from, string kind, decimal amount) => new()
    {
        ["employeeId"] = employeeId.ToString(), ["effectiveFrom"] = from, ["kind"] = kind, ["amount"] = amount, ["currency"] = "TRY",
    };

    private static JsonObject Period(Guid companyId, int year, int month) =>
        new() { ["companyId"] = companyId.ToString(), ["year"] = year, ["month"] = month };

    private static JsonObject Line(Guid periodId, Guid employeeId, decimal worked, decimal paid, decimal unpaid) => new()
    {
        ["periodId"] = periodId.ToString(), ["employeeId"] = employeeId.ToString(), ["workedDays"] = worked, ["paidLeaveDays"] = paid,
        ["unpaidLeaveDays"] = unpaid, ["overtimeHours"] = 0m,
    };

    private static JsonNode CalcLine(JsonObject calculation, Guid employeeId) =>
        calculation["lines"]!.AsArray().Single(l => l!["employeeId"]!.GetValue<string>() == employeeId.ToString())!;

    private static async Task<JsonObject> CalculationAsync(HttpClient client, Guid periodId)
    {
        var response = await client.GetAsync($"{Api}/periods/{periodId}/calculation");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<string[]> CsvRowsAsync(HttpClient client, Guid periodId)
    {
        var response = await client.GetAsync($"{Api}/periods/{periodId}/export.csv");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync()).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    private static Task<HttpResponseMessage> PostCommandAsync(HttpClient client, string url, object? body = null) =>
        client.PostAsJsonAsync(url, body ?? new { });

    private static string? Text(RecordResponse record, string field) => record.Values[field]?.GetValue<string>();

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, string url, string? query) =>
        (await client.GetFromJsonAsync<RecordPageResponse>(query is null ? url : $"{url}?{query}"))!.Items;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
