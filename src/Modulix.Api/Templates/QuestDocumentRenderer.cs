using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;
using QuestPDF.Drawing;
using QuestPDF.Drawing.Exceptions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modulix.Api.Templates;

/// <summary>
/// Belge şablonunun QuestPDF uygulaması (ADR-0066 dilim d4): A4 dikey, gömülü Lato; Lato'da olmayan karakter (ör. ₼) için gömülü Noto Sans. Dış kaynak indirilmez. Aynı anda en çok iki belge çizilir.
/// </summary>
internal sealed partial class QuestDocumentRenderer : IDocumentRenderer, IDisposable
{
    private const string FallbackFontFamily = "Noto Sans";

    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim gate = new(2);

    static QuestDocumentRenderer()
    {
        // QuestPDF Community lisansı (docs/adr/0019-teklif-yonetimi.md).
        QuestPDF.Settings.License = LicenseType.Community;
        RegisterFallbackFonts();
    }

    // Yedek yazı tipi süreçte bir kez kaydedilir; iki ailede de olmayan karakter (ör. emoji) yine belgeyi reddettirir.
    private static void RegisterFallbackFonts()
    {
        Assembly assembly = typeof(QuestDocumentRenderer).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".ttf", StringComparison.Ordinal)))
        {
            using Stream stream = assembly.GetManifestResourceStream(name)!;
            FontManager.RegisterFontFromStream(stream);
        }
    }

    public async Task<byte[]> RenderAsync(DocumentRenderModel model, CancellationToken cancellationToken)
    {
        // Sayfa sınırı ancak çizimden sonra bilinir; aşırı büyük içerik çizilmeden reddedilir.
        if (model.BodyHtml.Length > DocumentHtml.MaxBodyLength)
        {
            throw TooLong();
        }

        IReadOnlyList<DocumentBlock> blocks = DocumentHtml.Parse(model.BodyHtml);
        if (DocumentHtml.CountElements(blocks) > DocumentHtml.MaxElements)
        {
            throw TooLong();
        }

        if (!await gate.WaitAsync(GateTimeout, cancellationToken))
        {
            throw new DocumentRendererBusyException();
        }
        try
        {
            byte[] pdf = Render(model, blocks);
            // Sayfa sayısı ancak yerleşimden sonra bilinir; sayfa sözlükleri PDF'te sıkıştırılmadan durur.
            if (PageObject().Count(Encoding.Latin1.GetString(pdf)) > IDocumentRenderer.MaxPages)
            {
                throw TooLong();
            }

            return pdf;
        }
        catch (Exception ex) when (ex is DocumentLayoutException or DocumentDrawingException)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentRenderFailed);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();

    private static TemplateValidationException TooLong() => new(TemplateMessages.DocumentTooManyPages(IDocumentRenderer.MaxPages));

    private static byte[] Render(DocumentRenderModel model, IReadOnlyList<DocumentBlock> blocks)
    {
        Image? logo = LoadLogo(model.Logo);
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(model.MarginMm, Unit.Millimetre);
            page.DefaultTextStyle(style => style.FontFamily("Lato", FallbackFontFamily).FontSize(10).FontColor("#111111"));
            if (model.Watermark is { } watermark)
            {
                page.Background().AlignCenter().AlignMiddle().Text(watermark).FontSize(96).Bold().FontColor("#E6E6E6");
            }

            if (logo is not null || model.HeaderText.Length > 0)
            {
                page.Header().PaddingBottom(12).Row(row =>
                {
                    if (logo is not null)
                    {
                        row.ConstantItem(120).Height(40).Image(logo).FitArea();
                    }

                    row.RelativeItem().AlignRight().Text(model.HeaderText).FontSize(8).FontColor("#555555");
                });
            }

            page.Content().Column(column => Blocks(column, blocks));
            if (model.FooterText.Length > 0 || model.PageNumberFormat is not null)
            {
                page.Footer().PaddingTop(8).Row(row =>
                {
                    row.RelativeItem().Text(model.FooterText).FontSize(8).FontColor("#555555");
                    if (model.PageNumberFormat is { } format)
                    {
                        row.ConstantItem(90).AlignRight().Text(text => PageNumber(text, format));
                    }
                });
            }
        }))
        .WithMetadata(new DocumentMetadata { Title = model.Title, Creator = "ModüliX", Producer = "ModüliX" })
        .GeneratePdf();
    }

    // Bozuk logo belgeyi engellemez; belge logosuz çizilir.
    private static Image? LoadLogo(byte[]? data)
    {
        if (data is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            return Image.FromBinaryData(data);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void PageNumber(TextDescriptor text, string format)
    {
        text.DefaultTextStyle(style => style.FontSize(8).FontColor("#555555"));
        foreach (string part in PagePlaceholder().Split(format))
        {
            switch (part)
            {
                case "{0}":
                    text.CurrentPageNumber();
                    break;
                case "{1}":
                    text.TotalPages();
                    break;
                default:
                    text.Span(part);
                    break;
            }
        }
    }

    private static void Blocks(ColumnDescriptor column, IReadOnlyList<DocumentBlock> blocks)
    {
        foreach (DocumentBlock block in blocks)
        {
            switch (block)
            {
                case DocumentRule:
                    column.Item().PaddingVertical(4).LineHorizontal(0.5f).LineColor("#999999");
                    break;
                case DocumentTable table:
                    column.Item().PaddingBottom(6).Table(t => Table(t, table));
                    break;
                case DocumentParagraph { Marker: { } marker } paragraph:
                    column.Item().PaddingBottom(2).Row(row =>
                    {
                        // Derin listede dar hücre taşmasın diye girinti sınırlıdır.
                        row.ConstantItem(Math.Min(paragraph.ListDepth, 4) * 6).Text(string.Empty);
                        row.ConstantItem(16).Text(marker);
                        row.RelativeItem().Text(text => Runs(text, paragraph));
                    });
                    break;
                case DocumentParagraph paragraph:
                    column.Item().PaddingBottom(paragraph.Heading > 0 ? 6 : 4).Text(text => Runs(text, paragraph));
                    break;
            }
        }
    }

    private static void Table(TableDescriptor table, DocumentTable model)
    {
        table.ColumnsDefinition(columns =>
        {
            for (int i = 0; i < model.ColumnCount; i++)
            {
                columns.RelativeColumn();
            }
        });

        foreach (DocumentCell cell in model.Cells)
        {
            IContainer container = table.Cell()
                .Row((uint)cell.Row).Column((uint)cell.Column)
                .RowSpan((uint)cell.RowSpan).ColumnSpan((uint)cell.ColumnSpan)
                .Border(0.5f).BorderColor("#999999");
            if (cell.Header)
            {
                container = container.Background("#F0F0F0").DefaultTextStyle(style => style.Bold());
            }

            container.Padding(3).Column(column => Blocks(column, cell.Blocks));
        }
    }

    private static void Runs(TextDescriptor text, DocumentParagraph paragraph)
    {
        switch (paragraph.Align)
        {
            case DocumentAlign.Center:
                text.AlignCenter();
                break;
            case DocumentAlign.Right:
                text.AlignRight();
                break;
            case DocumentAlign.Justify:
                text.Justify();
                break;
        }

        float? size = paragraph.Heading switch { 1 => 18, 2 => 14, 3 => 12, _ => null };
        foreach (DocumentRun run in paragraph.Runs)
        {
            TextSpanDescriptor span = text.Span(run.Text);
            if (size is { } fontSize)
            {
                span.FontSize(fontSize).Bold();
            }

            if (run.Bold)
            {
                span.Bold();
            }

            if (run.Italic)
            {
                span.Italic();
            }

            if (run.Underline)
            {
                span.Underline();
            }
        }
    }

    [GeneratedRegex(@"/Type\s*/Page(?![A-Za-z])")]
    private static partial Regex PageObject();

    [GeneratedRegex(@"(\{[01]\})")]
    private static partial Regex PagePlaceholder();
}
