using System.Globalization;
using System.Net;
using System.Text;

namespace Modulix.Core.Templates.Documents;

/// <summary>Kalem satırı yerleşimindeki sorun.</summary>
public enum DocumentLineIssue
{
    None,

    /// <summary><c>satir.*</c> bir tablo satırının metninde değil (tablo dışı, etiket içi ya da kapanmamış satır).</summary>
    Placement,

    /// <summary>Yinelenen satırın tablosunda dikey birleştirme var.</summary>
    RowSpan,

    /// <summary>Yinelenen satırın içinde tablo var.</summary>
    NestedTable,
}

/// <summary>
/// Belge gövdesinde yinelenen kalem satırları (ADR-0066 dilim d4): metninde <c>{{satir.alan}}</c> bulunan <c>&lt;tr&gt;</c> her kalem için
/// yinelenir. Girdi temizlenmiş HTML'dir (<see cref="DocumentTemplateRules.Clean"/>): metindeki ve öznitelikteki <c>&lt;</c>, <c>&gt;</c>
/// kodlu olduğu için ilk <c>&gt;</c> etiketi bitirir.
/// </summary>
public static class DocumentLineRows
{
    public static DocumentLineIssue Check(string cleanBody) => Scan(cleanBody).Issue;

    public static bool HasRows(string cleanBody) => Scan(cleanBody).Rows.Count > 0;

    /// <summary>
    /// Gövdeyi tek geçişte doldurur: sabit parçalar <paramref name="resolve"/> ile, işaretli satırlar her kalem için bir kez (<c>satir.*</c>
    /// kalemden, diğerleri <paramref name="resolve"/>'dan). Doldurulan metin yeniden doldurulmaz; değerdeki <c>{{…}}</c> olduğu gibi kalır.
    /// Kalem yoksa satır düşer. İşaretli satır yoksa sonuç düz doldurma ile aynıdır.
    /// </summary>
    public static string Expand(
        string cleanBody, IReadOnlyList<IReadOnlyDictionary<string, string>> lines, Func<string, string?> resolve, string? note)
    {
        Layout layout = Scan(cleanBody);
        if (layout.Rows.Count == 0)
        {
            return DocumentRenderModel.Fill(cleanBody, resolve, html: true, DocumentHtml.MaxBodyLength);
        }

        if (lines.Count > DocumentHtml.MaxRows)
        {
            throw new TemplateValidationException(TemplateMessages.DocumentTooComplex(DocumentHtml.MaxRows, DocumentHtml.MaxColumns, DocumentHtml.MaxDepth));
        }

        StringBuilder output = new(cleanBody.Length);

        // Her parça kalan uzunluk bütçesiyle doldurulur: büyük gövde oluşmadan reddedilir.
        void Append(string part, Func<string, string?> values) =>
            output.Append(DocumentRenderModel.Fill(part, values, html: true, DocumentHtml.MaxBodyLength - output.Length));

        int position = 0;
        foreach ((int start, int end) in layout.Rows)
        {
            Append(cleanBody[position..start], resolve);
            string row = cleanBody[start..end];
            foreach (IReadOnlyDictionary<string, string> line in lines)
            {
                Append(row, key => key.StartsWith(DocumentTemplateRules.LinePrefix, StringComparison.Ordinal)
                    ? line.GetValueOrDefault(key[DocumentTemplateRules.LinePrefix.Length..])
                    : resolve(key));
            }

            position = end;
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            Append(cleanBody[position..layout.NoteAt], resolve);
            string paragraph = $"<p>{WebUtility.HtmlEncode(note)}</p>";
            if (output.Length + paragraph.Length > DocumentHtml.MaxBodyLength)
            {
                throw TooLong();
            }

            output.Append(paragraph);
            position = layout.NoteAt;
        }

        Append(cleanBody[position..], resolve);

        // Tablo satır ve öğe sınırı yineleme sonrasında da geçerlidir (önizleme çizim yapmadığı için burada denetlenir).
        string result = output.ToString();
        if (DocumentHtml.CountElements(DocumentHtml.Parse(result)) > DocumentHtml.MaxElements)
        {
            throw TooLong();
        }

        return result;
    }

