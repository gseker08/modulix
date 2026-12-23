using System.Globalization;
using System.Net;
using System.Text;

namespace Modulix.Core.Templates.Documents;

public enum DocumentAlign
{
    Left,
    Center,
    Right,
    Justify,
}

public sealed record DocumentRun(string Text, bool Bold, bool Italic, bool Underline);

public abstract record DocumentBlock;

/// <param name="Heading">0 gövde metni, 1-3 başlık düzeyi.</param>
/// <param name="Marker">Liste işareti ("•" ya da "1."); liste öğesi değilse null.</param>
public sealed record DocumentParagraph(
    IReadOnlyList<DocumentRun> Runs, DocumentAlign Align, int Heading, string? Marker, int ListDepth) : DocumentBlock;

public sealed record DocumentRule : DocumentBlock;

/// <summary>Hücrenin satır ve sütunu 1'den başlar; birleştirmeler tablo sınırlarına kırpılmıştır.</summary>
public sealed record DocumentCell(int Row, int Column, int RowSpan, int ColumnSpan, bool Header, IReadOnlyList<DocumentBlock> Blocks);

public sealed record DocumentTable(int ColumnCount, IReadOnlyList<DocumentCell> Cells) : DocumentBlock;

/// <summary>
/// Belge gövdesi için hoşgörülü HTML ayrıştırıcı (ADR-0066 dilim d4). <see cref="HtmlSanitizer"/> çıktısı iyi biçimli olmak zorunda değildir:
/// eşleşmeyen kapanış yok sayılır, açık kalan etiket kendiliğinden kapanır. Tanınmayan etiketler şeffaftır (yalnızca metni kalır); görsel ve
/// betik çizilmez. Yalnızca tablo sınırları ve iç içelik derinliği reddedilir.
/// </summary>
public static class DocumentHtml
{
    public const int MaxRows = 500;
    public const int MaxColumns = 12;
    public const int MaxDepth = 8;

    // Çizim öncesi ucuz ön sınırlar; 20 sayfaya sığabilecek bir belgeyi reddetmeyecek kadar geniştir.
    public const int MaxBodyLength = 200_000;
    public const int MaxElements = 25_000;

    /// <summary>Blok, tablo hücresi ve satır sonu sayısı.</summary>
    public static int CountElements(IReadOnlyList<DocumentBlock> blocks) => blocks.Sum(block => block switch
    {
        DocumentTable table => 1 + table.Cells.Sum(c => 1 + CountElements(c.Blocks)),
        DocumentParagraph paragraph => 1 + paragraph.Runs.Count(r => r.Text == "\n"),
        _ => 1,
    });

    public static IReadOnlyList<DocumentBlock> Parse(string? html)
    {
        // Betik ve on* öznitelikleri gibi her şey temizleyicide atılır; ayrıştırıcı yalnızca temiz çıktıyı okur.
        string clean = DocumentTemplateRules.Clean(html);
        Parser parser = new();
        int i = 0;
        while (i < clean.Length)
        {
            int open = clean.IndexOf('<', i);
            if (open < 0)
            {
                parser.Text(clean[i..]);
                break;
            }

            parser.Text(clean[i..open]);
            // Temiz çıktıda öznitelik değerleri kodludur: ilk ">" etiketi bitirir.
            int close = clean.IndexOf('>', open);
            if (close < 0)
            {
                break;
            }

            parser.Tag(clean[(open + 1)..close]);
            i = close + 1;
        }

        return parser.Finish();
    }

    private static TemplateValidationException TooComplex() =>
        new(TemplateMessages.DocumentTooComplex(MaxRows, MaxColumns, MaxDepth));

    private sealed class ListState(bool ordered)
    {
        public bool Ordered { get; } = ordered;

        public int Count { get; set; }
    }

    private class Container
    {
        public List<DocumentBlock> Blocks { get; set; } = [];

        public Stack<ListState> Lists { get; set; } = new();

        // Açık p/div etiketleri ve geçerli hizaları (kendi hizası yoksa dıştakinden devralınır).
        public Stack<(bool Paragraph, DocumentAlign? Align)> Aligns { get; set; } = new();
    }

    private sealed class TableState : Container
    {
        // Sütun başına, dikey birleştirmenin kapladığı son satır.
        public int[] BusyUntil { get; } = new int[MaxColumns + 1];

        public List<DocumentCell> Cells { get; } = [];

        public int Row { get; set; }

        public int NextColumn { get; set; } = 1;

        public bool RowOpen { get; set; }

        public (int Column, int RowSpan, int ColumnSpan, bool Header, DocumentAlign Align)? Cell { get; set; }
    }

