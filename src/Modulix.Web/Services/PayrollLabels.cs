using System.Globalization;
using Modulix.Shared.Hr;
using Modulix.Shared.Records;

namespace Modulix.Web.Services;

/// <summary>Bordro hesap sonucu (sunucudaki <c>PayrollResult</c>; ADR-0063). Tutarlar kuruşa yuvarlıdır.</summary>
public sealed record PayrollResultDto(
    decimal PayableDays,
    decimal GrossPay,
    decimal AdditionsTotal,
    decimal TotalGross,
    decimal SgkBase,
    decimal SgkEmployee,
    decimal UnemploymentEmployee,
    decimal GvBase,
    decimal CumulativeGvBase,
    decimal IncomeTax,
    decimal IncomeTaxExemption,
    decimal StampTax,
    decimal StampTaxExemption,
    decimal DeductionsTotal,
    decimal NetPay,
    decimal SgkEmployer,
    decimal UnemploymentEmployer,
    decimal EmployerCost);

public sealed record PayrollCalcLineDto(Guid LineId, Guid EmployeeId, string EmployeeName, bool CardMissing, decimal MonthlyGross, PayrollResultDto? Result, List<string> Warnings);

public sealed record PayrollCalcTotalsDto(decimal TotalGross, decimal IncomeTaxPayable, decimal StampTax, decimal NetPay, decimal EmployerCost);

/// <summary>Dönem hesap görünümü (<c>GET /api/hr/payroll/periods/{id}/calculation</c>).</summary>
public sealed record PayrollCalcDto(Guid PeriodId, int Year, int Month, string Status, bool Frozen, List<PayrollCalcLineDto> Lines, PayrollCalcTotalsDto Totals, List<string> Warnings);

/// <summary>"Çalışanları getir" ve "İzinden öner" yanıtları (yalnızca sayılar).</summary>
public sealed record PayrollFetchDto(int Added, int Existing, int SkippedOwn);

public sealed record PayrollSuggestDto(int Updated);

/// <summary>Bordro ekranlarının ortak etiket ve biçim yardımcıları (ADR-0063).</summary>
public static class PayrollLabels
{
    public const string PeriodUrl = "/api/records/hr.payroll-period";
    public const string LineUrl = "/api/records/hr.payroll-line";
    public const string ItemUrl = "/api/records/hr.payroll-line-item";
    public const string CardUrl = "/api/records/hr.salary-card";
    public const string SetUrl = "/api/records/hr.payroll-parameter-set";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public static string Period(int year, int month) => $"{year} / {month:00}";

    public static string Money(decimal? amount) => HrLabels.Money(amount, "TRY");

    /// <summary>Oran kesirden yüzdeye (0,14 -> "14").</summary>
    public static string Percent(decimal fraction) => (fraction * 100m).ToString("#,##0.####", Turkish) + " %";

    public static decimal ToPercent(decimal fraction) => Math.Round(fraction * 100m, 4);

    /// <summary>Yüzdeden kesire (14 -> 0,14); sunucuya kesir gider.</summary>
    public static decimal ToFraction(decimal? percent) => Math.Round((percent ?? 0m) / 100m, 6);

    public static string PeriodStatus(string? status) => status switch
    {
        "locked" => Texts.Get("hr.payroll.status.locked"),
        "cancelled" => Texts.Get("hr.payroll.status.cancelled"),
        _ => Texts.Get("hr.payroll.status.draft"),
    };

    public static string PeriodStatusBadge(string? status) => status switch
    {
        "locked" => "status-customer",
        "cancelled" => "stage-lost",
        _ => "stage-negotiation",
    };

    public static string CardStatus(string? status) => status == "cancelled" ? Texts.Get("hr.payroll.status.cancelled") : Texts.Get("hr.payroll.card.active");

    public static string CardKind(string? kind) => kind == "net" ? Texts.Get("hr.payroll.kind.net") : Texts.Get("hr.payroll.kind.gross");

    public static decimal Decimal(RecordResponse record, string field) => record.Values[field]?.GetValue<decimal>() ?? 0m;

    /// <summary>Çalışan seçim listesi (ad, kimlik), ayrılanlar dahil; rehber ucundan gelir (ADR-0082), bordro kullanıcısının kart kapsamına bağlı değildir.</summary>
    public static async Task<List<(Guid Id, string Name)>> LoadEmployeesAsync(ApiClient api)
    {
        var result = await api.GetAsync<HrDirectoryPageDto>($"{HrLabels.DirectoryUrl}?page=1&pageSize=200&includeFormer=true");
        return result.Value is { } page
            ? [.. page.Items.Select(e => (e.Id, e.FullName))]
            : [];
    }
}