    private static TemplateValidationException TooLong() => new(TemplateMessages.DocumentTooManyPages(IDocumentRenderer.MaxPages));

    private static bool HasLineField(string text) =>
        TemplateRules.Placeholders(text).Any(p => p.StartsWith(DocumentTemplateRules.LinePrefix, StringComparison.Ordinal));

    private static Layout Scan(string body)
    {
        Stack<Table> tables = new();
        List<(int Start, int End)> rows = [];
        int noteAt = body.Length;
        Layout Failed(DocumentLineIssue issue) => new(issue, rows, noteAt);

        int i = 0;
        while (i < body.Length)
        {
            int open = body.IndexOf('<', i);
            if (HasLineField(body[i..(open < 0 ? body.Length : open)]))
            {
                if (!tables.TryPeek(out Table? current) || current.RowStart < 0)
                {
                    return Failed(DocumentLineIssue.Placement);
                }

                current.RowMarked = true;
            }

            if (open < 0)
            {
                break;
            }

            int close = body.IndexOf('>', open);
            if (close < 0)
            {
                break;
            }

            string tag = body[(open + 1)..close];
            i = close + 1;
            if (HasLineField(tag))
            {
                return Failed(DocumentLineIssue.Placement);
            }

            bool closing = tag.StartsWith('/');
            string name = string.Concat(tag.Skip(closing ? 1 : 0).TakeWhile(char.IsAsciiLetterOrDigit));
            tables.TryPeek(out Table? table);
            switch (name)
            {
                case "table" when !closing:
                    if (table is { RowStart: >= 0 })
                    {
                        table.RowHasTable = true;
                    }

                    tables.Push(new Table());
                    break;
                case "table" when table is not null:
                    tables.Pop();
                    if (table is { RowStart: >= 0, RowMarked: true })
                    {
                        return Failed(DocumentLineIssue.Placement);
                    }

                    if (table.HasMarkedRow)
                    {
                        if (table.HasRowSpan)
                        {
                            return Failed(DocumentLineIssue.RowSpan);
                        }

                        noteAt = close + 1;
                    }

                    break;
                case "tr" when table is not null && !closing:
                    if (table is { RowStart: >= 0, RowMarked: true })
                    {
                        return Failed(DocumentLineIssue.Placement);
                    }

                    table.RowStart = open;
                    table.RowMarked = false;
                    table.RowHasTable = false;
                    break;
                case "tr" when table is { RowStart: >= 0 }:
                    if (table.RowMarked)
                    {
                        if (table.RowHasTable)
                        {
                            return Failed(DocumentLineIssue.NestedTable);
                        }

                        rows.Add((table.RowStart, close + 1));
                        table.HasMarkedRow = true;
                    }

                    table.RowStart = -1;
                    break;
                case "td" or "th" when table is not null && !closing && RowSpan(tag) > 1:
                    table.HasRowSpan = true;
                    break;
            }
        }

        // Kapanışı yazılmamış tablo: işaretli satırı varsa reddedilir (not tablonun içine düşerdi).
        if (tables.Any(table => table.HasMarkedRow || table is { RowStart: >= 0, RowMarked: true }))
        {
            return Failed(DocumentLineIssue.Placement);
        }

        return new Layout(DocumentLineIssue.None, rows, noteAt);
    }

    // Temizleyici öznitelikleri hep ` ad="değer"` biçiminde yazar; sayı olmayan değeri ayrıştırıcı da 1 sayar.
    private static int RowSpan(string tag)
    {
        const string Prefix = " rowspan=\"";
        int start = tag.IndexOf(Prefix, StringComparison.Ordinal);
        if (start < 0)
        {
            return 1;
        }

        start += Prefix.Length;
        int end = tag.IndexOf('"', start);
        return end > start && int.TryParse(tag[start..end], NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 1;
    }

    private sealed class Table
    {
        public int RowStart { get; set; } = -1;

        public bool RowMarked { get; set; }

        public bool RowHasTable { get; set; }

        public bool HasMarkedRow { get; set; }

        public bool HasRowSpan { get; set; }
    }

    private sealed record Layout(DocumentLineIssue Issue, IReadOnlyList<(int Start, int End)> Rows, int NoteAt);
}
