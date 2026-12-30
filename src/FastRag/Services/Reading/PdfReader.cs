using System.Text;
using Tabula;
using Tabula.Extractors;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Util;

namespace FastRag.Services.Reading;

public sealed record ReadProgress(int Page, int Pages, bool Scanned);

/// <summary>Reads each page's text and tables. Scanned pages and pictures go through text recognition.</summary>
public static class PdfReader
{
    /// <summary>Raised when reading improves, so that saved PDFs are read again.</summary>
    public const int Version = 3;

    // Below this many letters, a page with a picture is taken for a scan. Scans often carry a stamp or a page number.
    private const int FewestLetters = 30;

    /// <summary>Page numbers count from 1, in the order a PDF viewer shows them.</summary>
    public static IReadOnlyList<PageText> Read(byte[] pdf, int maxPages, IPageOcr ocr, IProgress<ReadProgress>? progress = null, CancellationToken cancel = default)
    {
        try
        {
            using var document = PdfDocument.Open(pdf);

            if (document.NumberOfPages > maxPages)
                throw new UserException($"This PDF has {document.NumberOfPages} pages. The limit is {maxPages}.");

            var pages = new List<PageText>(document.NumberOfPages);
            var seenPictures = new HashSet<int>();
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancel.ThrowIfCancellationRequested();
                var page = document.GetPage(number);
                var letters = page.Letters.Count(letter => !string.IsNullOrWhiteSpace(letter.Value));
                var pictures = NewPictures(page, seenPictures);

                // Some programs save text as drawn shapes, which only text recognition can read.
                var scanned = letters < FewestLetters && (page.NumberOfImages > 0 || page.Paths.Count > 0);
                progress?.Report(new ReadProgress(number, document.NumberOfPages, scanned || pictures.Count > 0));

                pages.Add(new PageText(number, scanned
                    ? ReadingOrder.Read(ocr.Read(pdf, number))
                    : ReadDigital(document, page) + ReadPictures(pdf, page, pictures, ocr)));
            }

            if (pages.All(page => string.IsNullOrWhiteSpace(page.Text)))
                throw new UserException("No text was found in this PDF.");

            return pages;
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new UserException("This PDF is password protected. Remove the password and try again.");
        }
        catch (Exception error) when (error is not UserException and not OperationCanceledException)
        {
            throw new UserException("This file couldn't be read as a PDF. It may be damaged.", error);
        }
    }

    private static string ReadDigital(PdfDocument document, Page page)
    {
        var tables = RuledTables(document, page);
        var rest = page.Letters.Where(letter => !tables.Any(table => table.Contains(letter))).ToList();
        tables.AddRange(UnruledTables(page, rest));
        return LetterText.Read(page.Letters, tables);
    }

    /// <summary>Tables with drawn lines, which show exactly where each cell ends.</summary>
    private static List<FoundTable> RuledTables(PdfDocument document, Page page)
    {
        if (page.Paths.Count == 0) return [];

        var found = new List<FoundTable>();
        foreach (var table in new SpreadsheetExtractionAlgorithm().Extract(ObjectExtractor.Extract(document, page.Number)))
        {
            var rows = table.Rows.Select(row => row.Select(cell => CellText(page, cell)).ToArray())
                .Where(row => row.Any(cell => cell.Length > 0)).ToList();
            // Double lines produce extra empty columns.
            var columns = Enumerable.Range(0, table.ColumnCount).Where(i => rows.Any(row => i < row.Length && row[i].Length > 0)).ToList();
            // Boxes drawn around a paragraph are found too, but don't have several rows with several cells.
            if (rows.Count(row => row.Count(cell => cell.Length > 0) > 1) < 2 || columns.Count < 2) continue;

            var cells = rows.Select(row => columns.Select(i => i < row.Length ? row[i] : "").ToList()).ToList();
            // Double lines can also shift the cells of a row sideways, and then the columns can't be trusted.
            if (columns.Count > 2 * Math.Max(1, cells[0].Count(cell => cell.Length > 0))) continue;

            // An empty first cell usually belongs to a taller cell above it.
            for (var i = 1; i < cells.Count; i++)
                if (cells[i][0].Length == 0 && cells[i].Any(cell => cell.Length > 0)) cells[i][0] = cells[i - 1][0];

            found.Add(new FoundTable(table.Left, table.Bottom, table.Right, table.Top, TableText.Write(cells)));
        }
        return found;
    }

    /// <summary>
    /// The letters inside a cell. Tabula's own text has stray spaces and swapped letters in PDFs printed from a browser,
    /// because there a letter's box is only as large as its ink.
    /// </summary>
    private static string CellText(Page page, Cell cell)
    {
        var area = new FoundTable(cell.Left, cell.Bottom, cell.Right, cell.Top, []);
        return LetterText.Read(page.Letters.Where(letter => area.Contains(letter, margin: 0)), []).Replace('\n', ' ').Trim();
    }

    private static IEnumerable<FoundTable> UnruledTables(Page page, IReadOnlyList<Letter> letters)
    {
        var words = DefaultWordExtractor.Instance.GetWords(letters).Where(word => word.Text.Length > 0).ToList();
        var boxes = words.Select(word => ToBox(word, page.Height)).Where(box => box.Height > 0);

        // Words closer than a wide space belong together. What is left are the cells of a table, or whole lines of text.
        var pieces = new List<TextBox>();
        foreach (var line in TableText.Lines(boxes))
        {
            var piece = line[0];
            foreach (var word in line.Skip(1))
            {
                if (word.Left - piece.Right < Math.Max(word.Height, piece.Height))
                {
                    piece = new TextBox(piece.Text + " " + word.Text, piece.Left, Math.Min(piece.Top, word.Top), word.Right, Math.Max(piece.Bottom, word.Bottom));
                    continue;
                }
                pieces.Add(piece);
                piece = word;
            }
            pieces.Add(piece);
        }

        return TableText.Find(pieces).Select(table => new FoundTable(
            table.Boxes.Min(box => box.Left), page.Height - table.Boxes.Max(box => box.Bottom),
            table.Boxes.Max(box => box.Right), page.Height - table.Boxes.Min(box => box.Top), TableText.Write(table.Rows)));
    }

    private static string ReadPictures(byte[] pdf, Page page, IReadOnlyList<Area> pictures, IPageOcr ocr)
    {
        if (pictures.Count == 0) return "";

        var words = page.GetWords().Select(word => ToBox(word, page.Height)).ToList();
        // A picture with plenty of selectable text over it is a background, or a scan that was already recognised.
        var unread = pictures.Where(area => words.Count(word => IsInside(area, word)) < 20).ToList();
        if (unread.Count == 0) return "";

        var text = ReadingOrder.Read([.. ocr.Read(pdf, page.Number, unread)
            .Where(box => !words.Any(word => IsInside(new Area(box.Left, box.Top, box.Right, box.Bottom), word)))]);
        return text.Length == 0 ? "" : $"\n{TableText.LineMark}{text}";
    }

    /// <summary>The areas with pictures that are large enough to hold text and have not been on an earlier page.</summary>
    private static List<Area> NewPictures(Page page, HashSet<int> seen)
    {
        var areas = new List<Area>();
        foreach (var picture in page.GetImages())
        {
            var box = picture.BoundingBox;
            if (box.Width < 60 || box.Height < 20) continue;

            // Logos and backgrounds repeat on many pages, and reading them once is enough.
            var hash = new HashCode();
            hash.AddBytes(picture.RawBytes);
            if (!seen.Add(hash.ToHashCode())) continue;

            var area = new Area(box.Left, page.Height - box.Top, box.Right, page.Height - box.Bottom);
            // Large pictures are often stored in strips. Joined up, no line of text is cut in half.
            foreach (var near in areas.Where(other => other.Left < area.Right + 2 && other.Right > area.Left - 2 && other.Top < area.Bottom + 2 && other.Bottom > area.Top - 2).ToList())
            {
                areas.Remove(near);
                area = new Area(Math.Min(area.Left, near.Left), Math.Min(area.Top, near.Top), Math.Max(area.Right, near.Right), Math.Max(area.Bottom, near.Bottom));
            }
            areas.Add(area);
        }
        return areas;
    }

    private static TextBox ToBox(Word word, double pageHeight) =>
        new(word.Text, word.BoundingBox.Left, pageHeight - word.BoundingBox.Top, word.BoundingBox.Right, pageHeight - word.BoundingBox.Bottom);

    private static bool IsInside(Area area, TextBox box) =>
        box.MiddleX > area.Left && box.MiddleX < area.Right && box.MiddleY > area.Top && box.MiddleY < area.Bottom;
}

