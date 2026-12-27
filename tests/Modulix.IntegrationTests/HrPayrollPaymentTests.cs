using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Records;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Hr.Domain;
using Modulix.Shared.Accounting;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Hr;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0063 dilim 4: dönem maaş ödemesi. Mutlu yol (ödeme fişi 335 / banka ya da kasa, eksik fişleri üretme, geri alma ve yeniden ödeme, banka listesi),
/// doğrulama ve çakışmalar, atlama koşulları, eşzamanlılık, tenant ve şirket izolasyonu, yetki, salt okunur lisans ve denetim kaydı.
/// </summary>
public class HrPayrollPaymentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Employees = "/api/records/hr.employee";
    private const string People = "/api/records/core.person";
    private const string Cards = "/api/records/hr.salary-card";
    private const string Sets = "/api/records/hr.payroll-parameter-set";
    private const string Periods = "/api/records/hr.payroll-period";
    private const string Lines = "/api/records/hr.payroll-line";
    private const string Items = "/api/records/hr.payroll-line-item";
    private const string Api = "/api/hr/payroll";
    private const string AutoPost = "accounting.journal.auto-post";
    private const string Iban = "TR330006100519786457841326";
    private const decimal Net = 28075.50m;
    private static readonly DateOnly PayDay = new(2026, 2, 5);

    private sealed record Setup(Guid TenantId, Guid CompanyId, ModulixUser Admin);

    private readonly Dictionary<Guid, Tenant> tenants = [];

    [Fact]
    public async Task Paying_posts_the_payment_entry_and_undoing_reverses_it_so_it_can_be_paid_again()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);

        var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank");
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        Assert.Equal("posted", await JournalStatusAsync(paid));

        var entry = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);
        Assert.Equal((PayDay, s.CompanyId), (entry.EntryDate, entry.CompanyId));
        var codes = await LedgerCodesAsync(s);
        Assert.Equal(Net, entry.Lines.Where(l => codes[l.LedgerAccountId] == "335").Sum(l => l.Debit));
        Assert.Equal(Net, entry.Lines.Where(l => codes[l.LedgerAccountId] == "102").Sum(l => l.Credit));
        Assert.Equal((Net, Net), (entry.TotalDebit, entry.TotalCredit));

        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("locked", (DateOnly?)PayDay, "bank", true), (status.Status, status.PaidOn, status.Method, status.AccountingAvailable));
        Assert.False(string.IsNullOrEmpty(status.Accrual!.Number));
        Assert.Equal(entry.Number, status.Payment!.Number);
        Assert.False(status.CanGenerate);

        // Ödenmiş dönem iptal edilemez; tahakkuk fişi de ters kayıtlanmaz.
        var blocked = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = await VersionAsync(admin, period.Id), reason = "Hata" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(2, (await EntriesAsync(s)).Count);

        var undo = await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Yanlış tarih");
        Assert.True(undo.StatusCode == HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        Assert.Equal("posted", await JournalStatusAsync(undo));
        var after = await StatusAsync(admin, period.Id);
        Assert.Null(after.PaidOn);
        Assert.Null(after.Method);
        Assert.Null(after.Payment);
        Assert.Contains(await EntriesAsync(s), e => e.ReversalOfId == entry.Id);
        Assert.Equal("Yanlış tarih", await UndoReasonAsync(admin, period.Id));

        var again = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "cash");
        Assert.True(again.StatusCode == HttpStatusCode.OK, await again.Content.ReadAsStringAsync());
        Assert.Null(await UndoReasonAsync(admin, period.Id));
        var cash = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);
        codes = await LedgerCodesAsync(s);
        Assert.Equal(Net, cash.Lines.Where(l => codes[l.LedgerAccountId] == "100").Sum(l => l.Credit));

        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "İptal edilecek")).StatusCode);
        var cancel = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = await VersionAsync(admin, period.Id), reason = "Hata" });
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        Assert.DoesNotContain(await EntriesAsync(s), e => e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null);
    }

    [Fact]
    public async Task Missing_entries_are_generated_once_and_in_order()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: false);
        var period = await LockedPeriodAsync(admin, s);
        var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank");
        Assert.Equal("skipped", await JournalStatusAsync(paid));
        Assert.Empty(await EntriesAsync(s));

        // Koşul sürerken "skipped" ve nedeni döner.
        var skipped = await GenerateAsync(admin, period.Id);
        Assert.Equal(("skipped", "skipped"), (skipped.Accrual.Status, Assert.Single(skipped.Payments).Status));
        Assert.False(string.IsNullOrEmpty(skipped.Accrual.Reason));

        await SetSettingAsync(admin, AutoPost, "true");
        Assert.True((await StatusAsync(admin, period.Id)).CanGenerate);
        var responses = await Task.WhenAll(
            admin.PostAsync($"{Api}/periods/{period.Id}/journal", null), admin.PostAsync($"{Api}/periods/{period.Id}/journal", null));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(2, (await EntriesAsync(s)).Count);
        long version = await VersionAsync(admin, period.Id);
        var first = await GenerateAsync(admin, period.Id);
        var second = await GenerateAsync(admin, period.Id);
        Assert.Equal(("posted", "posted"), (first.Accrual.Status, Assert.Single(first.Payments).Status));
        Assert.Equal(first.Accrual, second.Accrual);
        Assert.Equal(first.Payments, second.Payments);
        // Yeni fiş yazılmayan çağrı dönemin sürümünü artırmaz.
        Assert.Equal(version, await VersionAsync(admin, period.Id));

        var entries = await EntriesAsync(s);
        Assert.Equal(2, entries.Count);
        Assert.Equal(new DateOnly(2026, 1, 31), entries.Single(e => e.Source == JournalEntry.Sources.Payroll).EntryDate);
        Assert.Equal(PayDay, entries.Single(e => e.Source == JournalEntry.Sources.PayrollPayment).EntryDate);

        // Sonradan üretilen tahakkuk fişi dengelidir ve borcu brüt + işveren paylarına eşittir.
        var accrual = entries.Single(e => e.Source == JournalEntry.Sources.Payroll);
        var line = Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Lines}?periodId={period.Id}"))!.Items);
        decimal cost = Value(line, "totalGross") + Value(line, "sgkEmployer") + Value(line, "unemploymentEmployer");
        Assert.Equal((cost, cost), (accrual.Lines.Sum(l => l.Debit), accrual.Lines.Sum(l => l.Credit)));
        Assert.False((await StatusAsync(admin, period.Id)).CanGenerate);
    }

    [Fact]
    public async Task Concurrent_payments_produce_a_single_result()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);
        long version = await VersionAsync(admin, period.Id);

        var responses = await Task.WhenAll(PayAsync(admin, period.Id, version, PayDay, "bank"), PayAsync(admin, period.Id, version, PayDay, "cash"));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Single(await EntriesAsync(s), e => e.Source == JournalEntry.Sources.PayrollPayment);
    }

    [Fact]
    public async Task The_bank_list_has_the_net_total_and_is_audited_without_iban_or_amount()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s);

        var response = await admin.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        string[] rows = (await response.Content.ReadAsStringAsync()).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Çalışan;IBAN;Net tutar", rows[0]);
        Assert.Equal($"Bora Asgari;{Iban};28075,5", Assert.Single(rows.Skip(1)));
        Assert.Empty((await StatusAsync(admin, period.Id)).MissingIban!);

        string audit = await admin.GetStringAsync("/api/audit?entityKey=hr.payroll-line&pageSize=100");
        Assert.Contains("\"field\":\"format\"", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Iban, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Employees_without_an_iban_stay_on_the_list_and_are_reported()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s, iban: null);

        Assert.Equal(["Bora Asgari"], (await StatusAsync(admin, period.Id)).MissingIban!);
        string csv = await admin.GetStringAsync($"{Api}/periods/{period.Id}/bank-list.csv");
        Assert.Contains("Bora Asgari;;28075,5", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_states_versions_and_inputs_are_rejected()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await DraftPeriodAsync(admin, s, Iban);

        // Taslak dönem.
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(admin, period.Id, period.Version, PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{Api}/periods/{period.Id}/journal", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/lock", new { version = period.Version })).StatusCode);
        long version = await VersionAsync(admin, period.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(admin, period.Id, version + 100, PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(admin, period.Id, version, null, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(admin, period.Id, version, new DateOnly(2025, 12, 31), "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(admin, period.Id, version, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3), "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(admin, period.Id, version, PayDay, "cheque")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UndoAsync(admin, period.Id, version, "Ödenmedi")).StatusCode);

        // Bozuk eşleme: 409, hiçbir şey değişmez.
        await SetSettingAsync(admin, "accounting.journal.map.bank", "999");
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(admin, period.Id, version, PayDay, "bank")).StatusCode);
        Assert.Null((await StatusAsync(admin, period.Id)).PaidOn);
        Assert.Single(await EntriesAsync(s));
        await SetSettingAsync(admin, "accounting.journal.map.bank", "102");

        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, version, PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await UndoAsync(admin, period.Id, version, "Eski sürüm")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "  ")).StatusCode);
        Assert.Equal(PayDay, (await StatusAsync(admin, period.Id)).PaidOn);
        Assert.Equal(2, (await EntriesAsync(s)).Count);
    }

    [Fact]
    public async Task Without_accounting_payment_and_undo_succeed_without_entries()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s);

        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        var status = await StatusAsync(admin, period.Id);
        Assert.Equal((false, false), (status.AccountingAvailable, status.CanGenerate));
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Deneme")).StatusCode);
        Assert.Null((await StatusAsync(admin, period.Id)).PaidOn);
        Assert.Empty(await EntriesAsync(s));
    }

    [Fact]
    public async Task Without_an_accrual_entry_or_with_zero_net_no_payment_entry_is_written()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: false);
        var period = await LockedPeriodAsync(admin, s);
        await SetSettingAsync(admin, AutoPost, "true");
        var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank");
        Assert.Equal("skipped", await JournalStatusAsync(paid));
        Assert.Empty(await EntriesAsync(s));

        var zero = await SetUpAsync(accounting: true);
        using var other = await LoginAsync(zero.Admin);
        await PrepareAccountingAsync(other, autoPost: true);
        var zeroPeriod = await LockedPeriodAsync(other, zero, deduction: Net);
        var zeroPaid = await PayAsync(other, zeroPeriod.Id, await VersionAsync(other, zeroPeriod.Id), PayDay, "bank");
        Assert.Equal(HttpStatusCode.Conflict, zeroPaid.StatusCode);
        Assert.Equal("none", (await StatusAsync(other, zeroPeriod.Id)).State);
        Assert.DoesNotContain(await EntriesAsync(zero), e => e.Source == JournalEntry.Sources.PayrollPayment);
        var cancel = await other.PostAsJsonAsync($"{Api}/periods/{zeroPeriod.Id}/cancel", new { version = await VersionAsync(other, zeroPeriod.Id), reason = "Boş" });
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Another_tenant_and_a_user_of_another_company_get_not_found()
    {
        var a = await SetUpAsync(accounting: true);
        var b = await SetUpAsync(accounting: true);
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await PrepareAccountingAsync(adminA, autoPost: true);
        await PrepareAccountingAsync(adminB, autoPost: true);
        var period = await LockedPeriodAsync(adminA, a);

        var otherCompany = await factory.CreateCompanyAsync(a.TenantId);
        var outsider = await UserAsync(a, otherCompany.Id, [PayrollView, PayrollManage, PayrollExport, EmployeesRead, EmployeesPersonal]);
        using var outsiderClient = await LoginAsync(outsider);

        foreach (HttpClient client in new[] { adminB, outsiderClient })
        {
            Assert.All(await CallAllAsync(client, period.Id, 1), r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        }

        Assert.Null((await StatusAsync(adminA, period.Id)).PaidOn);
        Assert.Single(await EntriesAsync(a));
        Assert.Empty(await EntriesAsync(b));
    }

    [Fact]
    public async Task Writes_require_manage_and_the_bank_list_requires_export_view_and_personal()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);
        long version = await VersionAsync(admin, period.Id);

        using var reader = await LoginAsync(await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollView]));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Api}/periods/{period.Id}/journal", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PayAsync(reader, period.Id, version, PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UndoAsync(reader, period.Id, version, "Yetkisiz")).StatusCode);
        Assert.Null((await StatusAsync(reader, period.Id)).MissingIban);

        using var exporter = await LoginAsync(await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollExport, EmployeesPersonal]));
        Assert.Equal(HttpStatusCode.Forbidden, (await exporter.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv")).StatusCode);
        using var noPersonal = await LoginAsync(await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollView, PayrollExport]));
        Assert.Equal(HttpStatusCode.Forbidden, (await noPersonal.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv")).StatusCode);
        Assert.Null((await StatusAsync(noPersonal, period.Id)).MissingIban);

        Assert.Null((await StatusAsync(admin, period.Id)).PaidOn);
        Assert.Single(await EntriesAsync(s));
    }

    [Fact]
    public async Task Nobody_can_mark_or_undo_a_period_that_contains_their_own_line()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var manager = await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollView, PayrollManage]);
        var period = await LockedPeriodAsync(admin, s, employeeUserId: manager.Id);
        using var own = await LoginAsync(manager);

        Assert.Equal(HttpStatusCode.Forbidden, (await PayAsync(own, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UndoAsync(own, period.Id, await VersionAsync(admin, period.Id), "Kendim")).StatusCode);
        Assert.Equal(PayDay, (await StatusAsync(admin, period.Id)).PaidOn);
    }

    [Fact]
    public async Task A_read_only_license_blocks_writes_and_every_write_is_audited()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);
        int before = await AuditCountAsync(admin, period.Id);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Deneme")).StatusCode);
        Assert.Equal(before + 2, await AuditCountAsync(admin, period.Id));
        Assert.Contains("\"Deneme\"", await admin.GetStringAsync("/api/audit?entityKey=hr.payroll-period&pageSize=100"), StringComparison.Ordinal);

        long version = await VersionAsync(admin, period.Id);
        await factory.SetEntitlementEndAsync(s.TenantId, "hr", DateTimeOffset.UtcNow.AddDays(-90));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"{Api}/periods/{period.Id}/journal", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PayAsync(admin, period.Id, version, PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UndoAsync(admin, period.Id, version, "Salt okunur")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv")).StatusCode);
    }

    [Fact]
    public async Task With_a_read_only_accounting_license_payment_is_skipped_and_undo_still_reverses_the_entry()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        var entry = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);

        await factory.SetEntitlementEndAsync(s.TenantId, AccountingAccess.ModuleKey, DateTimeOffset.UtcNow.AddDays(-90));

        var undo = await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Salt okunur muhasebe");
        Assert.True(undo.StatusCode == HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        Assert.Equal("posted", await JournalStatusAsync(undo));
        Assert.Contains(await EntriesAsync(s), e => e.ReversalOfId == entry.Id);

        var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank");
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        Assert.Equal("skipped", await JournalStatusAsync(paid));
        Assert.Equal(PayDay, (await StatusAsync(admin, period.Id)).PaidOn);
        Assert.Equal(3, (await EntriesAsync(s)).Count);
    }

    [Fact]
    public async Task Generating_with_a_broken_mapping_conflicts_and_a_successful_generation_is_audited()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: false);
        var period = await LockedPeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
        await SetSettingAsync(admin, AutoPost, "true");
        long version = await VersionAsync(admin, period.Id);
        int audits = await AuditCountAsync(admin, period.Id);

        // Ödeme eşlemesi bozukken tahakkuk fişi de yazılmaz (işlem bütündür).
        await SetSettingAsync(admin, "accounting.journal.map.bank", "999");
        var failed = await admin.PostAsync($"{Api}/periods/{period.Id}/journal", null);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Empty(await EntriesAsync(s));
        Assert.Equal(version, await VersionAsync(admin, period.Id));

        await SetSettingAsync(admin, "accounting.journal.map.bank", "102");
        await GenerateAsync(admin, period.Id);
        Assert.Equal(2, (await EntriesAsync(s)).Count);
        Assert.All(await EntriesAsync(s), e => Assert.Equal(e.TotalDebit, e.TotalCredit));
        Assert.Equal(audits + 1, await AuditCountAsync(admin, period.Id));
    }

    [Fact]
    public async Task Date_boundaries_are_accepted_and_tomorrow_and_a_cancelled_period_are_rejected()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s);
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Europe/Istanbul"));

        var tomorrow = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), today.AddDays(1), "bank");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tomorrow.StatusCode);
        foreach (DateOnly boundary in new[] { new DateOnly(2026, 1, 1), today })
        {
            var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), boundary, "bank");
            Assert.True(paid.StatusCode == HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
            Assert.Equal(boundary, (await StatusAsync(admin, period.Id)).PaidOn);
            Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Sınır")).StatusCode);
        }

        var cancel = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = await VersionAsync(admin, period.Id), reason = "Hata" });
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        var onCancelled = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank");
        Assert.Equal(HttpStatusCode.Conflict, onCancelled.StatusCode);
    }

    [Fact]
    public async Task A_zero_net_line_is_not_on_the_bank_list_and_export_permission_is_required()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s, deduction: Net);

        string csv = await admin.GetStringAsync($"{Api}/periods/{period.Id}/bank-list.csv");
        Assert.Single(csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));

        using var noExport = await LoginAsync(await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollView, EmployeesPersonal]));
        Assert.Equal(HttpStatusCode.Forbidden, (await noExport.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv")).StatusCode);
    }

    [Fact]
    public async Task With_a_negative_net_line_the_payment_entry_equals_the_bank_list_total()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await DraftPeriodAsync(admin, s, Iban);

        // İkinci çalışanın kesintisi netinden 1.000 fazladır.
        var person = await PostAsync(admin, People, new JsonObject { ["firstName"] = "Cem", ["lastName"] = "Eksi" });
        var employee = await PostAsync(admin, Employees, new JsonObject { ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01" });
        await PostAsync(admin, Cards, new JsonObject
        {
            ["employeeId"] = employee.Id.ToString(), ["effectiveFrom"] = "2026-01-01", ["kind"] = "gross", ["amount"] = 33030m, ["currency"] = "TRY",
        });
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/fetch-employees", new { })).StatusCode);
        var line = Assert.Single(
            (await admin.GetFromJsonAsync<RecordPageResponse>($"{Lines}?periodId={period.Id}"))!.Items,
            l => l.Values["employeeId"]!.ToString() == employee.Id.ToString());
        await PostAsync(admin, Items, new JsonObject
        {
            ["lineId"] = line.Id.ToString(), ["kind"] = "deduction", ["description"] = "Avans", ["amount"] = Net + 1000m,
        });
        var locked = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/lock", new { version = await VersionAsync(admin, period.Id) });
        Assert.True(locked.StatusCode == HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());
        var lines = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Lines}?periodId={period.Id}"))!.Items;
        Assert.Equal([-1000m, Net], lines.Select(l => Value(l, "netPay")).Order());

        var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank");
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        Assert.Equal("posted", await JournalStatusAsync(paid));

        var entry = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);
        string csv = await admin.GetStringAsync($"{Api}/periods/{period.Id}/bank-list.csv?paymentId={entry.SourceId}");
        decimal listed = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Sum(r => decimal.Parse(r.Split(';')[2], CultureInfo.GetCultureInfo("tr-TR")));
        var codes = await LedgerCodesAsync(s);
        Assert.Equal((Net, Net), (listed, entry.Lines.Where(l => codes[l.LedgerAccountId] == "102").Sum(l => l.Credit)));
    }

    [Fact]
    public async Task Another_tenant_cannot_change_a_paid_period_with_missing_entries()
    {
        var a = await SetUpAsync(accounting: true);
        var b = await SetUpAsync(accounting: true);
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        await PrepareAccountingAsync(adminA, autoPost: false);
        await PrepareAccountingAsync(adminB, autoPost: true);
        var period = await LockedPeriodAsync(adminA, a);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(adminA, period.Id, await VersionAsync(adminA, period.Id), PayDay, "bank")).StatusCode);
        await SetSettingAsync(adminA, AutoPost, "true");
        long version = await VersionAsync(adminA, period.Id);

        Assert.All(await CallAllAsync(adminB, period.Id, version), r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));

        Assert.Equal(version, await VersionAsync(adminA, period.Id));
        Assert.Equal(PayDay, (await StatusAsync(adminA, period.Id)).PaidOn);
        Assert.Empty(await EntriesAsync(a));
        Assert.Empty(await EntriesAsync(b));
    }

    [Fact]
    public async Task A_manually_reversed_payment_entry_can_be_generated_again_and_undo_still_succeeds()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);

        async Task ReverseByHandAsync()
        {
            var entry = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);
            var record = (await admin.GetFromJsonAsync<RecordResponse>($"/api/records/accounting.journal-entry/{entry.Id}"))!;
            var response = await admin.PostAsJsonAsync(
                $"/api/accounting/journal-entries/{entry.Id}/reverse", new ReverseJournalRequest(record.Version, "Elle ters kayıt"));
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        await ReverseByHandAsync();
        var status = await StatusAsync(admin, period.Id);
        Assert.Null(status.Payment);
        Assert.True(status.CanGenerate);
        Assert.Equal("posted", Assert.Single((await GenerateAsync(admin, period.Id)).Payments).Status);
        Assert.NotNull((await StatusAsync(admin, period.Id)).Payment);

        await ReverseByHandAsync();
        var undo = await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Elle terslenmişti");
        Assert.True(undo.StatusCode == HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        Assert.Equal("skipped", await JournalStatusAsync(undo));
        Assert.Null((await StatusAsync(admin, period.Id)).PaidOn);
    }

    [Fact]
    public async Task Selected_employees_can_be_paid_partially_and_in_several_payments()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);

        var first = await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 10000.25m));
        Assert.True(first.StatusCode == HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        Guid firstId = await PaymentIdAsync(first);
        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("partial", (DateOnly?)null, (string?)null, 1), (status.State, status.PaidOn, status.Method, status.Revision));
        Assert.Equal((2 * Net, 10000.25m, 2 * Net - 10000.25m), (status.Total, status.Paid, status.Remaining));
        Assert.Equal((10000.25m, Net - 10000.25m), status.Lines.Where(l => l.LineId == bora).Select(l => (l.Paid, l.Remaining)).Single());
        Assert.Equal((0m, Net), status.Lines.Where(l => l.LineId == cem).Select(l => (l.Paid, l.Remaining)).Single());
        Assert.Equal((firstId, 10000.25m, 1), (status.Payments.Single().Id, status.Payments.Single().Amount, status.Payments.Single().PeopleCount));
        var entry = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);
        Assert.Equal((firstId, 10000.25m), (entry.SourceId!.Value, entry.TotalDebit));

        // Kalanlar tek istekte sıfırlanır: ayrı kayıt, ayrı fiş; özet son ödemenin yöntemi ve en geç tarih.
        var second = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay.AddDays(-1), "cash");
        Assert.True(second.StatusCode == HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        var done = await StatusAsync(admin, period.Id);
        Assert.Equal(("paid", "locked", (DateOnly?)PayDay, "cash", 0m), (done.State, done.Status, done.PaidOn, done.Method, done.Remaining));
        Assert.Equal(2, done.Payments.Count);
        Assert.Equal(2, done.Payments.Select(p => p.JournalNumber).Distinct().Count());
        Assert.Equal(2 * Net, (await EntriesAsync(s)).Where(e => e.Source == JournalEntry.Sources.PayrollPayment).Sum(e => e.TotalDebit));
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank")).StatusCode);
    }

    [Fact]
    public async Task Undoing_a_middle_payment_reverses_only_its_entry_and_blocks_cancel_until_all_are_undone()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);
        List<Guid> ids = [];
        foreach ((Guid line, decimal amount) in new[] { (bora, 100m), (cem, 200m), (bora, 300m) })
        {
            var paid = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank", new PayrollPaymentLineAmount(line, amount));
            Assert.True(paid.StatusCode == HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
            ids.Add(await PaymentIdAsync(paid));
        }

        long version = await VersionAsync(admin, period.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UndoAsync(admin, period.Id, version, " ", ids[1])).StatusCode);
        var undo = await UndoAsync(admin, period.Id, version, "Yanlış kişi", ids[1]);
        Assert.True(undo.StatusCode == HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("partial", 400m), (status.State, status.Paid));
        Assert.Equal((true, "Yanlış kişi"), status.Payments.Where(p => p.Id == ids[1]).Select(p => (p.Cancelled, p.CancelReason!)).Single());
        var entries = await EntriesAsync(s);
        var reversed = Assert.Single(entries, e => e.ReversalOfId != null);
        Assert.Equal(ids[1], entries.Single(e => e.Id == reversed.ReversalOfId).SourceId);
        Assert.Equal(2, entries.Count(e => e.Source == JournalEntry.Sources.PayrollPayment && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null));
        Assert.Equal(HttpStatusCode.Conflict, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Yine", ids[1])).StatusCode);

        // Kısmi ödemeli dönem iptal edilemez.
        async Task<HttpResponseMessage> CancelAsync() =>
            await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = await VersionAsync(admin, period.Id), reason = "Hata" });
        Assert.Equal(HttpStatusCode.Conflict, (await CancelAsync()).StatusCode);
        foreach (Guid id in new[] { ids[0], ids[2] })
        {
            Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Hepsi", id)).StatusCode);
        }

        Assert.Equal("none", (await StatusAsync(admin, period.Id)).State);
        var cancelled = await CancelAsync();
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(3, (await StatusAsync(admin, period.Id)).Payments.Count);
    }

    [Fact]
    public async Task Invalid_line_selections_write_nothing()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);

        PayrollPaymentLineAmount[][] invalid =
        [
            [new(bora, 0m)], [new(bora, -1m)], [new(bora, Net + 0.01m)], [new(bora, 10.005m)], [new(bora, 1m), new(bora, 1m)],
            [new(Guid.NewGuid(), 1m)], [new(bora, 1m), new(cem, Net + 1m)],
        ];
        foreach (PayrollPaymentLineAmount[] lines in invalid)
        {
            var response = await PayAsync(admin, period.Id, period.Version, PayDay, "bank", lines);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }

        var empty = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/payments", new PayrollPaymentCreateRequest(period.Version, PayDay, "bank", []));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("none", period.Version), (status.State, status.Version));
        Assert.Empty(status.Payments);
        Assert.Single(await EntriesAsync(s));
    }

    [Fact]
    public async Task Concurrent_partial_payments_of_the_same_remaining_cannot_overpay()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var (period, bora, _) = await TwoLinePeriodAsync(admin, s);
        PayrollPaymentLineAmount part = new(bora, Net - 1m);

        var responses = await Task.WhenAll(
            PayAsync(admin, period.Id, period.Version, PayDay, "bank", part), PayAsync(admin, period.Id, period.Version, PayDay, "bank", part));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(Net - 1m, (await StatusAsync(admin, period.Id)).Paid);
        Assert.Single(await EntriesAsync(s), e => e.Source == JournalEntry.Sources.PayrollPayment);
    }

    [Fact]
    public async Task Several_missing_payment_entries_are_generated_once_with_distinct_numbers()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: false);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);
        foreach ((Guid line, decimal amount) in new[] { (bora, 100m), (cem, 200m), (bora, 300m) })
        {
            Assert.Equal(HttpStatusCode.OK, (await PayAsync(
                admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank", new PayrollPaymentLineAmount(line, amount))).StatusCode);
        }

        // Geri alınan ödemeye fiş yazılmaz.
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Son")).StatusCode);
        await SetSettingAsync(admin, AutoPost, "true");
        var generated = await GenerateAsync(admin, period.Id);
        Assert.Equal(["posted", "posted"], generated.Payments.Select(p => p.Status));
        long version = await VersionAsync(admin, period.Id);
        await GenerateAsync(admin, period.Id);
        Assert.Equal(version, await VersionAsync(admin, period.Id));
        var entries = await EntriesAsync(s);
        Assert.Equal(3, entries.Count);
        Assert.Equal(3, entries.Select(e => e.Number).Distinct().Count());
        Assert.Equal([100m, 200m], entries.Where(e => e.Source == JournalEntry.Sources.PayrollPayment).Select(e => e.TotalDebit).Order());
        Assert.False((await StatusAsync(admin, period.Id)).CanGenerate);
    }

    [Fact]
    public async Task A_period_paid_before_payment_records_is_one_full_payment_that_can_be_undone()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var period = await LockedPeriodAsync(admin, s);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, period.Version, PayDay, "bank")).StatusCode);

        // Eski sürümün bıraktığı durum: dönem ödenmiş işaretli, ödeme kaydı yok, fişin kaynak kimliği dönem.
        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Set<PayrollPaymentLine>().ExecuteDeleteAsync();
            await db.Set<PayrollPayment>().ExecuteDeleteAsync();
            await db.Set<JournalEntry>().Where(e => e.Source == JournalEntry.Sources.PayrollPayment)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SourceId, period.Id));
        }

        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("paid", 0m, false), (status.State, status.Remaining, status.CanGenerate));
        var legacy = Assert.Single(status.Payments);
        Assert.Equal((period.Id, true, Net, "bank"), (legacy.Id, legacy.Legacy, legacy.Amount, legacy.Method));
        Assert.False(string.IsNullOrEmpty(legacy.JournalNumber));
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(admin, period.Id, status.Version, PayDay, "bank")).StatusCode);
        var blocked = await admin.PostAsJsonAsync($"{Api}/periods/{period.Id}/cancel", new { version = status.Version, reason = "Hata" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("28075,5", await admin.GetStringAsync($"{Api}/periods/{period.Id}/bank-list.csv?paymentId={period.Id}"), StringComparison.Ordinal);
        var entry = await PostedAsync(s, period.Id, JournalEntry.Sources.PayrollPayment);

        var undo = await UndoAsync(admin, period.Id, status.Version, "Eski ödeme", period.Id);
        Assert.True(undo.StatusCode == HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        Assert.Contains(await EntriesAsync(s), e => e.ReversalOfId == entry.Id);
        var after = await StatusAsync(admin, period.Id);
        Assert.Equal(("none", Net), (after.State, after.Remaining));
        var history = Assert.Single(after.Payments);
        Assert.Equal((true, false, Net, "Eski ödeme"), (history.Cancelled, history.Legacy, history.Amount, history.CancelReason!));
        Assert.Equal(HttpStatusCode.NotFound, (await UndoAsync(admin, period.Id, after.Version, "Yine", period.Id)).StatusCode);

        var again = await PayAsync(admin, period.Id, after.Version, PayDay, "bank");
        Assert.True(again.StatusCode == HttpStatusCode.OK, await again.Content.ReadAsStringAsync());
        Assert.Equal("posted", await JournalStatusAsync(again));
    }

    [Fact]
    public async Task A_partly_paid_period_marked_paid_by_an_older_version_cannot_be_overpaid()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var (period, bora, _) = await TwoLinePeriodAsync(admin, s);
        Guid partId = await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 100m)));
        decimal total = (await StatusAsync(admin, period.Id)).Total;

        // Yayın penceresi: eski sürüm kayıtlı kısmi ödemeyi görmeden dönemi ödenmiş işaretler.
        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Set<PayrollPeriod>().Where(p => p.Id == period.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.PaidOn, PayDay).SetProperty(p => p.PaymentMethod, "bank"));
        }

        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("paid", 0m), (status.State, status.Remaining));
        Assert.Equal((total - 100m, true), (status.Payments.Single(p => p.Legacy).Amount, status.Payments.Single(p => p.Legacy).Id == period.Id));
        Assert.Equal(HttpStatusCode.Conflict,
            (await PayAsync(admin, period.Id, status.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await UndoAsync(admin, period.Id, status.Version, "Kısmi", partId)).StatusCode);

        var undo = await UndoAsync(admin, period.Id, status.Version, "Eski", period.Id);
        Assert.True(undo.StatusCode == HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        var after = await StatusAsync(admin, period.Id);
        Assert.Equal(("partial", 100m, total - 100m), (after.State, after.Paid, after.Remaining));
    }

    [Fact]
    public async Task The_bank_list_follows_remaining_amounts_and_each_payment()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);
        var bank = await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, Net), new PayrollPaymentLineAmount(cem, 75.50m));
        Guid bankId = await PaymentIdAsync(bank);
        var cash = await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "cash", new PayrollPaymentLineAmount(cem, 1000m));
        Guid cashId = await PaymentIdAsync(cash);

        async Task<string[]> RowsAsync(string query) => [.. (await admin.GetStringAsync($"{Api}/periods/{period.Id}/bank-list.csv{query}"))
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1)];
        Assert.Equal([$"Cem Eksi;;{(Net - 1075.50m).ToString("0.##", CultureInfo.GetCultureInfo("tr-TR"))}"], await RowsAsync(string.Empty));
        Assert.Equal(["Bora Asgari;" + Iban + ";28075,5", "Cem Eksi;;75,5"], await RowsAsync($"?paymentId={bankId}"));

        async Task<HttpStatusCode> ListAsync(Guid id) => (await admin.GetAsync($"{Api}/periods/{period.Id}/bank-list.csv?paymentId={id}")).StatusCode;
        Assert.Equal(HttpStatusCode.Conflict, await ListAsync(cashId));
        Assert.Equal(HttpStatusCode.NotFound, await ListAsync(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Geri", bankId)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, await ListAsync(bankId));

        // Satır denetiminde kilit sonuçları (tutarlar) zaten vardır; burada liste indirmeleri ve ödeme kayıtları denetlenir.
        var lineAudit = (await admin.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=hr.payroll-line&pageSize=100"))!.Items;
        var downloads = lineAudit.Where(e => e.Changes.Any(c => c.Field == "format")).ToList();
        Assert.Equal(2, downloads.Count);
        var paymentAudit = (await admin.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=hr.payroll-payment&pageSize=100"))!.Items;
        Assert.NotEmpty(paymentAudit);
        Assert.All(downloads.Concat(paymentAudit), e => AssertNoAmountOrIban(JsonSerializer.SerializeToNode(e.Changes)));
    }

    /// <summary>Alan adlarında tutar, değerlerde tutar ya da IBAN aranır; kimlik ve zaman damgaları (rastlantısal rakam dizileri) atlanır.</summary>
    private static void AssertNoAmountOrIban(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject values:
                foreach ((string name, JsonNode? value) in values)
                {
                    Assert.DoesNotContain("amount", name, StringComparison.OrdinalIgnoreCase);
                    AssertNoAmountOrIban(value);
                }

                break;
            case JsonArray items:
                foreach (JsonNode? item in items)
                {
                    AssertNoAmountOrIban(item);
                }

                break;
            case JsonValue value:
                string text = value.ToString();
                if (!Guid.TryParse(text, out _) && !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out _))
                {
                    Assert.DoesNotContain(Iban, text, StringComparison.Ordinal);
                    Assert.DoesNotContain("amount", text, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("28075", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("75.5", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("75,5", text, StringComparison.Ordinal);
                }

                break;
        }
    }

    [Fact]
    public async Task Payment_records_cannot_be_written_through_the_record_api()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s);
        JsonObject values = new()
        {
            ["companyId"] = s.CompanyId.ToString(), ["periodId"] = period.Id.ToString(), ["paidOn"] = "2026-02-05", ["method"] = "bank", ["peopleCount"] = 1,
        };
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/records/hr.payroll-payment", new RecordWriteRequest(values))).StatusCode);

        Guid id = await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank"));
        var record = (await admin.GetFromJsonAsync<RecordResponse>($"/api/records/hr.payroll-payment/{id}"))!;
        var update = await admin.PutAsJsonAsync($"/api/records/hr.payroll-payment/{id}",
            new RecordWriteRequest(new JsonObject { ["method"] = "cash" }, record.Version));
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/records/hr.payroll-payment/{id}?version={record.Version}")).StatusCode);
        Assert.Equal("bank", (await StatusAsync(admin, period.Id)).Payments.Single().Method);

        using var reader = await LoginAsync(await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollExport, EmployeesPersonal]));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{Api}/periods/{period.Id}/payment")).StatusCode);

        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var events = await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.EntityKey == "hr.payroll-payment").ToListAsync();
        Assert.NotEmpty(events);
        Assert.All(events, m => AssertNoAmountOrIban(JsonNode.Parse(m.Payload)));
    }

    [Fact]
    public async Task Own_line_blocks_only_payments_that_contain_it()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var manager = await UserAsync(s, s.CompanyId, [EmployeesRead, PayrollView, PayrollManage]);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s, secondUserId: manager.Id);
        using var own = await LoginAsync(manager);
        Assert.Equal([cem], (await StatusAsync(own, period.Id)).Lines.Where(l => l.IsOwn).Select(l => l.LineId));

        Assert.Equal(HttpStatusCode.Forbidden, (await PayAsync(own, period.Id, period.Version, PayDay, "bank")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PayAsync(own, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(cem, 1m))).StatusCode);
        var others = await PayAsync(own, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 1m));
        Assert.True(others.StatusCode == HttpStatusCode.OK, await others.Content.ReadAsStringAsync());
        Guid othersId = await PaymentIdAsync(others);
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(own, period.Id, await VersionAsync(admin, period.Id), "Başkasının", othersId)).StatusCode);

        Guid all = await PaymentIdAsync(await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank"));
        Assert.Equal(HttpStatusCode.Forbidden, (await UndoAsync(own, period.Id, await VersionAsync(admin, period.Id), "Kendim", all)).StatusCode);
        Assert.Equal("paid", (await StatusAsync(admin, period.Id)).State);
    }

    [Fact]
    public async Task Payment_and_line_ids_of_another_tenant_or_period_are_not_usable()
    {
        var a = await SetUpAsync(accounting: false);
        var b = await SetUpAsync(accounting: false);
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var (periodA, boraA, _) = await TwoLinePeriodAsync(adminA, a);
        var periodB = await LockedPeriodAsync(adminB, b);
        Guid paymentA = await PaymentIdAsync(await PayAsync(adminA, periodA.Id, periodA.Version, PayDay, "bank", new PayrollPaymentLineAmount(boraA, 5m)));
        long versionA = await VersionAsync(adminA, periodA.Id);

        Assert.All(await CallAllAsync(adminB, periodA.Id, versionA, paymentA), r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal(HttpStatusCode.NotFound, (await UndoAsync(adminB, periodB.Id, periodB.Version, "Başkası", paymentA)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PayAsync(adminB, periodB.Id, periodB.Version, PayDay, "bank", new PayrollPaymentLineAmount(boraA, 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/records/hr.payroll-payment/{paymentA}")).StatusCode);
        Assert.Equal(("partial", 5m, versionA), ((await StatusAsync(adminA, periodA.Id)).State, (await StatusAsync(adminA, periodA.Id)).Paid, await VersionAsync(adminA, periodA.Id)));
        Assert.Equal("none", (await StatusAsync(adminB, periodB.Id)).State);
    }

    [Fact]
    public async Task Payments_are_exported_and_deleted_with_the_tenant()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s);
        await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank"));
        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            var exported = await transfer.ExportAsync(s.TenantId, directory, CancellationToken.None);
            Assert.Contains(exported.Tables, t => t is { Schema: "hr", Table: "PayrollPayments", Rows: 1 });
            Assert.Contains(exported.Tables, t => t is { Schema: "hr", Table: "PayrollPaymentLines", Rows: 1 });

            var deleted = await transfer.DeleteAsync(s.TenantId, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t is { Schema: "hr", Table: "PayrollPaymentLines", Rows: 1 });
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_line_of_another_period_an_exceeded_partial_remaining_and_a_negative_net_line_are_rejected()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);
        var other = await PostAsync(admin, Periods, new JsonObject { ["companyId"] = s.CompanyId.ToString(), ["year"] = 2026, ["month"] = 2 });
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"{Api}/periods/{other.Id}/fetch-employees", new { })).StatusCode);
        Guid foreign = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Lines}?periodId={other.Id}"))!.Items.First().Id;

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new(bora, 1m), new(foreign, 1m))).StatusCode);
        var untouched = await StatusAsync(admin, period.Id);
        Assert.Equal(("none", period.Version, 0), (untouched.State, untouched.Version, untouched.Payments.Count));

        Guid first = await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new(bora, Net - 10m), new(cem, Net)));
        long version = await VersionAsync(admin, period.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(admin, period.Id, version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 10.01m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(admin, period.Id, version, PayDay, "bank", new PayrollPaymentLineAmount(cem, 0.01m))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await UndoAsync(admin, period.Id, version, new string('x', 501), first)).StatusCode);
        var status = await StatusAsync(admin, period.Id);
        Assert.Equal((version, 1, 10m), (status.Version, status.Payments.Count, status.Remaining));
    }

    [Fact]
    public async Task A_bulk_payment_covers_every_remaining_line_with_one_entry_and_skips_negative_net()
    {
        var s = await SetUpAsync(accounting: true);
        using var admin = await LoginAsync(s.Admin);
        await PrepareAccountingAsync(admin, autoPost: true);
        var (period, _, _) = await TwoLinePeriodAsync(admin, s);

        Assert.Equal(HttpStatusCode.OK, (await PayAsync(admin, period.Id, period.Version, PayDay, "bank")).StatusCode);

        var status = await StatusAsync(admin, period.Id);
        Assert.Equal(("paid", 2 * Net, 0m), (status.State, status.Paid, status.Remaining));
        Assert.Equal(2, Assert.Single(status.Payments).PeopleCount);
        var entry = Assert.Single(await EntriesAsync(s), e => e.Source == JournalEntry.Sources.PayrollPayment);
        Assert.Equal(2 * Net, entry.TotalDebit);
    }

    [Fact]
    public async Task Payments_made_while_accounting_is_disabled_get_their_entries_once_after_it_is_enabled()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var (period, bora, cem) = await TwoLinePeriodAsync(admin, s);
        Guid first = await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 100m)));
        Guid second = await PaymentIdAsync(
            await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay.AddDays(1), "cash", new PayrollPaymentLineAmount(cem, 200m)));
        Assert.Empty(await EntriesAsync(s));

        await factory.SetModuleAsync(s.TenantId, AccountingAccess.ModuleKey, enabled: true);
        await PrepareAccountingAsync(admin, autoPost: true);
        Assert.True((await StatusAsync(admin, period.Id)).CanGenerate);
        await GenerateAsync(admin, period.Id);
        await GenerateAsync(admin, period.Id);

        var entries = await EntriesAsync(s);
        Assert.Equal(3, entries.Count);
        Assert.Single(entries, e => e.Source == JournalEntry.Sources.Payroll);
        Assert.Equal((100m, PayDay), entries.Where(e => e.SourceId == first).Select(e => (e.TotalDebit, e.EntryDate)).Single());
        Assert.Equal((200m, PayDay.AddDays(1)), entries.Where(e => e.SourceId == second).Select(e => (e.TotalDebit, e.EntryDate)).Single());
    }

    [Fact]
    public async Task A_terminated_employee_can_still_be_paid()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var period = await LockedPeriodAsync(admin, s);
        var employee = Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>(Employees))!.Items);
        var terminated = await admin.PutAsJsonAsync($"{Employees}/{employee.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "terminated", ["terminationDate"] = "2026-01-31" }, employee.Version));
        Assert.True(terminated.StatusCode == HttpStatusCode.OK, await terminated.Content.ReadAsStringAsync());

        await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank"));
        Assert.Equal("paid", (await StatusAsync(admin, period.Id)).State);
    }

    [Fact]
    public async Task Payment_and_undo_leave_no_amount_or_iban_in_any_new_audit_entry_or_event()
    {
        var s = await SetUpAsync(accounting: false);
        using var admin = await LoginAsync(s.Admin);
        var (period, bora, _) = await TwoLinePeriodAsync(admin, s);

        async Task<List<AuditEntryDto>> AuditsAsync() => [.. (await admin.GetFromJsonAsync<AuditPageResponse>("/api/audit?pageSize=100"))!.Items];
        async Task<List<OutboxMessage>> EventsAsync()
        {
            using IServiceScope scope = factory.OpenScope(s.TenantId);
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            return await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.TenantId == s.TenantId).ToListAsync();
        }

        HashSet<Guid> oldAudits = [.. (await AuditsAsync()).Select(e => e.Id)];
        HashSet<Guid> oldEvents = [.. (await EventsAsync()).Select(e => e.Id)];
        Guid partial = await PaymentIdAsync(await PayAsync(admin, period.Id, period.Version, PayDay, "bank", new PayrollPaymentLineAmount(bora, 75.50m)));
        await PaymentIdAsync(await PayAsync(admin, period.Id, await VersionAsync(admin, period.Id), PayDay, "bank"));
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(admin, period.Id, await VersionAsync(admin, period.Id), "Geri", partial)).StatusCode);

        var audits = (await AuditsAsync()).Where(e => !oldAudits.Contains(e.Id)).ToList();
        var events = (await EventsAsync()).Where(e => !oldEvents.Contains(e.Id)).ToList();
        Assert.NotEmpty(audits);
        Assert.NotEmpty(events);
        Assert.All(audits, e => AssertNoAmountOrIban(JsonSerializer.SerializeToNode(e.Changes)));
        Assert.All(events, m => AssertNoAmountOrIban(JsonNode.Parse(m.Payload)));
    }

    // --- yardımcılar ---

    private static async Task<Guid> PaymentIdAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return Guid.Parse((await response.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["paymentId"]!.GetValue<string>());
    }

    /// <summary>İki çalışanlı (aynı net ücret) kilitli dönem: Bora (IBAN'lı) ve Cem (IBAN'sız).</summary>
    private static async Task<(RecordResponse Period, Guid Bora, Guid Cem)> TwoLinePeriodAsync(HttpClient admin, Setup s, Guid? secondUserId = null)
    {
        var draft = await DraftPeriodAsync(admin, s, Iban);
        var person = await PostAsync(admin, People, new JsonObject { ["firstName"] = "Cem", ["lastName"] = "Eksi" });
        JsonObject values = new() { ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01" };
        if (secondUserId is { } userId)
        {
            values["userId"] = userId.ToString();
        }

        var employee = await PostAsync(admin, Employees, values);
        await PostAsync(admin, Cards, new JsonObject
        {
            ["employeeId"] = employee.Id.ToString(), ["effectiveFrom"] = "2026-01-01", ["kind"] = "gross", ["amount"] = 33030m, ["currency"] = "TRY",
        });
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"{Api}/periods/{draft.Id}/fetch-employees", new { })).StatusCode);
        var locked = await admin.PostAsJsonAsync($"{Api}/periods/{draft.Id}/lock", new { version = await VersionAsync(admin, draft.Id) });
        Assert.True(locked.StatusCode == HttpStatusCode.OK, await locked.Content.ReadAsStringAsync());
        var lines = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Lines}?periodId={draft.Id}"))!.Items;
        Guid cem = lines.Single(l => l.Values["employeeId"]!.ToString() == employee.Id.ToString()).Id;
        var period = (await admin.GetFromJsonAsync<RecordResponse>($"{Periods}/{draft.Id}"))!;
        return (period, lines.Single(l => l.Id != cem).Id, cem);
    }


    private static decimal Value(RecordResponse record, string field) =>
        decimal.Parse(record.Values[field]!.ToString(), CultureInfo.InvariantCulture);

    private static Task<HttpResponseMessage> PayAsync(
        HttpClient client, Guid periodId, long version, DateOnly? paidOn, string method, params PayrollPaymentLineAmount[] lines) =>
        client.PostAsJsonAsync($"{Api}/periods/{periodId}/payments",
            new PayrollPaymentCreateRequest(version, paidOn, method, lines.Length == 0 ? null : lines));

    /// <summary>Son geçerli ödemeyi (ya da verilen ödemeyi) geri alır; okunamıyorsa rastgele kimlik kullanılır.</summary>
    private static async Task<HttpResponseMessage> UndoAsync(HttpClient client, Guid periodId, long version, string reason, Guid? paymentId = null)
    {
        if (paymentId is null)
        {
            var response = await client.GetAsync($"{Api}/periods/{periodId}/payment");
            paymentId = response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<PayrollPaymentDto>())!.Payments.LastOrDefault(p => !p.Cancelled)?.Id
                : null;
        }

        return await client.PostAsJsonAsync($"{Api}/periods/{periodId}/payments/{paymentId ?? Guid.NewGuid()}/cancel", new { version, reason });
    }

    private static async Task<HttpResponseMessage[]> CallAllAsync(HttpClient client, Guid periodId, long version, Guid? paymentId = null) =>
    [
        await client.GetAsync($"{Api}/periods/{periodId}/payment"),
        await client.PostAsync($"{Api}/periods/{periodId}/journal", null),
        await PayAsync(client, periodId, version, PayDay, "bank"),
        await UndoAsync(client, periodId, version, "Başkası", paymentId),
        await client.GetAsync($"{Api}/periods/{periodId}/bank-list.csv"),
        await client.GetAsync($"{Api}/periods/{periodId}/bank-list.csv?paymentId={paymentId ?? Guid.NewGuid()}"),
    ];

    private static async Task<PayrollPaymentDto> StatusAsync(HttpClient client, Guid periodId) =>
        (await client.GetFromJsonAsync<PayrollPaymentDto>($"{Api}/periods/{periodId}/payment"))!;

    private static async Task<PayrollJournalGenerationDto> GenerateAsync(HttpClient client, Guid periodId)
    {
        var response = await client.PostAsync($"{Api}/periods/{periodId}/journal", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PayrollJournalGenerationDto>())!;
    }

    private static async Task<string> JournalStatusAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>())!["values"]!["journal"]!["status"]!.GetValue<string>();

    private static async Task<string?> UndoReasonAsync(HttpClient client, Guid periodId) =>
        (await client.GetFromJsonAsync<RecordResponse>($"{Periods}/{periodId}"))!.Values["paymentUndoReason"]?.ToString();

    private static async Task<long> VersionAsync(HttpClient client, Guid periodId) =>
        (await client.GetFromJsonAsync<RecordResponse>($"{Periods}/{periodId}"))!.Version;

    private static async Task<int> AuditCountAsync(HttpClient client, Guid periodId) =>
        (await client.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=hr.payroll-period&pageSize=100"))!.Items.Count(e => e.RecordId == periodId);

    private async Task<ModulixUser> UserAsync(Setup s, Guid companyId, string[] permissions)
    {
        var user = await factory.CreateUserAsync(tenants[s.TenantId]);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(user.Id, s.TenantId), companyId);
        await factory.CreateRoleAsync(s.TenantId, permissions, Scope.All, user);
        return user;
    }

    private async Task<Setup> SetUpAsync(bool accounting)
    {
        var tenant = await factory.CreateTenantAsync();
        tenants[tenant.Id] = tenant;
        await factory.SetModuleAsync(tenant.Id, "hr", enabled: true);
        if (accounting)
        {
            await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        }

        var company = await factory.CreateCompanyAsync(tenant.Id, isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return new Setup(tenant.Id, company.Id, admin);
    }

    /// <summary>Tek çalışanlı (brüt 33.030 ücret kartı), hesaplanabilir ocak 2026 taslak dönemi.</summary>
    private static async Task<RecordResponse> DraftPeriodAsync(
        HttpClient client, Setup s, string? iban, Guid? employeeUserId = null, decimal deduction = 0m)
    {
        var preview = await client.PostAsJsonAsync($"{Api}/parameter-sets/template/preview", new { year = 2026 });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        await PostAsync(client, Sets, (JsonObject)(await preview.Content.ReadFromJsonAsync<JsonObject>())!["values"]!.DeepClone());

        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = "Bora", ["lastName"] = "Asgari" });
        JsonObject values = new() { ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01" };
        if (iban is not null)
        {
            values["iban"] = iban;
        }

        if (employeeUserId is { } userId)
        {
            values["userId"] = userId.ToString();
        }

        var employee = await PostAsync(client, Employees, values);
        await PostAsync(client, Cards, new JsonObject
        {
            ["employeeId"] = employee.Id.ToString(), ["effectiveFrom"] = "2026-01-01", ["kind"] = "gross", ["amount"] = 33030m, ["currency"] = "TRY",
        });
        var period = await PostAsync(client, Periods, new JsonObject { ["companyId"] = s.CompanyId.ToString(), ["year"] = 2026, ["month"] = 1 });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"{Api}/periods/{period.Id}/fetch-employees", new { })).StatusCode);
        if (deduction > 0m)
        {
            var line = Assert.Single((await client.GetFromJsonAsync<RecordPageResponse>($"{Lines}?periodId={period.Id}"))!.Items);
            await PostAsync(client, Items, new JsonObject
            {
                ["lineId"] = line.Id.ToString(), ["kind"] = "deduction", ["description"] = "Avans", ["amount"] = deduction,
            });
        }

        return (await client.GetFromJsonAsync<RecordResponse>($"{Periods}/{period.Id}"))!;
    }

    private static async Task<RecordResponse> LockedPeriodAsync(
        HttpClient client, Setup s, string? iban = Iban, Guid? employeeUserId = null, decimal deduction = 0m)
    {
        var period = await DraftPeriodAsync(client, s, iban, employeeUserId, deduction);
        var response = await client.PostAsJsonAsync($"{Api}/periods/{period.Id}/lock", new { version = period.Version });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await client.GetFromJsonAsync<RecordResponse>($"{Periods}/{period.Id}"))!;
    }

    private async Task<List<JournalEntry>> EntriesAsync(Setup s)
    {
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<JournalEntry>().AsNoTracking().Include(e => e.Lines).ToListAsync();
    }

    private async Task<JournalEntry> PostedAsync(Setup s, Guid periodId, string source) =>
        // Ödeme fişinin kaynak kimliği ödeme kimliğidir (dönem değil); bu yardımcıyı kullanan testlerde tek geçerli ödeme fişi vardır.
        Assert.Single(await EntriesAsync(s), e => (source == JournalEntry.Sources.PayrollPayment || e.SourceId == periodId)
            && e.Source == source && e.Status == JournalEntry.Statuses.Posted && e.ReversalOfId == null);

    private async Task<Dictionary<Guid, string>> LedgerCodesAsync(Setup s)
    {
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Code);
    }

    private static async Task PrepareAccountingAsync(HttpClient client, bool autoPost)
    {
        var response = await client.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        if (autoPost)
        {
            await SetSettingAsync(client, AutoPost, "true");
        }
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
