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
}
