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

    private static CustomerClassDefinition Class(string name) => new(string.Empty, name, true);

    private static object? Check(string field, params CustomerClassDefinition[] classes) =>
        SegmentationRecordStore.Check(classes, field, SegmentationRules.MethodManual);
}
