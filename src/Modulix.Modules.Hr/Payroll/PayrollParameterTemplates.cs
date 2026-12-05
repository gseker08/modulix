namespace Modulix.Modules.Hr.Payroll;

/// <summary>Bir yılın mevzuat şablonu: kullanıcı "değerleri yükle" ile kayıt açar ve düzenler.</summary>
public sealed record PayrollParameterTemplate(int Year, DateOnly EffectiveFrom, PayrollParameters Parameters, string Source);

/// <summary>
/// Mevzuat veri şablonları (TDHP şablonu gibi). Hesap bu değerleri bilmez; şablon yalnızca tenant'ın <c>PayrollParameterSet</c> kaydını doldurmak
/// içindir ve yıl içinde mevzuat değişirse yeni kayıtla güncellenir. Şablon değerleri resmî kaynaklarla doğrulanmadan resmî bordro yerine geçmez.
/// </summary>
public static class PayrollParameterTemplates
{
    private static readonly PayrollParameterTemplate Template2026 = new(
        2026,
        new DateOnly(2026, 1, 1),
        new PayrollParameters(
            MinWageGross: 33_030.00m,
            SgkEmployeeRate: 0.14m,
            UnemploymentEmployeeRate: 0.01m,
            SgkEmployerRate: 0.2175m,
            EmployerDiscountRate: 0.02m,
            UnemploymentEmployerRate: 0.02m,
            SgkCeilingMultiplier: 9m,
            StampTaxRate: 0.00759m,
            Brackets:
            [
                new IncomeTaxBracket(190_000m, 0.15m),
                new IncomeTaxBracket(400_000m, 0.20m),
                new IncomeTaxBracket(1_500_000m, 0.27m),
                new IncomeTaxBracket(5_300_000m, 0.35m),
                new IncomeTaxBracket(null, 0.40m),
            ]),
        "2026 asgari ücret ve vergi dilimleri (GV Genel Tebliği 332); kullanıcı doğrulamalıdır.");

    public static IReadOnlyList<PayrollParameterTemplate> All { get; } = [Template2026];

    public static PayrollParameterTemplate? ForYear(int year) => All.FirstOrDefault(t => t.Year == year);
}