    private sealed class Parser
    {
        private readonly Container root = new();
        private readonly Stack<TableState> tables = new();
        private readonly List<DocumentRun> runs = [];
        private int heading;
        private string? marker;
        private bool pendingSpace;
        private int bold;
        private int italic;
        private int underline;
        private int depth;

        private Container Current => tables.Count > 0 ? tables.Peek() : root;

        public void Text(string raw)
        {
            if (raw.Length == 0)
            {
                return;
            }

            // Boşluklar HTML'deki gibi tek boşluğa iner; bölünmez boşluk (&nbsp;) korunur.
            StringBuilder text = new(raw.Length);
            foreach (char c in WebUtility.HtmlDecode(raw))
            {
                if (c is ' ' or '\t' or '\r' or '\n' or '\f')
                {
                    pendingSpace = true;
                    continue;
                }

                if (char.IsControl(c))
                {
                    continue;
                }

                if (pendingSpace && (text.Length > 0 || (runs.Count > 0 && runs[^1].Text != "\n")))
                {
                    text.Append(' ');
                }

                pendingSpace = false;
                text.Append(c);
            }

            if (text.Length == 0)
            {
                return;
            }

            // Tabloda hücre dışına yazılan metin kendi hücresine alınır.
            if (tables.Count > 0 && tables.Peek().Cell is null)
            {
                OpenCell(tables.Peek(), string.Empty, header: false);
            }

            runs.Add(new DocumentRun(text.ToString(), bold > 0, italic > 0, underline > 0));
        }

        public void Tag(string tag)
        {
            bool closing = tag.StartsWith('/');
            int start = closing ? 1 : 0;
            int end = start;
            while (end < tag.Length && char.IsAsciiLetterOrDigit(tag[end]))
            {
                end++;
            }

            string name = tag[start..end];
            string attributes = tag[end..];
            switch (name)
            {
                case "b" or "strong":
                    bold = Math.Max(0, bold + (closing ? -1 : 1));
                    break;
                case "i" or "em":
                    italic = Math.Max(0, italic + (closing ? -1 : 1));
                    break;
                case "u":
                    underline = Math.Max(0, underline + (closing ? -1 : 1));
                    break;
                case "br" when !closing:
                    runs.Add(new DocumentRun("\n", false, false, false));
                    pendingSpace = false;
                    break;
                case "hr" when !closing:
                    Flush();
                    Current.Blocks.Add(new DocumentRule());
                    break;
                case "p" or "div":
                    // <li><p>x</p></li>: henüz metin yoksa liste işareti içteki paragrafa kalır.
                    if (closing || runs.Count > 0)
                    {
                        Flush();
                    }

                    pendingSpace = false;
                    Align(name == "p", closing, attributes);
                    heading = 0;
                    break;
                case "h1" or "h2" or "h3" or "h4":
                    Flush();
                    heading = closing ? 0 : Math.Min(name[1] - '0', 3);
                    break;
                case "ul" or "ol":
                    Flush();
                    if (closing)
                    {
                        if (Current.Lists.TryPop(out _))
                        {
                            depth--;
                        }
                    }
                    else
                    {
                        Enter();
                        Current.Lists.Push(new ListState(name == "ol"));
                    }

                    break;
                case "li":
                    Flush();
                    if (!closing)
                    {
                        marker = Current.Lists.TryPeek(out ListState? list) && list.Ordered
                            ? (++list.Count).ToString(CultureInfo.InvariantCulture) + "."
                            : "•";
                    }

                    break;
                case "table":
                    Flush();
                    if (!closing)
                    {
                        Enter();
                        tables.Push(new TableState());
                    }
                    else if (tables.Count > 0)
                    {
                        CloseTable();
                    }

                    break;
                case "tr":
                    Flush();
                    if (tables.Count > 0)
                    {
                        CloseCell(tables.Peek());
                        tables.Peek().RowOpen = false;
                        if (!closing)
                        {
                            OpenRow(tables.Peek());
                        }
                    }

                    break;
                case "td" or "th":
                    Flush();
                    if (tables.Count > 0)
                    {
                        CloseCell(tables.Peek());
                        if (!closing)
                        {
                            OpenCell(tables.Peek(), attributes, name == "th");
                        }
                    }

                    break;
            }
        }

        public IReadOnlyList<DocumentBlock> Finish()
        {
            Flush();
            while (tables.Count > 0)
            {
                CloseTable();
            }

            return root.Blocks;
        }

