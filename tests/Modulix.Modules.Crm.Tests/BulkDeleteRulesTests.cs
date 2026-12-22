using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Toplu silme ölçütü kuralları: boş ölçüt, beyaz liste, kanonik metin ve özet, yaş eşiği, dönüştürülmüş müşteri adayı ayrımı.</summary>
public class BulkDeleteRulesTests
{
    private static BulkDeletePlan Valid(string type, string? criteria, int? age = null)
    {
        (BulkDeletePlan? plan, List<RecordFieldError> errors) = BulkDeleteRules.Plan(type, criteria, age);
        Assert.Empty(errors);
        return plan!;
    }

    private static List<RecordFieldError> Invalid(string? type, string? criteria, int? age = null)
    {
        (BulkDeletePlan? plan, List<RecordFieldError> errors) = BulkDeleteRules.Plan(type, criteria, age);
        Assert.Null(plan);
        Assert.NotEmpty(errors);
        return errors;
    }

    [Fact]
    public void Empty_criteria_without_age_is_rejected()
    {
        Assert.Contains(Invalid("activity", null), e => e.Field == "criteria");
        Assert.Contains(Invalid("lead", "  ;  "), e => e.Field == "criteria");
    }

    [Fact]
    public void Age_alone_is_a_valid_criteria()
    {
        BulkDeletePlan plan = Valid("activity", null, 12);
        Assert.Equal(12, plan.AgeMonths);
        Assert.Equal(string.Empty, plan.Criteria);
    }

    [Fact]
    public void Unknown_type_unknown_filter_and_bad_values_are_rejected()
    {
        Assert.Contains(Invalid("company", "status=New;"), e => e.Field == "entityType");
        Assert.Contains(Invalid("activity", "name=x;"), e => e.Field == "criteria");
        Assert.Contains(Invalid("activity", "status=Nope;"), e => e.Field == "criteria");
        Assert.Contains(Invalid("lead", "ownerId=not-a-guid;"), e => e.Field == "criteria");
        Assert.Contains(Invalid("lead", "status"), e => e.Field == "criteria");
        Assert.Contains(Invalid("lead", "status=New;status=Qualified;"), e => e.Field == "criteria");
    }

    [Fact]
    public void Age_is_limited_and_conflicts_with_an_explicit_created_before()
    {
        Assert.Contains(Invalid("activity", "status=Open;", 0), e => e.Field == "ageMonths");
        Assert.Contains(Invalid("activity", "status=Open;", BulkDeleteRules.MaxAgeMonths + 1), e => e.Field == "ageMonths");
        Assert.Contains(Invalid("activity", "createdBefore=2020-01-01T00:00:00Z;", 6), e => e.Field == "ageMonths");
    }

    [Fact]
    public void More_than_ten_filters_are_rejected()
    {
        string many = string.Concat(Enumerable.Range(0, 11).Select(i => $"status=New;"));
        Assert.Contains(Invalid("lead", many), e => e.Field == "criteria");
    }

    [Fact]
    public void Criteria_is_canonical_and_the_hash_is_stable_regardless_of_order()
    {
        BulkDeletePlan a = Valid("lead", "status=New; priority=High;");
        BulkDeletePlan b = Valid("lead", "priority=High;status=New");
        Assert.Equal(a.Criteria, b.Criteria);
        Assert.Equal(a.Hash, b.Hash);
        Assert.NotEqual(a.Hash, Valid("lead", "priority=High;status=Qualified;").Hash);
        Assert.NotEqual(a.Hash, Valid("lead", "priority=High;status=New;", 3).Hash);
        Assert.Equal(64, a.Hash.Length);
    }

    [Fact]
    public void The_age_threshold_is_the_start_of_today_minus_the_months_in_the_tenant_zone()
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        TenantDay day = new(new DateTimeOffset(2026, 12, 22, 21, 30, 0, TimeSpan.Zero), zone);

        // 22 Aralık 21:30 UTC, İstanbul'da 23 Aralık 00:30'dur.
        DateTimeOffset threshold = BulkDeleteRules.AgeThreshold(day, 6);

