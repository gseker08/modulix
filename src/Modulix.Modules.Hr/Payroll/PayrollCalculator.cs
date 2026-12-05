namespace Modulix.Modules.Hr.Payroll;

/// <summary>
/// Brütten nete bordro hesabı (ADR-0063). Saf fonksiyondur: veritabanına, saate ya da koda yazılı mevzuat sabitine bakmaz; bütün parametreler
/// girdiden gelir. Her kalem kuruşa yuvarlanır (sıfırdan uzağa). Ay 30 gün sayılır; ay tam çalışılmışsa 30 gün ödenir.
/// </summary>
public static class PayrollCalculator
{
    /// <summary>Bordroda bir ay her zaman bu kadar günlük ücret üzerinden hesaplanır.</summary>
    public const decimal PayDaysPerMonth = 30m;

    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Ödenecek gün: çalışılan + ücretli izin ayın takvim gününe eşitse (ay tam) 30; değilse en çok 30. Takvim günü 28, 29, 30 ya da 31 olabilir.
    /// </summary>
    public static decimal PayableDays(decimal workedDays, decimal paidLeaveDays, int daysInMonth)
    {
        decimal total = Math.Max(0m, workedDays) + Math.Max(0m, paidLeaveDays);
        return total >= daysInMonth ? PayDaysPerMonth : Math.Min(PayDaysPerMonth, total);
    }

    /// <summary>Kümülatif matrah üzerinden dilimli gelir vergisi (kuruşa yuvarlı).</summary>
    public static decimal Tariff(IReadOnlyList<IncomeTaxBracket> brackets, decimal cumulativeBase)
    {
        if (cumulativeBase <= 0m)
        {
            return 0m;
        }

        decimal tax = 0m;
        decimal lower = 0m;
        foreach (IncomeTaxBracket bracket in brackets)
        {
            decimal upper = bracket.UpTo ?? decimal.MaxValue;
            decimal portion = Math.Min(cumulativeBase, upper) - lower;
            if (portion > 0m)
            {
                tax += portion * bracket.Rate;
            }

            if (cumulativeBase <= upper)
            {
                break;
            }

            lower = upper;
        }

        return Round(tax);
    }

    public static PayrollResult Calculate(PayrollInput input)
    {
        PayrollParameters p = input.Parameters;

        // 1. Gün ve brüt ücret.
        decimal days = PayableDays(input.WorkedDays, input.PaidLeaveDays, input.DaysInMonth);
        decimal grossPay = Round(input.MonthlyGross * days / PayDaysPerMonth);
        decimal additions = Round(input.AdditionsGross);
        decimal totalGross = grossPay + additions;

        // 2. SGK matrahı: asgari ve tavan günlük orantıyla, toplam brüt bu aralığa çekilir.
        decimal floor = Round(p.MinWageGross * days / PayDaysPerMonth);
        decimal ceiling = Round(p.MinWageGross * p.SgkCeilingMultiplier * days / PayDaysPerMonth);
        decimal sgkBase = Math.Min(Math.Max(totalGross, floor), ceiling);
        decimal sgkEmployee = Round(sgkBase * p.SgkEmployeeRate);
        decimal unemploymentEmployee = Round(sgkBase * p.UnemploymentEmployeeRate);

        // 3. Gelir vergisi: kümülatif matrahtan, önceki kümülatifin vergisi çıkarılır.
        decimal gvBase = totalGross - sgkEmployee - unemploymentEmployee;
        decimal cumulative = input.PreviousCumulativeGvBase + gvBase;
        decimal incomeTax = Math.Max(0m, Tariff(p.Brackets, cumulative) - Tariff(p.Brackets, input.PreviousCumulativeGvBase));

        // 4. Asgari ücret istisnaları (gelir vergisi ve damga).
        decimal minGross = Round(p.MinWageGross * days / PayDaysPerMonth);
        decimal minWageGvBase = minGross - Round(minGross * p.SgkEmployeeRate) - Round(minGross * p.UnemploymentEmployeeRate);
        decimal cumulativeMin = input.PreviousCumulativeMinWageBase + minWageGvBase;
        decimal exemptionRaw = Tariff(p.Brackets, cumulativeMin) - Tariff(p.Brackets, input.PreviousCumulativeMinWageBase);
        decimal incomeTaxExemption = Math.Min(incomeTax, Math.Max(0m, exemptionRaw));

        decimal stampGross = Round(totalGross * p.StampTaxRate);
        decimal stampExemption = Math.Min(stampGross, Round(minGross * p.StampTaxRate));
        decimal stampTax = stampGross - stampExemption;

        // 5. Net.
        decimal deductions = Round(input.Deductions);
        decimal net = totalGross - sgkEmployee - unemploymentEmployee - (incomeTax - incomeTaxExemption) - stampTax - deductions;

        // 6. İşveren maliyeti.
        decimal sgkEmployer = Round(sgkBase * (p.SgkEmployerRate - p.EmployerDiscountRate));
        decimal unemploymentEmployer = Round(sgkBase * p.UnemploymentEmployerRate);
        decimal employerCost = totalGross + sgkEmployer + unemploymentEmployer;

        return new PayrollResult(
            days, grossPay, additions, totalGross, sgkBase, sgkEmployee, unemploymentEmployee, gvBase, cumulative, minWageGvBase, cumulativeMin,
            incomeTax, incomeTaxExemption, stampTax, stampExemption, deductions, net, sgkEmployer, unemploymentEmployer, employerCost);
    }

    /// <summary>
    /// Net ücret kartı: tam bir ayda (30 gün, ek ödeme ve kesinti yok) hedef net tutara ulaşan aylık brütü kuruş hassasiyetiyle ikili aramayla bulur.
    /// Net, vergi diliminde olduğu aya (önceki kümülatifler) bağlıdır; bu yüzden kümülatifler girdidir. Hedef 0 ya da eksiksa 0 döner.
    /// Kuruş adımında tam eşleşme yoksa hedefe en yakın brüt seçilir.
    /// </summary>
    public static decimal SolveMonthlyGross(
        decimal targetNet, PayrollParameters parameters, decimal previousCumulativeGvBase, decimal previousCumulativeMinWageBase)
    {
        if (targetNet <= 0m)
        {
            return 0m;
        }

        long targetCents = (long)Round(targetNet * 100m);

        long NetCents(long grossCents)
        {
            PayrollInput input = new(grossCents / 100m, PayDaysPerMonth, 0m, 30, 0m, 0m, previousCumulativeGvBase, previousCumulativeMinWageBase, parameters);
            return (long)Round(Calculate(input).NetPay * 100m);
        }

        long low = 0;
        long high = targetCents * 3;
        while (NetCents(high) < targetCents)
        {
            high *= 2;
        }

        // En küçük brüt: net >= hedef.
        while (low < high)
        {
            long mid = low + ((high - low) / 2);
            if (NetCents(mid) >= targetCents)
            {
                high = mid;
            }
            else
            {
                low = mid + 1;
            }
        }

        if (low > 0 && Math.Abs(NetCents(low - 1) - targetCents) < Math.Abs(NetCents(low) - targetCents))
        {
            low--;
        }

        return low / 100m;
    }
}