        private void Align(bool paragraph, bool closing, string attributes)
        {
            Stack<(bool Paragraph, DocumentAlign? Align)> aligns = Current.Aligns;
            // HTML'deki gibi açık kalan p, yeni p/div açılışında ya da div kapanışında kapanır.
            if (aligns.TryPeek(out (bool Paragraph, DocumentAlign? Align) top) && top.Paragraph)
            {
                aligns.Pop();
            }

            if (!closing)
            {
                DocumentAlign? inherited = aligns.TryPeek(out top) ? top.Align : null;
                aligns.Push((paragraph, ParseAlign(attributes) ?? inherited));
            }
            else if (!paragraph)
            {
                aligns.TryPop(out _);
            }
        }

        private void Enter()
        {
            if (++depth > MaxDepth)
            {
                throw TooComplex();
            }
        }

        private void Flush()
        {
            if (runs.Count > 0 || marker is not null)
            {
                DocumentAlign fallback = tables.Count > 0 && tables.Peek().Cell is { } cell ? cell.Align : DocumentAlign.Left;
                DocumentAlign? align = Current.Aligns.TryPeek(out (bool Paragraph, DocumentAlign? Align) top) ? top.Align : null;
                Current.Blocks.Add(new DocumentParagraph([.. runs], align ?? fallback, heading, marker, Current.Lists.Count));
                runs.Clear();
                marker = null;
            }

            pendingSpace = false;
        }

        private static void OpenRow(TableState table)
        {
            if (++table.Row > MaxRows)
            {
                throw TooComplex();
            }

            table.RowOpen = true;
            table.NextColumn = 1;
        }

        private static void OpenCell(TableState table, string attributes, bool header)
        {
            if (!table.RowOpen)
            {
                OpenRow(table);
            }

            int column = table.NextColumn;
            while (column <= MaxColumns && table.BusyUntil[column] >= table.Row)
            {
                column++;
            }

            if (column > MaxColumns)
            {
                throw TooComplex();
            }

            int wanted = Math.Clamp(Number(attributes, "colspan"), 1, MaxColumns - column + 1);
            int columnSpan = 1;
            while (columnSpan < wanted && table.BusyUntil[column + columnSpan] < table.Row)
            {
                columnSpan++;
            }

            table.Cell = (column, Math.Clamp(Number(attributes, "rowspan"), 1, MaxRows), columnSpan, header, ParseAlign(attributes) ?? DocumentAlign.Left);
            table.NextColumn = column + columnSpan;
        }

        private void CloseCell(TableState table)
        {
            if (table.Cell is not { } cell)
            {
                return;
            }

            for (int c = cell.Column; c < cell.Column + cell.ColumnSpan; c++)
            {
                table.BusyUntil[c] = table.Row + cell.RowSpan - 1;
            }

            table.Cells.Add(new DocumentCell(table.Row, cell.Column, cell.RowSpan, cell.ColumnSpan, cell.Header, table.Blocks));
            table.Blocks = [];
            depth -= table.Lists.Count;
            table.Lists = new Stack<ListState>();
            table.Cell = null;
            table.Aligns.Clear();
            heading = 0;
        }

        private void CloseTable()
        {
            Flush();
            TableState table = tables.Peek();
            CloseCell(table);
            tables.Pop();
            depth -= 1 + table.Lists.Count;
            if (table.Cells.Count > 0)
            {
                Current.Blocks.Add(new DocumentTable(
                    table.Cells.Max(c => c.Column + c.ColumnSpan - 1),
                    [.. table.Cells.Select(c => c with { RowSpan = Math.Min(c.RowSpan, table.Row - c.Row + 1) })]));
            }

            // Hücreye girmeyen bloklar (hücresiz tablo dahil) üst kapsayıcıya aktarılır.
            Current.Blocks.AddRange(table.Blocks);
        }

        private static DocumentAlign? ParseAlign(string attributes) => Attribute(attributes, "align")?.ToLowerInvariant() switch
        {
            "left" => DocumentAlign.Left,
            "center" => DocumentAlign.Center,
            "right" => DocumentAlign.Right,
            "justify" => DocumentAlign.Justify,
            _ => null,
        };

        private static int Number(string attributes, string name) =>
            int.TryParse(Attribute(attributes, name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 1;

        // Temizleyici öznitelikleri hep ` ad="değer"` biçiminde yazar.
        private static string? Attribute(string attributes, string name)
        {
            string prefix = " " + name + "=\"";
            int start = attributes.IndexOf(prefix, StringComparison.Ordinal);
            if (start < 0)
            {
                return null;
            }

            start += prefix.Length;
            int end = attributes.IndexOf('"', start);
            return end < 0 ? null : attributes[start..end];
        }
    }
}
