using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Müşteri sınıfı kümesinin kuralları: ad zorunlu ve tekil, 2-10 etkin sınıf.</summary>
public class SegmentationRulesTests
{
    [Fact]
    public void Empty_set_is_allowed_only_while_class_is_not_the_pricing_field()
    {
        Assert.Null(Check(SegmentationRules.FieldCustomerGroup));
        Assert.NotNull(Check(SegmentationRules.FieldCustomerClass));
    }

    [Theory]
    [InlineData(SegmentationRules.MethodTurnoverShare)]
    [InlineData(SegmentationRules.MethodFixedAmount)]
    public void Automatic_method_requires_classes(string method) =>
        Assert.NotNull(SegmentationRecordStore.Check([], SegmentationRules.FieldCustomerGroup, method));

    [Theory]
    [InlineData("A", "")]
    [InlineData("A", "a")]
    [InlineData("İnci", "inci")]
    public void Blank_or_repeated_names_are_rejected(string first, string second) =>
        Assert.NotNull(Check(SegmentationRules.FieldCustomerClass, Class(first), Class(second)));

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void Between_two_and_ten_active_classes_are_required(int count, bool valid)
    {
        CustomerClassDefinition[] classes = [.. Enumerable.Range(1, count).Select(i => Class($"S{i}"))];
        Assert.Equal(valid, Check(SegmentationRules.FieldCustomerClass, classes) is null);
    }

    [Fact]
    public void Passive_classes_do_not_count() =>
        Assert.NotNull(Check(SegmentationRules.FieldCustomerClass, Class("A"), Class("B") with { Active = false }));

    [Theory]
    [InlineData(true, 80, 100)]
    [InlineData(false, 80, 90)]
    [InlineData(false, 100, 80)]
    [InlineData(false, 100, 100)]
    [InlineData(false, 0, 100)]
    public void Share_limits_must_rise_and_end_at_one_hundred(bool valid, int first, int last) =>
        Assert.Equal(valid, Limits(SegmentationRules.MethodTurnoverShare,
            Class("A") with { SharePercent = first }, Class("B") with { SharePercent = last }) is null);

    [Theory]
    [InlineData(true, 1000, 0)]
    [InlineData(false, 1000, 10)]
    [InlineData(false, 0, 1000)]
    [InlineData(false, 0, 0)]
    public void Amount_thresholds_must_fall_and_end_at_zero(bool valid, int first, int last) =>
        Assert.Equal(valid, Limits(SegmentationRules.MethodFixedAmount,
            Class("A") with { MinAmount = first }, Class("B") with { MinAmount = last }) is null);

    [Fact]
    public void Only_the_selected_method_and_active_classes_are_checked()
    {
        CustomerClassDefinition[] classes =
        [
            Class("A") with { SharePercent = 80 },
            Class("Pasif") with { Active = false },
            Class("B") with { SharePercent = 100 },
        ];
        Assert.Null(Limits(SegmentationRules.MethodTurnoverShare, classes));
        Assert.NotNull(Limits(SegmentationRules.MethodFixedAmount, classes));
        Assert.Null(Limits(SegmentationRules.MethodManual, classes));
    }

    private static object? Limits(string method, params CustomerClassDefinition[] classes) =>
        SegmentationRecordStore.Check(classes, SegmentationRules.FieldCustomerGroup, method);

    private static CustomerClassDefinition Class(string name) => new(string.Empty, name, true);

    private static object? Check(string field, params CustomerClassDefinition[] classes) =>
        SegmentationRecordStore.Check(classes, field, SegmentationRules.MethodManual);
}