        Assert.Equal(new DateTimeOffset(2026, 6, 23, 0, 0, 0, TimeSpan.FromHours(3)), threshold);
    }

    [Fact]
    public void Age_becomes_the_store_created_before_filter_per_type()
    {
        DateTimeOffset threshold = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

        Dictionary<string, string> activity = BulkDeleteRules.StoreFilters(Valid("activity", null, 6), threshold);
        Assert.True(activity.ContainsKey("createdBefore"));

        Dictionary<string, string> lead = BulkDeleteRules.StoreFilters(Valid("lead", "status=New;", 6), threshold);
        Assert.True(lead.ContainsKey("receivedBefore"));
        Assert.False(lead.ContainsKey("createdBefore"));
    }

    [Fact]
    public void Converted_leads_are_excluded_from_the_deletable_sets_and_reported_separately()
    {
        BulkDeletePlan any = Valid("lead", "priority=High;");
        IReadOnlyList<Dictionary<string, string>> sets = BulkDeleteRules.DeletableFilterSets(any, null);
        Assert.Equal(LeadStatus.All.Count - 1, sets.Count);
        Assert.DoesNotContain(sets, s => s["status"] == LeadStatus.Converted);
        Assert.Equal(LeadStatus.Converted, BulkDeleteRules.ConvertedFilters(any, null)!["status"]);

        BulkDeletePlan converted = Valid("lead", $"status={LeadStatus.Converted};");
        Assert.Empty(BulkDeleteRules.DeletableFilterSets(converted, null));

        BulkDeletePlan open = Valid("lead", $"status={LeadStatus.New};");
        Assert.Single(BulkDeleteRules.DeletableFilterSets(open, null));
        Assert.Null(BulkDeleteRules.ConvertedFilters(open, null));
    }

    [Fact]
    public void Activities_have_a_single_deletable_set_and_no_converted_set()
    {
        BulkDeletePlan plan = Valid("activity", "status=Open;");
        Assert.Single(BulkDeleteRules.DeletableFilterSets(plan, null));
        Assert.Null(BulkDeleteRules.ConvertedFilters(plan, null));
    }

    [Fact]
    public void Each_type_requires_its_own_delete_permission()
    {
        Assert.Equal(CrmModule.Permissions.ActivitiesWrite, Valid("activity", "status=Open;").Type.DeletePermission);
        Assert.Equal(CrmModule.Permissions.LeadsDelete, Valid("lead", "status=New;").Type.DeletePermission);
    }

    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    [Fact]
    public void Daily_and_weekly_recurrence_step_past_now_and_skip_missed_slots()
    {
        DateTimeOffset slot = new(2027, 1, 10, 2, 0, 0, TimeSpan.Zero);

        Assert.Equal(slot.AddDays(1), BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Daily, slot, slot.AddMinutes(5), Utc));
        Assert.Equal(slot.AddDays(7), BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Weekly, slot, slot.AddMinutes(5), Utc));

        // Sistem günlerce kapalıydı: kaçırılan yuvalar geriye dönük çalışmaz, ilk gelecek yuva döner.
        Assert.Equal(slot.AddDays(5), BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Daily, slot, slot.AddDays(4).AddHours(3), Utc));
    }

    [Fact]
    public void Monthly_end_of_month_anchor_does_not_drift_after_a_short_month()
    {
        DateTimeOffset feb28 = new(2027, 2, 28, 2, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2027, 3, 31, 2, 0, 0, TimeSpan.Zero),
            BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Monthly, feb28, feb28.AddHours(1), Utc));
        // Ayın 15'inde planlanan iş kısa aydan etkilenmez.
        DateTimeOffset jan15 = new(2027, 1, 15, 2, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2027, 2, 15, 2, 0, 0, TimeSpan.Zero),
            BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Monthly, jan15, jan15.AddHours(1), Utc));
    }

    [Fact]
    public void Monthly_recurrence_uses_the_last_day_when_the_day_does_not_exist()
    {
        DateTimeOffset jan31 = new(2027, 1, 31, 2, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2027, 2, 28, 2, 0, 0, TimeSpan.Zero),
            BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Monthly, jan31, jan31.AddHours(1), Utc));
        // Artık yıl.
        Assert.Equal(new DateTimeOffset(2028, 2, 29, 2, 0, 0, TimeSpan.Zero),
            BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Monthly, new DateTimeOffset(2028, 1, 31, 2, 0, 0, TimeSpan.Zero), new DateTimeOffset(2028, 1, 31, 3, 0, 0, TimeSpan.Zero), Utc));
        // 30'u olmayan aydan sonra 31'li aya geçiş (yuva tabanından): ocak 31 → mart 31 (şubat atlanırsa).
        Assert.Equal(new DateTimeOffset(2027, 3, 31, 2, 0, 0, TimeSpan.Zero),
            BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Monthly, jan31, new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), Utc));
        Assert.Equal(new DateTimeOffset(2027, 4, 30, 2, 0, 0, TimeSpan.Zero),
            BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Monthly, new DateTimeOffset(2027, 3, 31, 2, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 31, 3, 0, 0, TimeSpan.Zero), Utc));
    }

    [Fact]
    public void Recurrence_keeps_the_local_time_of_day_in_the_tenant_zone_and_a_future_slot_is_kept()
    {
        TimeZoneInfo istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        DateTimeOffset slot = new(2027, 1, 10, 2, 0, 0, TimeSpan.FromHours(3));

        Assert.Equal(slot.AddDays(1), BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Daily, slot, slot.AddMinutes(1), istanbul));

        // Elle çalıştırma: planlanan yuva henüz gelmediyse korunur; yineleme yoksa sonraki yuva yoktur.
        Assert.Equal(slot, BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.Weekly, slot, slot.AddDays(-2), istanbul));
        Assert.Null(BulkDeleteRules.NextOccurrence(BulkDeleteRecurrence.None, slot, slot.AddDays(1), istanbul));
    }

    [Fact]
    public void Owner_stop_reasons_map_to_stable_codes()
    {
        Assert.Equal("owner-not-active-member", BulkDeleteRules.StopReasons.Of(Core.Contracts.Modules.OwnerRunStopReason.OwnerNotActiveMember));
        Assert.Equal("tenant-not-operational", BulkDeleteRules.StopReasons.Of(Core.Contracts.Modules.OwnerRunStopReason.TenantNotOperational));
        Assert.Equal("module-not-writable", BulkDeleteRules.StopReasons.Of(Core.Contracts.Modules.OwnerRunStopReason.ModuleNotWritable));
    }
}
