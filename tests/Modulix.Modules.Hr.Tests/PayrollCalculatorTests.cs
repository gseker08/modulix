using Modulix.Core.Contracts.Modules;
using Modulix.Modules.Hr.Payroll;

namespace Modulix.Modules.Hr.Tests;

/// <summary>
/// Bordro hesabı (ADR-0063): saf fonksiyon, mevzuat değerleri girdiden gelir (2026 şablonu). Beklenen değerler 2026 asgari ücret örneğiyle
/// doğrulanır: brüt 33.030,00 → net 28.075,50; gelir vergisi istisnası 4.211,33; damga vergisi istisnası 250,70 (veritabanı gerektirmez).
/// </summary>
public class PayrollCalculatorTests
{
    private static readonly PayrollParameters P2026 = PayrollParameterTemplates.ForYear(2026)!.Parameters;

    private static PayrollInput Input(
        decimal monthlyGross, decimal worked = 30m, decimal paidLeave = 0m, int daysInMonth = 30, decimal additions = 0m, decimal deductions = 0m,
        decimal previousGv = 0m, decimal previousMin = 0m) =>
        new(monthlyGross, worked, paidLeave, daysInMonth, additions, deductions, previousGv, previousMin, P2026);

    [Fact]
    public void Minimum_wage_nets_28075_50_with_both_exemptions()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(33_030m));

        Assert.Equal(33_030.00m, r.TotalGross);
        Assert.Equal(4_624.20m, r.SgkEmployee);
        Assert.Equal(330.30m, r.UnemploymentEmployee);
        Assert.Equal(28_075.50m, r.GvBase);
        Assert.Equal(4_211.33m, r.IncomeTax);
        Assert.Equal(4_211.33m, r.IncomeTaxExemption);
        Assert.Equal(250.70m, r.StampTaxExemption);
        Assert.Equal(0m, r.StampTax);
        Assert.Equal(28_075.50m, r.NetPay);
    }

    [Fact]
    public void Employer_cost_uses_discounted_sgk_rate_and_unemployment_on_the_base()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(33_030m));

        Assert.Equal(6_523.43m, r.SgkEmployer);
        Assert.Equal(660.60m, r.UnemploymentEmployer);
        Assert.Equal(40_214.03m, r.EmployerCost);
    }

    [Fact]
    public void Above_minimum_wage_pays_tax_and_stamp_on_the_difference()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(100_000m));

        Assert.Equal(85_000.00m, r.GvBase);
        Assert.Equal(12_750.00m, r.IncomeTax);
        Assert.Equal(4_211.33m, r.IncomeTaxExemption);
        Assert.Equal(508.30m, r.StampTax);
        Assert.Equal(75_953.03m, r.NetPay);
        Assert.Equal(121_750.00m, r.EmployerCost);
    }

    [Fact]
    public void Cumulative_base_moves_tax_into_higher_bracket_in_later_months()
    {
        decimal previousGv = 0m;
        decimal previousMin = 0m;
        List<PayrollResult> months = [];
        for (int month = 1; month <= 4; month++)
        {
            PayrollResult r = PayrollCalculator.Calculate(Input(100_000m, previousGv: previousGv, previousMin: previousMin));
            months.Add(r);
            previousGv = r.CumulativeGvBase;
            previousMin = r.CumulativeMinWageBase;
        }

        // 1. ve 2. ay ilk dilimde (190.000 altı), 3. ay 190.000'i aşar: 255.000 kümülatifte vergi 41.500 - 25.500 = 16.000.
        Assert.Equal(12_750.00m, months[0].IncomeTax);
        Assert.Equal(12_750.00m, months[1].IncomeTax);
        Assert.Equal(255_000.00m, months[2].CumulativeGvBase);
        Assert.Equal(16_000.00m, months[2].IncomeTax);
        Assert.Equal(17_000.00m, months[3].IncomeTax);
        Assert.Equal(72_703.03m, months[2].NetPay);
        Assert.Equal(71_703.02m, months[3].NetPay);
    }

    [Fact]
    public void Monthly_taxes_add_up_to_the_tariff_of_the_cumulative_base()
    {
        decimal previousGv = 0m;
        decimal previousMin = 0m;
        decimal total = 0m;
        for (int month = 1; month <= 6; month++)
        {
            PayrollResult r = PayrollCalculator.Calculate(Input(100_000m, previousGv: previousGv, previousMin: previousMin));
            total += r.IncomeTax;
            previousGv = r.CumulativeGvBase;
            previousMin = r.CumulativeMinWageBase;
        }

        Assert.Equal(PayrollCalculator.Tariff(P2026.Brackets, previousGv), total);
    }

    [Fact]
    public void Minimum_wage_exemption_covers_the_tax_each_month_until_the_bracket_changes()
    {
        decimal previousGv = 0m;
        decimal previousMin = 0m;
        for (int month = 1; month <= 8; month++)
        {
            PayrollResult r = PayrollCalculator.Calculate(Input(33_030m, previousGv: previousGv, previousMin: previousMin));

            Assert.Equal(r.IncomeTax, r.IncomeTaxExemption);
            Assert.Equal(28_075.50m, r.NetPay);
            previousGv = r.CumulativeGvBase;
            previousMin = r.CumulativeMinWageBase;
        }

        Assert.Equal(224_604.00m, previousGv);
        Assert.Equal(224_604.00m, previousMin);
    }

    [Fact]
    public void Exemption_never_exceeds_the_calculated_tax()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(10_000m));

        Assert.True(r.IncomeTaxExemption <= r.IncomeTax);
        Assert.Equal(0m, r.StampTax);
    }

    [Fact]
    public void Sgk_base_is_clamped_to_the_ceiling_and_the_floor()
    {
        PayrollResult high = PayrollCalculator.Calculate(Input(500_000m));
        Assert.Equal(297_270.00m, high.SgkBase);
        Assert.Equal(41_617.80m, high.SgkEmployee);
        Assert.Equal(2_972.70m, high.UnemploymentEmployee);
        Assert.Equal(370_615.96m, high.NetPay);

        PayrollResult low = PayrollCalculator.Calculate(Input(20_000m));
        Assert.Equal(33_030.00m, low.SgkBase);
        Assert.Equal(4_624.20m, low.SgkEmployee);
    }

    [Fact]
    public void Additions_raise_gross_and_deductions_come_off_the_net()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(33_030m, additions: 5_000m, deductions: 1_000m));

        Assert.Equal(38_030.00m, r.TotalGross);
        Assert.Equal(5_000.00m, r.AdditionsTotal);
        Assert.Equal(1_000.00m, r.DeductionsTotal);
        Assert.Equal(4_848.83m, r.IncomeTax);
        Assert.Equal(37.95m, r.StampTax);
        Assert.Equal(30_650.05m, r.NetPay);
    }

    [Theory]
    [InlineData(28, 28, 0, 30)]
    [InlineData(29, 29, 0, 30)]
    [InlineData(30, 30, 0, 30)]
    [InlineData(31, 31, 0, 30)]
    [InlineData(31, 30, 0, 30)]
    [InlineData(31, 20, 5, 25)]
    [InlineData(28, 20, 5, 25)]
    [InlineData(30, 12.5, 2.5, 15)]
    [InlineData(31, 0, 0, 0)]
    public void Payable_days_follow_the_30_day_rule_for_any_month_length(int daysInMonth, double worked, double paidLeave, double expected)
    {
        Assert.Equal((decimal)expected, PayrollCalculator.PayableDays((decimal)worked, (decimal)paidLeave, daysInMonth));
    }

    [Theory]
    [InlineData(28)]
    [InlineData(31)]
    public void A_full_month_pays_the_same_whatever_the_calendar_length(int daysInMonth)
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(33_030m, worked: daysInMonth, daysInMonth: daysInMonth));

        Assert.Equal(30m, r.PayableDays);
        Assert.Equal(33_030.00m, r.GrossPay);
        Assert.Equal(28_075.50m, r.NetPay);
    }

    [Fact]
    public void Partial_month_prorates_gross_floor_and_exemptions()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(33_030m, worked: 15m, daysInMonth: 30));

        Assert.Equal(15m, r.PayableDays);
        Assert.Equal(16_515.00m, r.GrossPay);
        Assert.Equal(16_515.00m, r.SgkBase);
        Assert.Equal(2_312.10m, r.SgkEmployee);
        Assert.Equal(125.35m, r.StampTaxExemption);
        Assert.Equal(14_037.75m, r.NetPay);
    }

    [Fact]
    public void Paid_leave_counts_as_payable_and_unpaid_leave_does_not()
    {
        PayrollResult r = PayrollCalculator.Calculate(Input(33_030m, worked: 20m, paidLeave: 5m, daysInMonth: 31));

        Assert.Equal(25m, r.PayableDays);
        Assert.Equal(27_525.00m, r.GrossPay);
        Assert.Equal(23_396.25m, r.NetPay);
    }

    [Fact]
    public void Rounding_goes_to_the_kurus_away_from_zero()
    {
        Assert.Equal(0.01m, PayrollCalculator.Round(0.005m));
        Assert.Equal(-0.01m, PayrollCalculator.Round(-0.005m));
        Assert.Equal(2.68m, PayrollCalculator.Round(2.675m));
        Assert.Equal(4_211.33m, PayrollCalculator.Round(4_211.325m));
    }

    [Fact]
    public void Tariff_is_zero_for_no_base_and_progressive_across_brackets()
    {
        Assert.Equal(0m, PayrollCalculator.Tariff(P2026.Brackets, 0m));
        Assert.Equal(28_500.00m, PayrollCalculator.Tariff(P2026.Brackets, 190_000m));
        Assert.Equal(41_500.00m, PayrollCalculator.Tariff(P2026.Brackets, 255_000m));
        Assert.Equal(PayrollCalculator.Tariff(P2026.Brackets, 5_300_000m) + 40_000m, PayrollCalculator.Tariff(P2026.Brackets, 5_400_000m));
    }

    [Fact]
    public void Net_target_of_minimum_wage_solves_to_the_minimum_gross()
    {
        decimal gross = PayrollCalculator.SolveMonthlyGross(28_075.50m, P2026, 0m, 0m);

        Assert.Equal(33_030.00m, gross);
    }

    [Theory]
    [InlineData(20_000, 0, 0)]
    [InlineData(28_075.50, 0, 0)]
    [InlineData(50_000, 0, 0)]
    [InlineData(100_000, 0, 0)]
    [InlineData(250_000, 0, 0)]
    [InlineData(50_000, 180_000, 28_075.50)]
    [InlineData(75_000, 600_000, 196_528.50)]
    public void Net_to_gross_round_trips_within_one_kurus(double targetNet, double previousGv, double previousMin)
    {
        decimal target = (decimal)targetNet;
        decimal gross = PayrollCalculator.SolveMonthlyGross(target, P2026, (decimal)previousGv, (decimal)previousMin);

        PayrollResult r = PayrollCalculator.Calculate(Input(gross, previousGv: (decimal)previousGv, previousMin: (decimal)previousMin));

        Assert.InRange(r.NetPay, target - 0.01m, target + 0.01m);
    }

    [Fact]
    public void Net_to_gross_picks_the_smallest_gross_reaching_the_target()
    {
        decimal target = 60_000m;
        decimal gross = PayrollCalculator.SolveMonthlyGross(target, P2026, 0m, 0m);

        PayrollResult atGross = PayrollCalculator.Calculate(Input(gross));
        PayrollResult below = PayrollCalculator.Calculate(Input(gross - 0.05m));

        Assert.True(Math.Abs(atGross.NetPay - target) <= 0.01m);
        Assert.True(below.NetPay < target);
    }

    [Fact]
    public void Net_to_gross_of_zero_or_negative_target_is_zero()
    {
        Assert.Equal(0m, PayrollCalculator.SolveMonthlyGross(0m, P2026, 0m, 0m));
        Assert.Equal(0m, PayrollCalculator.SolveMonthlyGross(-5m, P2026, 0m, 0m));
    }

    [Fact]
    public void Parameters_come_from_the_input_not_from_constants()
    {
        PayrollParameters changed = P2026 with { MinWageGross = 40_000m, SgkEmployeeRate = 0.10m, UnemploymentEmployeeRate = 0m };

        PayrollResult r = PayrollCalculator.Calculate(new PayrollInput(40_000m, 30m, 0m, 30, 0m, 0m, 0m, 0m, changed));

        Assert.Equal(4_000.00m, r.SgkEmployee);
        Assert.Equal(0m, r.UnemploymentEmployee);
        Assert.Equal(36_000.00m, r.GvBase);
    }

    [Fact]
    public void Template_for_2026_is_valid_and_matches_the_documented_values()
    {
        PayrollParameterTemplate template = Assert.IsType<PayrollParameterTemplate>(PayrollParameterTemplates.ForYear(2026));

        Assert.Equal(new DateOnly(2026, 1, 1), template.EffectiveFrom);
        Assert.Equal(33_030.00m, template.Parameters.MinWageGross);
        Assert.Equal(9m, template.Parameters.SgkCeilingMultiplier);
        Assert.Equal(5, template.Parameters.Brackets.Count);
        Assert.Null(template.Parameters.Brackets[^1].UpTo);
        Assert.Null(IncomeTaxBrackets.Validate(template.Parameters.Brackets));
        Assert.Null(PayrollParameterTemplates.ForYear(1999));
    }

    [Fact]
    public void Brackets_round_trip_through_json_and_invalid_sets_are_rejected()
    {
        string json = IncomeTaxBrackets.Serialize(P2026.Brackets);
        IReadOnlyList<IncomeTaxBracket> parsed = Assert.IsAssignableFrom<IReadOnlyList<IncomeTaxBracket>>(IncomeTaxBrackets.Parse(json));

        Assert.Equal(P2026.Brackets, parsed);
        Assert.Null(IncomeTaxBrackets.Parse("{bozuk"));
        Assert.NotNull(IncomeTaxBrackets.Validate([]));
        Assert.NotNull(IncomeTaxBrackets.Validate([new IncomeTaxBracket(100m, 0.15m)]));
        Assert.NotNull(IncomeTaxBrackets.Validate([new IncomeTaxBracket(200m, 0.15m), new IncomeTaxBracket(100m, 0.20m), new IncomeTaxBracket(null, 0.4m)]));
        Assert.NotNull(IncomeTaxBrackets.Validate([new IncomeTaxBracket(null, 1.5m)]));
    }

    [Fact]
    public void Payroll_permissions_are_in_the_payroll_group_and_only_the_payroll_specialist_template_has_them()
    {
        IModule module = new HrModule();
        string[] payroll = [HrModule.Permissions.PayrollView, HrModule.Permissions.PayrollManage, HrModule.Permissions.PayrollExport];

        Assert.All(payroll, key => Assert.Equal("Bordro", Assert.Single(module.Permissions, p => p.Key == key).ResourceName));
        foreach (RoleTemplate template in module.RoleTemplates)
        {
            if (template.Key == "hr.payroll-specialist")
            {
                Assert.All(payroll, key => Assert.Contains(key, template.Permissions));
            }
            else
            {
                Assert.All(payroll, key => Assert.DoesNotContain(key, template.Permissions));
            }
        }

        Assert.All(
            module.AuditedEntities.Where(a => a.EntityKey.StartsWith("hr.payroll-", StringComparison.Ordinal) || a.EntityKey == HrModule.Entities.SalaryCard),
            a => Assert.Equal(HrModule.Permissions.PayrollView, a.ReadPermission));
    }
}
