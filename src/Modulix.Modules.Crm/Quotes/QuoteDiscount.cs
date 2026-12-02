namespace Modulix.Modules.Crm.Quotes;

/// <summary>
/// Teklifin kalıcı indirim yüzdesi (ADR-0061 dilim 2): toplam indirimin liste toplamına oranı, 2 haneye yuvarlanmış ve 0-100 aralığına
/// sıkıştırılmış. Veritabanındaki hesaplanan sütun (<see cref="PercentSql"/>) ile bellekteki hesap (<see cref="Percent"/>) aynı formüldür;
/// birim test ikisinin uç değerlerde aynı sonucu verdiğini denetler. İç onay kuralı (<see cref="QuoteApprovalRules.DiscountPercent"/>)
/// yuvarlamasız oranla karşılaştırmaya devam eder.
/// </summary>
public static class QuoteDiscount
{
    /// <summary>SQL Server'da kalıcı hesaplanan sütun ifadesi; ROUND yarımı sıfırdan uzağa yuvarlar.</summary>
    public const string PercentSql =
        "CAST(CASE WHEN [ListTotal] <= 0 OR [DiscountTotal] <= 0 THEN 0 WHEN [DiscountTotal] >= [ListTotal] THEN 100 "
        + "ELSE ROUND([DiscountTotal] * 100 / [ListTotal], 2) END AS decimal(5, 2))";

    public static decimal Percent(decimal listTotal, decimal discountTotal) =>
        listTotal <= 0 || discountTotal <= 0 ? 0m
        : discountTotal >= listTotal ? 100m
        : Math.Round(discountTotal * 100m / listTotal, 2, MidpointRounding.AwayFromZero);
}
