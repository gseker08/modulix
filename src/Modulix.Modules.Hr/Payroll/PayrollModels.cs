using System.Text.Json;
using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Hr.Records;
using System.Text.Json.Serialization;

namespace Modulix.Modules.Hr.Payroll;

/// <summary>Gelir vergisi diliminin üst sınırı (kümülatif matrah) ve oranı (kesir); son dilimde <paramref name="UpTo"/> boştur (sınırsız).</summary>
public sealed record IncomeTaxBracket(
    [property: JsonPropertyName("upTo")] decimal? UpTo,
    [property: JsonPropertyName("rate")] decimal Rate);

/// <summary>Hesabın mevzuat girdisi (<c>PayrollParameterSet</c> kaydından); hiçbir değer koda yazılmaz. Oranlar kesirdir (%14 = 0,14).</summary>
public sealed record PayrollParameters(
    decimal MinWageGross,
    decimal SgkEmployeeRate,
    decimal UnemploymentEmployeeRate,
    decimal SgkEmployerRate,
    decimal EmployerDiscountRate,
    decimal UnemploymentEmployerRate,
    decimal SgkCeilingMultiplier,
    decimal StampTaxRate,
    IReadOnlyList<IncomeTaxBracket> Brackets);

/// <summary>
/// Bir satırın hesap girdisi. <paramref name="MonthlyGross"/> brüt ücret kartında karttaki tutar, net kartta
/// <see cref="PayrollCalculator.SolveMonthlyGross"/> sonucudur. Kümülatif değerler aynı yıl, şirket ve çalışanın önceki kilitli dönemlerindendir.
/// </summary>
public sealed record PayrollInput(
    decimal MonthlyGross,
    decimal WorkedDays,
    decimal PaidLeaveDays,
    int DaysInMonth,
    decimal AdditionsGross,
    decimal Deductions,
    decimal PreviousCumulativeGvBase,
    decimal PreviousCumulativeMinWageBase,
    PayrollParameters Parameters);

/// <summary>Hesap sonucu; bütün tutarlar kuruşa yuvarlıdır.</summary>
public sealed record PayrollResult(
    decimal PayableDays,
    decimal GrossPay,
    decimal AdditionsTotal,
    decimal TotalGross,
    decimal SgkBase,
    decimal SgkEmployee,
    decimal UnemploymentEmployee,
    decimal GvBase,
    decimal CumulativeGvBase,
    decimal MinWageGvBase,
    decimal CumulativeMinWageBase,
    decimal IncomeTax,
    decimal IncomeTaxExemption,
    decimal StampTax,
    decimal StampTaxExemption,
    decimal DeductionsTotal,
    decimal NetPay,
    decimal SgkEmployer,
    decimal UnemploymentEmployer,
    decimal EmployerCost)
{
    /// <summary>İstisna düşüldükten sonra ödenecek gelir vergisi.</summary>
    public decimal IncomeTaxPayable => IncomeTax - IncomeTaxExemption;
}

/// <summary>Gelir vergisi dilimlerinin saklama biçimi (JSON) ve doğrulaması.</summary>
public static class IncomeTaxBrackets
{
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize(IReadOnlyList<IncomeTaxBracket> brackets) => JsonSerializer.Serialize(brackets, Options);

    /// <summary>JSON'u okur; bozuk ya da boşsa null döner.</summary>
    public static IReadOnlyList<IncomeTaxBracket>? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<IncomeTaxBracket>>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Dilimler artan sınırlı olmalı, son dilim sınırsız olmalı, oranlar 0–1 arasında olmalı. Sorun yoksa null, varsa anahtarlı ileti döner.
    /// </summary>
    public static ServerMessage? Validate(IReadOnlyList<IncomeTaxBracket>? brackets)
    {
        if (brackets is null || brackets.Count == 0)
        {
            return PayrollMessages.BracketsEmpty;
        }

        decimal previous = 0m;
        for (int i = 0; i < brackets.Count; i++)
        {
            IncomeTaxBracket bracket = brackets[i];
            if (bracket.Rate < 0m || bracket.Rate > 1m)
            {
                return PayrollMessages.BracketRate;
            }

            bool last = i == brackets.Count - 1;
            if (last)
            {
                if (bracket.UpTo is not null)
                {
                    return PayrollMessages.BracketLastUnbounded;
                }
            }
            else
            {
                if (bracket.UpTo is null || bracket.UpTo <= previous)
                {
                    return PayrollMessages.BracketAscending;
                }

                previous = bracket.UpTo.Value;
            }
        }

        return null;
    }
}