/// <summary>A table on a page, with its position in PDF coordinates, which count from the bottom left.</summary>
internal sealed record FoundTable(double Left, double Bottom, double Right, double Top, IReadOnlyList<string> Rows)
{
    public bool Contains(Letter letter, double margin = 1)
    {
        var (x, y) = ((letter.StartBaseLine.X + letter.EndBaseLine.X) / 2, letter.StartBaseLine.Y);
        return x >= Left - margin && x <= Right + margin && y >= Bottom - margin && y <= Top + margin;
    }
}

/// <summary>Joins letters into text in the order the PDF stores them, which is the reading order in most PDFs.</summary>
internal static class LetterText
{
    public static string Read(IEnumerable<Letter> letters, IReadOnlyList<FoundTable> tables)
    {
        var text = new StringBuilder();
        var written = new HashSet<FoundTable>();
        Letter? last = null;

        foreach (var letter in letters)
        {
            if (string.IsNullOrEmpty(letter.Value)) continue;

            // A table is written where its first letter comes, and its other letters are skipped.
            if (tables.FirstOrDefault(table => table.Contains(letter)) is { } inTable)
            {
                if (written.Add(inTable)) text.Append('\n').AppendJoin('\n', inTable.Rows).Append('\n').Append(TableText.LineMark);
                last = null;
                continue;
            }

            if (last is not null)
            {
                var size = Math.Max(Math.Max(letter.PointSize, last.PointSize), 1);
                if (Math.Abs(letter.StartBaseLine.Y - last.StartBaseLine.Y) > 0.5 * size) text.Append('\n');
                else if (letter.StartBaseLine.X - last.EndBaseLine.X > 0.2 * size || letter.StartBaseLine.X < last.StartBaseLine.X - size) text.Append(' ');
            }
            text.Append(string.IsNullOrWhiteSpace(letter.Value) ? " " : letter.Value);
            last = letter;
        }
        return text.ToString();
    }
}
