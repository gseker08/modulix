using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modulix.Modules.Hr.Endpoints;

/// <summary>Pusuladaki ek ödeme ya da kesinti kalemi.</summary>
public sealed record PayslipPdfItem(string Description, decimal Amount);

/// <summary>
/// Bir bordro satırının pusulası: yalnızca kilitte dondurulmuş değerler. T.C. kimlik no bilinçli olarak yoktur (KVKK). Şirket adı Core ortak şirket
/// kaydından okunamıyorsa boştur ve pusuladan çıkar.
/// </summary>
public sealed record PayslipPdfModel(
    string? CompanyName,
    int Year,
    int Month,
    bool Cancelled,
    string EmployeeName,
    string? EmployeeNumber,
    string? JobTitle,
    string? Department,
    decimal PayableDays,
    decimal WorkedDays,
    decimal PaidLeaveDays,
    decimal UnpaidLeaveDays,
    decimal OvertimeHours,
    decimal MonthlyGross,
    decimal GrossPay,
    IReadOnlyList<PayslipPdfItem> Additions,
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
    IReadOnlyList<PayslipPdfItem> Deductions,
    decimal DeductionsTotal,
    decimal NetPay,
    decimal EmployerCost,
    string GeneratedAt);

/// <summary>
/// Bordro pusulası (ADR-0063 dilim 2): her pusula ayrı sayfa(lar)dadır. İşveren maliyeti yalnızca <c>showEmployerCost</c> açıkken basılır (bordro
/// yetkilisinin PDF'i; çalışanın kendi pusulasında yoktur). İptal edilmiş dönemin pusulasında başlıkta "İPTAL" yazar. Pusula resmi bordro yerine geçmez.
/// </summary>
public static class PayslipPdf
{
    public const string Disclaimer = "Bu pusula Modulix bordro hesabıdır; resmi bordro yerine geçmez.";

    private const string Accent = "#1F4E79";
    private const string Muted = "#5F6B7A";
    private const string Line = "#C9D1DA";
    private const string Danger = "#B42318";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly string[] MonthNames =
        ["Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran", "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık"];

    static PayslipPdf()
    {
        // QuestPDF Community lisansı (docs/adr/0019-teklif-yonetimi.md).
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static byte[] Render(PayslipPdfModel model, bool showEmployerCost) => Render([model], showEmployerCost);

    public static byte[] Render(IReadOnlyList<PayslipPdfModel> models, bool showEmployerCost) => Document.Create(container =>
    {
        foreach (PayslipPdfModel model in models)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(style => style.FontSize(9.5f).FontColor("#1B2430").LineHeight(1.3f));
                page.Header().Column(column =>
                {
                    column.Item().Row(row =>
                    {
                        row.RelativeItem().Text("ÜCRET PUSULASI").FontSize(16).Bold().FontColor(Accent);
                        if (model.Cancelled)
                        {
                            row.AutoItem().Text("İPTAL").FontSize(16).Bold().FontColor(Danger);
                        }
                    });
                    column.Item().Text($"{(string.IsNullOrWhiteSpace(model.CompanyName) ? string.Empty : model.CompanyName + " · ")}{PeriodName(model)}")
                        .FontColor(Muted);
                    column.Item().PaddingTop(6).LineHorizontal(0.5f).LineColor(Line);
                });
                page.Content().PaddingTop(10).Column(column =>
                {
                    column.Spacing(8);
                    Section(column, "Çalışan",
                    [
                        ("Ad soyad", model.EmployeeName), ("Sicil numarası", model.EmployeeNumber), ("Unvan", model.JobTitle), ("Departman", model.Department),
                    ]);
                    Section(column, "Gün ve saat",
                    [
                        ("Ödenecek gün", Days(model.PayableDays)), ("Çalışılan gün", Days(model.WorkedDays)), ("Ücretli izin günü", Days(model.PaidLeaveDays)),
                        ("Ücretsiz izin günü", Days(model.UnpaidLeaveDays)), ("Fazla mesai (saat)", Days(model.OvertimeHours)),
                    ]);

                    List<(string, string?)> earnings = [("Aylık brüt ücret", Money(model.MonthlyGross)), ("Brüt ücret", Money(model.GrossPay))];
                    earnings.AddRange(model.Additions.Select(a => ($"Ek ödeme: {a.Description}", (string?)Money(a.Amount))));
                    earnings.Add(("Toplam brüt", Money(model.TotalGross)));
                    Section(column, "Kazançlar", earnings);

                    List<(string, string?)> deductions =
                    [
                        ("SGK matrahı", Money(model.SgkBase)), ("SGK işçi payı", Money(model.SgkEmployee)), ("İşsizlik sigortası işçi payı", Money(model.UnemploymentEmployee)),
                        ("Gelir vergisi matrahı", Money(model.GvBase)), ("Kümülatif gelir vergisi matrahı", Money(model.CumulativeGvBase)),
                        ("Hesaplanan gelir vergisi", Money(model.IncomeTax)), ("Asgari ücret gelir vergisi istisnası", Money(model.IncomeTaxExemption)),
                        ("Ödenecek gelir vergisi", Money(model.IncomeTax - model.IncomeTaxExemption)),
                        ("Damga vergisi", Money(model.StampTax)), ("Damga vergisi istisnası", Money(model.StampTaxExemption)),
                    ];
                    deductions.AddRange(model.Deductions.Select(d => ($"Kesinti: {d.Description}", (string?)Money(d.Amount))));
                    deductions.Add(("Kesintiler toplamı", Money(model.DeductionsTotal)));
                    Section(column, "Yasal kesintiler ve diğer kesintiler", deductions);

                    column.Item().Background("#EEF4FA").Padding(8).Row(row =>
                    {
                        row.RelativeItem().Text("NET ÖDENECEK").Bold().FontColor(Accent);
                        row.AutoItem().Text(Money(model.NetPay)).Bold().FontSize(12).FontColor(Accent);
                    });

                    if (showEmployerCost)
                    {
                        Section(column, "İşveren", [("İşveren maliyeti", Money(model.EmployerCost))]);
                    }

                    column.Item().PaddingTop(6).Text(Disclaimer).FontSize(8.5f).FontColor(Muted);
                });
                page.Footer().Row(row =>
                {
                    row.RelativeItem().Text($"Düzenlenme {model.GeneratedAt}").FontSize(8).FontColor(Muted);
                    row.AutoItem().Text(text =>
                    {
                        text.DefaultTextStyle(style => style.FontSize(8).FontColor(Muted));
                        text.Span("Sayfa ");
                        text.CurrentPageNumber();
                        text.Span(" / ");
                        text.TotalPages();
                    });
                });
            });
        }
    }).GeneratePdf();

    private static string PeriodName(PayslipPdfModel model) =>
        $"{(model.Month is >= 1 and <= 12 ? MonthNames[model.Month - 1] : model.Month.ToString(CultureInfo.InvariantCulture))} {model.Year}";

    private static string Money(decimal value) => value.ToString("N2", Turkish) + " ₺";

    private static string Days(decimal value) => value.ToString("0.##", Turkish);

    private static void Section(ColumnDescriptor column, string title, IReadOnlyList<(string Label, string? Value)> rows)
    {
        column.Item().Text(title).Bold().FontColor(Accent);
        column.Item().Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(3);
                columns.RelativeColumn(2);
            });
            foreach (var (label, value) in rows)
            {
                table.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(2).Text(label).FontColor(Muted);
                table.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(2).AlignRight().Text(string.IsNullOrWhiteSpace(value) ? "—" : value);
            }
        });
    }
}
