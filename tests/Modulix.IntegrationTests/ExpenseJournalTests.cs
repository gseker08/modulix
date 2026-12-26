using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Hr;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Hr.HrModule.Permissions;
using Fleet = Modulix.Modules.Fleet.FleetModule.Permissions;
using Logistics = Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0077: İK masraf beyanı onayı, sefer masrafı onayı ve filo bakım kaydından otomatik yevmiye fişi. Mutlu yol (fiş satırları, ters kayıt),
/// hata (eşlenen hesap yok/pasif: kaynak işlem geri alınır), atlama nedenleri, tenant izolasyonu ve yetki.
/// </summary>
public class ExpenseJournalTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Claims = "/api/records/hr.expense-claim";
    private const string ClaimLines = "/api/records/hr.expense-line";
    private const string Employees = "/api/records/hr.employee";
    private const string People = "/api/records/core.person";
    private const string Trips = "/api/records/logistics.trip";
    private const string TripExpenses = "/api/records/logistics.trip-expense";
    private const string Vehicles = "/api/records/fleet.vehicle";
    private const string Maintenance = "/api/records/fleet.maintenance";
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string Ledger = "/api/records/" + AccountingAccess.LedgerAccountEntityKey;

    private const string AutoPost = "accounting.journal.auto-post";
    private const string SourceHr = "accounting.journal.expense.hr";
    private const string SourceTrip = "accounting.journal.expense.trip";
    private const string SourceFleet = "accounting.journal.expense.fleet";
    private const string ExpenseCompany = "accounting.journal.expense-company";
    private const string MapHr = "accounting.journal.map.expense-hr";
    private const string MapFleet = "accounting.journal.map.expense-fleet";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // --- İK ---

    [Fact]
    public async Task Approving_a_claim_posts_the_expense_entry_without_personal_data()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var claim = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);

        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));
        Assert.Equal("approved", approved.Values["status"]!.GetValue<string>());
        var info = approved.Values["journal"]!;
        Assert.Equal("posted", info["status"]!.GetValue<string>());

        var entry = Assert.Single(await EntriesAsync(s, claim.Id));
        Assert.Equal(info["number"]!.GetValue<string>(), entry.Number);
        Assert.Equal(("hr-expense", JournalEntry.Statuses.Posted, s.CompanyId), (entry.Source, entry.Status, entry.CompanyId));
        await AssertLinesAsync(s, entry, ("770", 1000m, 0m), ("191", 200m, 0m), ("335", 0m, 1200m));
        var listed = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={claim.Id}"))!.Items;
        Assert.Equal(entry.Id, Assert.Single(listed).Id);

        var text = (await admin.GetStringAsync($"{Journal}/{entry.Id}"));
        Assert.DoesNotContain("Gizli beyan", text);
        Assert.DoesNotContain("Sinan", text);

        // Tekrar onay 409 döner, ikinci fiş yazılmaz.
        var again = await ApproveClaimAsync(manager, approved);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(await EntriesAsync(s, claim.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Claim_approval_is_rolled_back_when_the_expense_account_is_missing_or_passive(bool passive)
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        if (passive)
        {
            var account = Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Ledger}?search=770&pageSize=100"))!.Items,
                a => a.Values["code"]!.GetValue<string>() == "770");
            var put = await admin.PutAsJsonAsync($"{Ledger}/{account.Id}", new RecordWriteRequest(new JsonObject { ["status"] = "passive" }, account.Version));
            Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        }
        else
        {
            await SetSettingAsync(admin, MapHr, "999");
        }

        var claim = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);
        var response = await ApproveClaimAsync(manager, claim);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, body);

        var after = await GetAsync(admin, $"{Claims}/{claim.Id}");
        Assert.Equal(("submitted", claim.Version), (after.Values["status"]!.GetValue<string>(), after.Version));
        Assert.Empty(await EntriesAsync(s, claim.Id));
        Assert.True(body.Contains(passive ? "770" : "999"), body); // ADR-0077: ileti eksik hesabı söyler
    }

    [Fact]
    public async Task Approving_with_a_stale_version_leaves_no_entry()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var claim = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);

        var response = await ApproveClaimAsync(manager, claim with { Version = claim.Version + 100 });
        Assert.False(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Empty(await EntriesAsync(s, claim.Id));
        Assert.Equal("submitted", (await GetAsync(admin, $"{Claims}/{claim.Id}")).Values["status"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("auto-post-off", "TRY")]
    [InlineData("source-off", "TRY")]
    [InlineData("currency", "EUR")]
    [InlineData("no-chart", "TRY")]
    [InlineData("no-module", "TRY")]
    public async Task Claim_approval_succeeds_without_an_entry_when_posting_is_skipped(string reason, string currency)
    {
        var s = await SetUpAsync(accounting: reason != "no-module");
        using var admin = await LoginAsync(s.Admin);
        if (reason is not ("no-chart" or "no-module"))
        {
            await LoadTemplateAsync(admin, null);
        }

        if (reason is not ("auto-post-off" or "no-module"))
        {
            await SetSettingAsync(admin, AutoPost, "true");
        }

        if (reason == "source-off")
        {
            await SetSettingAsync(admin, SourceHr, "false");
        }

        var claim = await SubmittedClaimAsync(s, currency);
        using var manager = await LoginAsync(s.Manager);
        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));

        Assert.Equal("approved", approved.Values["status"]!.GetValue<string>());
        AssertSkipped(approved);
        Assert.Empty(await EntriesAsync(s, claim.Id));
    }

    [Fact]
    public async Task With_two_charts_the_claim_entry_goes_to_the_configured_company_only()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var other = await factory.CreateCompanyAsync(s.TenantId);
        await LoadTemplateAsync(admin, other.Id);

        var first = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);
        var skipped = await OkAsync(await ApproveClaimAsync(manager, first));
        AssertSkipped(skipped);
        Assert.Empty(await EntriesAsync(s, first.Id));

        await SetSettingAsync(admin, ExpenseCompany, other.Id.ToString());
        var second = await ClaimAsync(s);
        await OkAsync(await ApproveClaimAsync(manager, second));
        Assert.Equal(other.Id, Assert.Single(await EntriesAsync(s, second.Id)).CompanyId);
    }

    [Fact]
    public async Task The_expense_company_setting_rejects_foreign_and_malformed_values()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var admin = await LoginAsync(a.Admin);
        foreach (string value in new[] { b.CompanyId.ToString(), Guid.NewGuid().ToString(), "sirket" })
        {
            var response = await PutSettingAsync(admin, ExpenseCompany, value);
            Assert.False(response.IsSuccessStatusCode, $"{value}: {(int)response.StatusCode}");
            Assert.True((int)response.StatusCode < 500, await response.Content.ReadAsStringAsync());
        }

        await SetSettingAsync(admin, ExpenseCompany, a.CompanyId.ToString());
    }

    [Fact]
    public async Task The_claim_entry_is_isolated_per_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await AccountingAdminAsync(a);
        using var adminB = await AccountingAdminAsync(b);
        await SetSettingAsync(adminB, MapHr, "999"); // B'nin ayarı A'nın fişini etkilemez.
        var claim = await SubmittedClaimAsync(a);
        using var manager = await LoginAsync(a.Manager);
        await OkAsync(await ApproveClaimAsync(manager, claim));

        var entry = Assert.Single(await EntriesAsync(a, claim.Id));
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={claim.Id}"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
        Assert.Empty(await EntriesAsync(b, claim.Id));
    }

    [Fact]
    public async Task Only_an_approver_can_trigger_the_entry_and_approval_does_not_grant_journal_access()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var claim = await SubmittedClaimAsync(s);

        using var staff = await LoginAsync(s.Staff);
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveClaimAsync(staff, claim)).StatusCode);
        Assert.Empty(await EntriesAsync(s, claim.Id));

        using var manager = await LoginAsync(s.Manager);
        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));
        Assert.False(string.IsNullOrEmpty(approved.Values["journal"]!["number"]!.GetValue<string>()));
        var entry = Assert.Single(await EntriesAsync(s, claim.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"{Journal}?sourceId={claim.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
    }

    [Fact]
    public async Task Paying_a_claim_posts_the_payment_entry_from_the_bank_by_default()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var claim = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);
        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));

        var paid = await OkAsync(await PayClaimAsync(admin, approved, null));
        Assert.Equal(("paid", "bank"), (paid.Values["status"]!.GetValue<string>(), paid.Values["paymentMethod"]!.GetValue<string>()));
        Assert.Equal("posted", paid.Values["journal"]!["status"]!.GetValue<string>());

        var entry = Assert.Single(await EntriesAsync(s, claim.Id), e => e.Source == "hr-expense-payment");
        Assert.Equal((JournalEntry.Statuses.Posted, s.CompanyId), (entry.Status, entry.CompanyId));
        await AssertLinesAsync(s, entry, ("335", 1200m, 0m), ("102", 0m, 1200m));
    }

    [Fact]
    public async Task Paying_with_an_unknown_method_is_rejected_and_the_claim_stays_approved()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var claim = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);
        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));

        var response = await PayClaimAsync(admin, approved, "cek");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("approved", (await GetAsync(admin, $"{Claims}/{claim.Id}")).Values["status"]!.GetValue<string>());
        Assert.Single(await EntriesAsync(s, claim.Id));
    }

    [Fact]
    public async Task Paying_in_cash_credits_the_cash_account()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var approved = await ApprovedClaimAsync(s);

        var paid = await OkAsync(await PayClaimAsync(admin, approved, "cash"));

        Assert.Equal("cash", paid.Values["paymentMethod"]!.GetValue<string>());
        var entry = Assert.Single(await EntriesAsync(s, approved.Id), e => e.Source == "hr-expense-payment");
        await AssertLinesAsync(s, entry, ("335", 1200m, 0m), ("100", 0m, 1200m));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Payment_is_rolled_back_when_the_bank_account_is_missing_or_passive(bool passive)
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var approved = await ApprovedClaimAsync(s);
        if (passive)
        {
            var account = Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Ledger}?search=102&pageSize=100"))!.Items,
                a => a.Values["code"]!.GetValue<string>() == "102");
            var put = await admin.PutAsJsonAsync($"{Ledger}/{account.Id}", new RecordWriteRequest(new JsonObject { ["status"] = "passive" }, account.Version));
            Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        }
        else
        {
            await SetSettingAsync(admin, "accounting.journal.map.bank", "999");
        }

        var response = await PayClaimAsync(admin, approved, "bank");

        Assert.True(response.StatusCode == HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        var after = await GetAsync(admin, $"{Claims}/{approved.Id}");
        Assert.Equal(("approved", approved.Version), (after.Values["status"]!.GetValue<string>(), after.Version));
        Assert.Null(after.Values["paymentMethod"]?.GetValue<string>());
        Assert.Equal("hr-expense", Assert.Single(await EntriesAsync(s, approved.Id)).Source);
    }

    [Fact]
    public async Task Paying_a_claim_without_an_accrual_entry_succeeds_and_skips_the_payment_entry()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        await LoadTemplateAsync(admin, null);
        var approved = await ApprovedClaimAsync(s); // otomatik fiş kapalı
        await SetSettingAsync(admin, AutoPost, "true");

        var paid = await OkAsync(await PayClaimAsync(admin, approved, null));

        Assert.Equal("paid", paid.Values["status"]!.GetValue<string>());
        AssertSkipped(paid);
        Assert.Empty(await EntriesAsync(s, approved.Id));
    }

    [Fact]
    public async Task Paying_again_with_a_stale_version_conflicts_and_keeps_a_single_payment_entry()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var approved = await ApprovedClaimAsync(s);
        await OkAsync(await PayClaimAsync(admin, approved, "bank"));

        var again = await PayClaimAsync(admin, approved, "cash");

        Assert.True(again.StatusCode == HttpStatusCode.Conflict, await again.Content.ReadAsStringAsync());
        Assert.Single(await EntriesAsync(s, approved.Id), e => e.Source == "hr-expense-payment");
        Assert.Equal("bank", (await GetAsync(admin, $"{Claims}/{approved.Id}")).Values["paymentMethod"]!.GetValue<string>());
    }

    [Fact]
    public async Task Paying_needs_the_pay_permission_and_stays_in_the_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await AccountingAdminAsync(a);
        using var adminB = await AccountingAdminAsync(b);
        var approved = await ApprovedClaimAsync(a);
        using var staff = await LoginAsync(a.Staff);
        using var manager = await LoginAsync(a.Manager);

        Assert.Equal(HttpStatusCode.Forbidden, (await PayClaimAsync(staff, approved, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PayClaimAsync(manager, approved, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PayClaimAsync(adminB, approved, null)).StatusCode);

        Assert.Equal("approved", (await GetAsync(adminA, $"{Claims}/{approved.Id}")).Values["status"]!.GetValue<string>());
        Assert.Equal("hr-expense", Assert.Single(await EntriesAsync(a, approved.Id)).Source);
        Assert.Empty(await EntriesAsync(b, approved.Id));
    }

    [Fact]
    public async Task The_payment_method_cannot_be_written_through_the_record_update()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var claim = await ClaimAsync(s);
        var draft = await PostAsync(admin, Claims, ClaimValues(s));

        foreach (var record in new[] { claim, draft })
        {
            var response = await admin.PutAsJsonAsync($"{Claims}/{record.Id}",
                new RecordWriteRequest(new JsonObject { ["paymentMethod"] = "cash" }, record.Version));

            Assert.True((int)response.StatusCode < 500, await response.Content.ReadAsStringAsync());
            Assert.Null((await GetAsync(admin, $"{Claims}/{record.Id}")).Values["paymentMethod"]?.GetValue<string>());
        }
    }

    // --- Sefer ---

    [Fact]
    public async Task Approving_a_trip_expense_posts_to_the_trips_company()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        await SetSettingAsync(admin, SourceTrip, "true");
        var other = await factory.CreateCompanyAsync(s.TenantId);
        await LoadTemplateAsync(admin, other.Id);
        await SetSettingAsync(admin, ExpenseCompany, other.Id.ToString()); // sefer bu ayara bakmaz

        var expense = await TripExpenseAsync(admin);
        var approved = await OkAsync(await ApproveTripAsync(admin, expense));
        Assert.Equal("posted", approved.Values["journal"]!["status"]!.GetValue<string>());

        var entry = Assert.Single(await EntriesAsync(s, expense.Id));
        Assert.Equal(("trip-expense", s.CompanyId), (entry.Source, entry.CompanyId));
        Assert.Equal(Today, entry.EntryDate);
        await AssertLinesAsync(s, entry, ("740", 1000m, 0m), ("191", 200m, 0m), ("336", 0m, 1200m));
    }

    [Fact]
    public async Task Trip_expense_is_skipped_by_default_and_a_reader_cannot_approve()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var expense = await TripExpenseAsync(admin);

        using var staff = await LoginAsync(s.Staff);
        var forbidden = await ApproveTripAsync(staff, expense);
        Assert.True(forbidden.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{(int)forbidden.StatusCode}");

        var approved = await OkAsync(await ApproveTripAsync(admin, expense));
        AssertSkipped(approved);
        Assert.Empty(await EntriesAsync(s, expense.Id));
    }

    [Fact]
    public async Task Trip_expense_approval_is_rolled_back_when_the_account_is_missing()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        await SetSettingAsync(admin, SourceTrip, "true");
        await SetSettingAsync(admin, "accounting.journal.map.expense-trip", "999");
        var expense = await TripExpenseAsync(admin);

        var response = await ApproveTripAsync(admin, expense);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, body);
        var after = await GetAsync(admin, $"{TripExpenses}/{expense.Id}");
        Assert.Equal(("pending", expense.Version), (after.Values["status"]!.GetValue<string>(), after.Version));
        Assert.Empty(await EntriesAsync(s, expense.Id));
        Assert.Contains("999", body);
    }

    // --- Filo ---

    [Fact]
    public async Task Maintenance_entry_is_replaced_at_the_original_date_and_reversed_on_delete()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var performed = Today.AddDays(-30);
        var record = await MaintenanceAsync(admin, performed, 1000m);

        var first = Assert.Single(await EntriesAsync(s, record.Id));
        Assert.Equal(("fleet-maintenance", performed, s.CompanyId), (first.Source, first.EntryDate, first.CompanyId));
        await AssertLinesAsync(s, first, ("740", 1000m, 0m), ("320", 0m, 1000m));

        // Mali olmayan alan fiş yazmaz.
        record = await UpdateAsync(admin, record, new JsonObject { ["description"] = "Balata" });
        Assert.Single(await EntriesAsync(s, record.Id));

        // Bayat sürüm: ters kayıt da yazılmaz.
        var stale = await admin.PutAsJsonAsync($"{Maintenance}/{record.Id}", new RecordWriteRequest(new JsonObject { ["cost"] = 7m }, record.Version + 100));
        Assert.False(stale.IsSuccessStatusCode);
        Assert.Single(await EntriesAsync(s, record.Id));

        record = await UpdateAsync(admin, record, new JsonObject { ["cost"] = 1500m });
        var entries = await EntriesAsync(s, record.Id);
        Assert.Equal(3, entries.Count);
        var reversal = Assert.Single(entries, e => e.ReversalOfId == first.Id);
        Assert.Equal(performed, reversal.EntryDate);
        var current = Assert.Single(entries, e => e.ReversalOfId is null && e.Status == JournalEntry.Statuses.Posted);
        Assert.Equal(1500m, current.TotalDebit);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Maintenance}/{record.Id}?version={record.Version}")).StatusCode);
        entries = await EntriesAsync(s, record.Id);
        Assert.Equal(4, entries.Count);
        await AssertNetZeroAsync(entries);
    }

    [Theory]
    [InlineData("currency")]
    [InlineData("cost")]
    public async Task Switching_to_foreign_currency_or_clearing_the_cost_reverses_without_a_new_entry(string change)
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var record = await MaintenanceAsync(admin, Today.AddDays(-3), 800m);

        record = await UpdateAsync(admin, record, change == "currency" ? new JsonObject { ["currency"] = "EUR" } : new JsonObject { ["cost"] = null });
        var entries = await EntriesAsync(s, record.Id);
        Assert.Equal(2, entries.Count);
        await AssertNetZeroAsync(entries);

        // Yeniden TRY tutar girilince tek geçerli fiş oluşur.
        record = await UpdateAsync(admin, record, new JsonObject { ["currency"] = "TRY", ["cost"] = 900m });
        entries = await EntriesAsync(s, record.Id);
        Assert.Equal(900m, Assert.Single(entries, e => e.ReversalOfId is null && e.Status == JournalEntry.Statuses.Posted).TotalDebit);
    }

    [Fact]
    public async Task A_record_that_never_had_an_entry_gets_one_only_when_the_cost_is_first_entered()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var withCost = await MaintenanceAsync(admin, Today.AddDays(-3), 500m);
        var withoutCost = await MaintenanceAsync(admin, Today.AddDays(-3), null);
        Assert.Empty(await EntriesAsync(s, withCost.Id));
        await SetSettingAsync(admin, SourceFleet, "true");

        await UpdateAsync(admin, withCost, new JsonObject { ["cost"] = 750m });
        Assert.Empty(await EntriesAsync(s, withCost.Id));

        await UpdateAsync(admin, withoutCost, new JsonObject { ["cost"] = 600m, ["currency"] = "TRY" });
        Assert.Equal(600m, Assert.Single(await EntriesAsync(s, withoutCost.Id)).TotalDebit);
    }

    [Fact]
    public async Task Maintenance_writes_are_rolled_back_when_the_account_is_missing()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var record = await MaintenanceAsync(admin, Today.AddDays(-3), 400m);
        await SetSettingAsync(admin, MapFleet, "999");

        var update = await admin.PutAsJsonAsync($"{Maintenance}/{record.Id}", new RecordWriteRequest(new JsonObject { ["cost"] = 450m }, record.Version));
        var body = await update.Content.ReadAsStringAsync();
        Assert.True(update.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        Assert.Contains("\"journal\"", body);
        Assert.Equal(400m, (await GetAsync(admin, $"{Maintenance}/{record.Id}")).Values["cost"]!.GetValue<decimal>());
        Assert.Equal(JournalEntry.Statuses.Posted, Assert.Single(await EntriesAsync(s, record.Id)).Status);

        var vehicle = await PostAsync(admin, Vehicles, new JsonObject { ["plate"] = "34MSR99" });
        var create = await admin.PostAsJsonAsync(Maintenance, new RecordWriteRequest(MaintenanceValues(vehicle.Id, Today.AddDays(-2), 100m)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, create.StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>($"{Maintenance}?vehicleId={vehicle.Id}"))!.Items);
    }

    [Fact]
    public async Task Maintenance_entries_need_write_permission_and_stay_in_their_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await FleetAccountingAsync(a);
        using var adminB = await FleetAccountingAsync(b);
        var record = await MaintenanceAsync(adminA, Today.AddDays(-3), 300m);
        var entry = Assert.Single(await EntriesAsync(a, record.Id));

        using var staff = await LoginAsync(a.Staff);
        var vehicleId = record.Values["vehicleId"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync(Maintenance,
            new RecordWriteRequest(MaintenanceValues(Guid.Parse(vehicleId), Today, 10m)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.DeleteAsync($"{Maintenance}/{record.Id}?version={record.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.DeleteAsync($"{Maintenance}/{record.Id}?version={record.Version}")).StatusCode);
        Assert.Equal(JournalEntry.Statuses.Posted, Assert.Single(await EntriesAsync(a, record.Id)).Status);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={record.Id}"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_record_whose_entry_was_reversed_by_hand_does_not_reverse_again()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var record = await MaintenanceAsync(admin, Today, 250m);
        var entry = Assert.Single(await EntriesAsync(s, record.Id));
        var reverse = await admin.PostAsJsonAsync($"/api/accounting/journal-entries/{entry.Id}/reverse",
            new ReverseJournalRequest((await GetAsync(admin, $"{Journal}/{entry.Id}")).Version, "Elle ters"));
        Assert.True(reverse.StatusCode == HttpStatusCode.OK, await reverse.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Maintenance}/{record.Id}?version={record.Version}")).StatusCode);
        var entries = await EntriesAsync(s, record.Id);
        Assert.Equal(2, entries.Count);
        await AssertNetZeroAsync(entries);
    }

    // --- Şirket alanı (ADR-0077 K5) ---

    [Fact]
    public async Task The_claims_company_wins_over_the_expense_company_setting()
    {
        var s = await SetUpAsync();
        using var admin = await AccountingAdminAsync(s);
        var other = await SecondCompanyAsync(s, admin, chart: true, s.Staff);
        await SetSettingAsync(admin, ExpenseCompany, s.CompanyId.ToString());

        var claim = await ClaimAsync(s, extra: new JsonObject { ["companyId"] = other.ToString() });
        Assert.Equal(other.ToString(), CompanyOf(claim));
        using var manager = await LoginAsync(s.Manager);
        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));

        Assert.Equal("posted", approved.Values["journal"]!["status"]!.GetValue<string>());
        Assert.Equal(other, Assert.Single(await EntriesAsync(s, claim.Id)).CompanyId);
    }

    [Fact]
    public async Task The_maintenance_company_wins_over_the_expense_company_setting()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var other = await SecondCompanyAsync(s, admin, chart: true);
        await SetSettingAsync(admin, ExpenseCompany, s.CompanyId.ToString());

        var record = await MaintenanceAsync(admin, Today, 500m, new JsonObject { ["companyId"] = other.ToString() });

        Assert.Equal(other.ToString(), CompanyOf(record));
        Assert.Equal(other, Assert.Single(await EntriesAsync(s, record.Id)).CompanyId);
    }

    [Fact]
    public async Task An_explicit_null_company_uses_the_configured_company()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var other = await SecondCompanyAsync(s, admin, chart: true, s.Staff);
        await SetSettingAsync(admin, ExpenseCompany, other.ToString());

        var claim = await ClaimAsync(s, extra: new JsonObject { ["companyId"] = null });
        Assert.Null(CompanyOf(claim));
        using var manager = await LoginAsync(s.Manager);
        await OkAsync(await ApproveClaimAsync(manager, claim));
        Assert.Equal(other, Assert.Single(await EntriesAsync(s, claim.Id)).CompanyId);

        var record = await MaintenanceAsync(admin, Today, 100m, new JsonObject { ["companyId"] = null });
        Assert.Null(CompanyOf(record));
        Assert.Equal(other, Assert.Single(await EntriesAsync(s, record.Id)).CompanyId);
    }

    [Fact]
    public async Task With_one_accessible_company_an_omitted_company_is_filled_in()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        var claim = await ClaimAsync(s);
        var record = await MaintenanceAsync(admin, Today, 100m);
        Assert.Equal(s.CompanyId.ToString(), CompanyOf(claim));
        Assert.Equal(s.CompanyId.ToString(), CompanyOf(record));

        // Açıkça null boş kalır; çok şirkette anahtar yoksa da boş kalır.
        Assert.Null(CompanyOf(await MaintenanceAsync(admin, Today, 100m, new JsonObject { ["companyId"] = null })));
        await factory.CreateCompanyAsync(s.TenantId);
        using var again = await LoginAsync(s.Admin);
        Assert.Null(CompanyOf(await MaintenanceAsync(again, Today, 100m)));
    }

    [Fact]
    public async Task A_company_without_a_chart_skips_the_entry_instead_of_using_another_company()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var other = await SecondCompanyAsync(s, admin, chart: false, s.Staff);
        await SetSettingAsync(admin, ExpenseCompany, s.CompanyId.ToString());

        var claim = await ClaimAsync(s, extra: new JsonObject { ["companyId"] = other.ToString() });
        using var manager = await LoginAsync(s.Manager);
        var approved = await OkAsync(await ApproveClaimAsync(manager, claim));
        Assert.Equal("approved", approved.Values["status"]!.GetValue<string>());
        AssertSkipped(approved);
        Assert.Empty(await EntriesAsync(s, claim.Id));

        var record = await MaintenanceAsync(admin, Today, 100m, new JsonObject { ["companyId"] = other.ToString() });
        Assert.Empty(await EntriesAsync(s, record.Id));
    }

    [Fact]
    public async Task Changing_the_maintenance_company_reverses_and_posts_to_the_new_company()
    {
        var s = await SetUpAsync();
        using var admin = await FleetAccountingAsync(s);
        var other = await SecondCompanyAsync(s, admin, chart: true);
        var record = await MaintenanceAsync(admin, Today, 700m, new JsonObject { ["companyId"] = s.CompanyId.ToString() });
        var first = Assert.Single(await EntriesAsync(s, record.Id));
        Assert.Equal(s.CompanyId, first.CompanyId);

        await UpdateAsync(admin, record, new JsonObject { ["companyId"] = other.ToString() });

        var entries = await EntriesAsync(s, record.Id);
        Assert.Equal(3, entries.Count);
        Assert.Equal(s.CompanyId, Assert.Single(entries, e => e.ReversalOfId == first.Id).CompanyId);
        var current = Assert.Single(entries, e => e.ReversalOfId is null && e.Status == JournalEntry.Statuses.Posted);
        Assert.Equal((other, 700m), (current.CompanyId, current.TotalDebit));
    }

    [Fact]
    public async Task Another_tenants_or_unknown_company_is_rejected_with_a_company_field_error()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var admin = await LoginAsync(a.Admin);
        using var staff = await LoginAsync(a.Staff);
        var claim = await PostAsync(staff, Claims, ClaimValues(a));
        var record = await MaintenanceAsync(admin, Today, 100m);
        var vehicle = await PostAsync(admin, Vehicles, new JsonObject { ["plate"] = "34SRK01" });

        foreach (Guid foreign in new[] { b.CompanyId, Guid.NewGuid() })
        {
            var values = ClaimValues(a);
            values["companyId"] = foreign.ToString();
            await AssertCompanyErrorAsync(await staff.PostAsJsonAsync(Claims, new RecordWriteRequest(values)));
            await AssertCompanyErrorAsync(await staff.PutAsJsonAsync($"{Claims}/{claim.Id}",
                new RecordWriteRequest(new JsonObject { ["companyId"] = foreign.ToString() }, claim.Version)));

            var maintenance = MaintenanceValues(vehicle.Id, Today, 100m);
            maintenance["companyId"] = foreign.ToString();
            await AssertCompanyErrorAsync(await admin.PostAsJsonAsync(Maintenance, new RecordWriteRequest(maintenance)));
            await AssertCompanyErrorAsync(await admin.PutAsJsonAsync($"{Maintenance}/{record.Id}",
                new RecordWriteRequest(new JsonObject { ["companyId"] = foreign.ToString() }, record.Version)));
        }

        Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>($"{Claims}?employeeId={a.StaffEmployee}"))!.Items);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>($"{Maintenance}?vehicleId={vehicle.Id}"))!.Items);
        Assert.Equal(a.CompanyId.ToString(), CompanyOf(await GetAsync(admin, $"{Claims}/{claim.Id}")));
        Assert.Equal(a.CompanyId.ToString(), CompanyOf(await GetAsync(admin, $"{Maintenance}/{record.Id}")));
    }

    [Fact]
    public async Task A_user_cannot_select_an_inaccessible_company_but_may_keep_or_clear_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        Guid other = (await factory.CreateCompanyAsync(s.TenantId)).Id;
        var writer = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, [Fleet.MaintenanceRead, Fleet.MaintenanceWrite, Fleet.VehiclesRead], writer);
        await AssignAsync(s, writer, s.CompanyId);
        await AssignAsync(s, s.Staff, s.CompanyId);

        using var staff = await LoginAsync(s.Staff);
        var claimValues = ClaimValues(s);
        claimValues["companyId"] = other.ToString();
        await AssertCompanyErrorAsync(await staff.PostAsJsonAsync(Claims, new RecordWriteRequest(claimValues)));
        var claim = await PostAsync(staff, Claims, ClaimValues(s));
        await AssertCompanyErrorAsync(await staff.PutAsJsonAsync($"{Claims}/{claim.Id}",
            new RecordWriteRequest(new JsonObject { ["companyId"] = other.ToString() }, claim.Version)));

        // Yöneticinin atadığı erişilemez şirket: değişmeden gönderilebilir, temizlenebilir.
        var record = await MaintenanceAsync(admin, Today, 100m, new JsonObject { ["companyId"] = other.ToString() });
        using var client = await LoginAsync(writer);
        var values = MaintenanceValues(Guid.Parse(record.Values["vehicleId"]!.GetValue<string>()), Today, 100m);
        values["companyId"] = other.ToString();
        await AssertCompanyErrorAsync(await client.PostAsJsonAsync(Maintenance, new RecordWriteRequest(values)));
        record = await UpdateAsync(client, record, new JsonObject { ["companyId"] = other.ToString(), ["description"] = "Balata" });
        Assert.Equal(other.ToString(), CompanyOf(record));
        record = await UpdateAsync(client, record, new JsonObject { ["companyId"] = null });
        Assert.Null(CompanyOf(record));
        await AssertCompanyErrorAsync(await client.PutAsJsonAsync($"{Maintenance}/{record.Id}",
            new RecordWriteRequest(new JsonObject { ["companyId"] = other.ToString() }, record.Version)));
    }

    [Fact]
    public async Task The_company_of_a_submitted_claim_cannot_be_changed()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var claim = await ClaimAsync(s);
        using var staff = await LoginAsync(s.Staff);

        var response = await staff.PutAsJsonAsync($"{Claims}/{claim.Id}",
            new RecordWriteRequest(new JsonObject { ["companyId"] = null }, claim.Version));

        Assert.True((int)response.StatusCode is >= 400 and < 500, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var after = await GetAsync(admin, $"{Claims}/{claim.Id}");
        Assert.Equal((s.CompanyId.ToString(), claim.Version), (CompanyOf(after), after.Version));
    }

    // --- yardımcılar ---

    private static string? CompanyOf(RecordResponse record) => record.Values["companyId"]?.GetValue<string>();

    private static JsonObject ClaimValues(Setup s, string currency = "TRY") =>
        new() { ["employeeId"] = s.StaffEmployee.ToString(), ["title"] = "Gizli beyan", ["currency"] = currency };

    private static async Task AssertCompanyErrorAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode} {body}");
        Assert.Equal(["companyId"], JsonNode.Parse(body)!["errors"]!.AsObject().Select(e => e.Key));
    }

    private async Task AssignAsync(Setup s, ModulixUser user, Guid companyId) =>
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(user.Id, s.TenantId), companyId);

    /// <summary>İkinci şirketi açar; verilen kullanıcıları her iki şirkette görevlendirir (çok şirkette görevsiz üye hiçbirine erişemez).</summary>
    private async Task<Guid> SecondCompanyAsync(Setup s, HttpClient admin, bool chart, params ModulixUser[] assigned)
    {
        Guid other = (await factory.CreateCompanyAsync(s.TenantId)).Id;
        if (chart)
        {
            await LoadTemplateAsync(admin, other);
        }

        foreach (ModulixUser user in assigned)
        {
            await AssignAsync(s, user, s.CompanyId);
            await AssignAsync(s, user, other);
        }

        return other;
    }

    private sealed record Setup(
        Modulix.Core.Platform.Tenant Tenant, Guid CompanyId, ModulixUser Admin, ModulixUser Manager, ModulixUser Staff, Guid StaffEmployee)
    {
        public Guid TenantId => Tenant.Id;
    }

    private async Task<Setup> SetUpAsync(bool accounting = true)
    {
        var tenant = await factory.CreateTenantAsync();
        foreach (string module in new[] { "hr", "logistics", "fleet" })
        {
            await factory.SetModuleAsync(tenant.Id, module, enabled: true);
        }

        if (accounting)
        {
            await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        }

        var company = await factory.CreateCompanyAsync(tenant.Id, isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var staff = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, [EmployeesRead, ExpensesRead, ExpensesRequest, ExpensesApprove], Scope.Own, manager);
        await factory.CreateRoleAsync(tenant.Id,
            [EmployeesRead, ExpensesRead, ExpensesRequest, Logistics.ExpensesRead, Fleet.MaintenanceRead, Fleet.VehiclesRead], Scope.Own, staff);

        using var client = await LoginAsync(admin);
        var managerCard = await EmployeeAsync(client, "Melek", "Yönetir", manager.Id, null);
        var staffCard = await EmployeeAsync(client, "Sinan", "Çalışır", staff.Id, managerCard);
        return new Setup(tenant, company.Id, admin, manager, staff, staffCard);
    }

    /// <summary>Hesap planı varsayılan şirkete yüklü, otomatik fiş açık yönetici istemcisi.</summary>
    private async Task<HttpClient> AccountingAdminAsync(Setup s)
    {
        var client = await LoginAsync(s.Admin);
        await LoadTemplateAsync(client, null);
        await SetSettingAsync(client, AutoPost, "true");
        return client;
    }

    private async Task<HttpClient> FleetAccountingAsync(Setup s)
    {
        var client = await AccountingAdminAsync(s);
        await SetSettingAsync(client, SourceFleet, "true");
        return client;
    }

    private static async Task<Guid> EmployeeAsync(HttpClient client, string first, string last, Guid userId, Guid? manager)
    {
        var person = await PostAsync(client, People, new JsonObject { ["firstName"] = first, ["lastName"] = last });
        return (await PostAsync(client, Employees, new JsonObject
        {
            ["personId"] = person.Id.ToString(), ["hireDate"] = "2020-01-01", ["userId"] = userId.ToString(), ["managerEmployeeId"] = manager?.ToString(),
        })).Id;
    }

    /// <summary>Çalışanın 1.200 brüt / 200 KDV tutarlı, onaya gönderilmiş beyanı.</summary>
    private Task<RecordResponse> SubmittedClaimAsync(Setup s, string currency = "TRY") => ClaimAsync(s, currency);

    private async Task<RecordResponse> ClaimAsync(Setup s, string currency = "TRY", JsonObject? extra = null)
    {
        using var staff = await LoginAsync(s.Staff);
        var values = ClaimValues(s, currency);
        Merge(values, extra);
        var claim = await PostAsync(staff, Claims, values);
        await PostAsync(staff, ClaimLines, new JsonObject
        {
            ["claimId"] = claim.Id.ToString(), ["expenseDate"] = "2026-11-10", ["expenseTypeKey"] = "Hotel", ["amount"] = 1200m, ["vatAmount"] = 200m,
        });
        claim = await GetAsync(staff, $"{Claims}/{claim.Id}");
        return await OkAsync(await staff.PostAsJsonAsync($"/api/hr/expense-claims/{claim.Id}/actions", new RunHrActionRequest("submit", claim.Version, null)));
    }

    private async Task<RecordResponse> ApprovedClaimAsync(Setup s)
    {
        var claim = await SubmittedClaimAsync(s);
        using var manager = await LoginAsync(s.Manager);
        return await OkAsync(await ApproveClaimAsync(manager, claim));
    }

    private static Task<HttpResponseMessage> ApproveClaimAsync(HttpClient client, RecordResponse claim) =>
        client.PostAsJsonAsync($"/api/hr/expense-claims/{claim.Id}/actions", new RunHrActionRequest("approve", claim.Version, null));

    private static Task<HttpResponseMessage> PayClaimAsync(HttpClient client, RecordResponse claim, string? method) =>
        client.PostAsJsonAsync($"/api/hr/expense-claims/{claim.Id}/actions", new RunHrActionRequest("pay", claim.Version, null, method));

    private static async Task<RecordResponse> TripExpenseAsync(HttpClient client)
    {
        string today = Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var trip = await PostAsync(client, Trips, new JsonObject { ["plannedStart"] = today });
        return await PostAsync(client, TripExpenses, new JsonObject
        {
            ["tripId"] = trip.Id.ToString(), ["kindKey"] = "Toll", ["description"] = "Köprü", ["expenseDate"] = today,
            ["amount"] = 1200, ["vatAmount"] = 200, ["currency"] = "TRY",
        });
    }

    private static Task<HttpResponseMessage> ApproveTripAsync(HttpClient client, RecordResponse expense) =>
        client.PostAsJsonAsync($"/api/logistics/expenses/{expense.Id}/actions", new RunLogisticsActionRequest("approve", expense.Version, null));

    private static JsonObject MaintenanceValues(Guid vehicleId, DateOnly performedOn, decimal? cost)
    {
        var values = new JsonObject { ["vehicleId"] = vehicleId.ToString(), ["kindKey"] = "Repair", ["performedOn"] = performedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        if (cost is not null)
        {
            values["cost"] = cost;
            values["currency"] = "TRY";
        }

        return values;
    }

    private static void Merge(JsonObject values, JsonObject? extra)
    {
        foreach (var (key, value) in extra ?? [])
        {
            values[key] = value?.DeepClone();
        }
    }

    private static async Task<RecordResponse> MaintenanceAsync(HttpClient client, DateOnly performedOn, decimal? cost, JsonObject? extra = null)
    {
        var vehicle = await PostAsync(client, Vehicles, new JsonObject { ["plate"] = $"34M{Guid.NewGuid().GetHashCode() & 0xFFFF:D5}" });
        var values = MaintenanceValues(vehicle.Id, performedOn, cost);
        Merge(values, extra);
        return await PostAsync(client, Maintenance, values);
    }

    private static async Task<RecordResponse> UpdateAsync(HttpClient client, RecordResponse record, JsonObject values) =>
        await OkAsync(await client.PutAsJsonAsync($"{Maintenance}/{record.Id}", new RecordWriteRequest(values, record.Version)));

    private static void AssertSkipped(RecordResponse record)
    {
        var journal = record.Values["journal"]!;
        Assert.Equal("skipped", journal["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(journal["reasonKey"]!.GetValue<string>()));
    }

    private async Task<List<JournalEntry>> EntriesAsync(Setup s, Guid sourceId)
    {
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Set<JournalEntry>().AsNoTracking().Include(e => e.Lines)
            .Where(e => e.SourceId == sourceId || e.ReversalOfId != null && db.Set<JournalEntry>().Any(o => o.Id == e.ReversalOfId && o.SourceId == sourceId))
            .ToListAsync();
    }

    private async Task AssertLinesAsync(Setup s, JournalEntry entry, params (string Code, decimal Debit, decimal Credit)[] expected)
    {
        using IServiceScope scope = factory.OpenScope(s.TenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var codes = await db.Set<LedgerAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Code);
        Assert.Equal(expected.OrderBy(x => x.Code), entry.Lines.Select(l => (codes[l.LedgerAccountId], l.Debit, l.Credit)).OrderBy(x => x.Item1));
    }

    private static Task AssertNetZeroAsync(List<JournalEntry> entries)
    {
        Assert.All(entries.SelectMany(e => e.Lines).GroupBy(l => l.LedgerAccountId), g => Assert.Equal(g.Sum(l => l.Debit), g.Sum(l => l.Credit)));
        Assert.DoesNotContain(entries, e => e.ReversalOfId is null && e.Status == JournalEntry.Statuses.Posted);
        return Task.CompletedTask;
    }

    private static async Task LoadTemplateAsync(HttpClient client, Guid? companyId)
    {
        var response = await client.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(companyId));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> PutSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        return await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        var response = await PutSettingAsync(client, key, value);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
