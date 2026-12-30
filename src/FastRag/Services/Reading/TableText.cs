using System.Text.RegularExpressions;

namespace FastRag.Services.Reading;

/// <summary>Finds tables by how text lines up, and writes each row as text that still makes sense on its own.</summary>
public static partial class TableText
{
    /// <summary>Marks a line that must keep its line break. Chunker removes it, so it never reaches a passage.</summary>
    public const char LineMark = '\u241E';

    private const int LongestRow = 500;

    /// <summary>
    /// Writes "Boat: Grace Ellery | Length: 35 feet". A row then keeps its meaning when it is cut off from the header.
    /// </summary>
    public static IReadOnlyList<string> Write(IReadOnlyList<IReadOnlyList<string>> table)
    {
        var rows = table.Select(row => row.Select(cell => Spaces().Replace(cell, " ").Trim()).ToArray())
            .Where(row => row.Any(cell => cell.Length > 0)).ToList();
        if (rows.Count == 0) return [];

        // Headers are short names that differ. A number in the first row means that the table has no header.
        var header = rows[0].Where(cell => cell.Length > 0).ToArray();
        var hasHeader = rows.Count > 1 && header.Length > 1 && header.Distinct().Count() == header.Length
            && header.All(cell => cell.Length <= 60 && !StartsWithNumber().IsMatch(cell));

        // In a grid, the corner above the row names is empty.
        var isGrid = hasHeader && rows[0][0].Length == 0 && rows[0].Skip(1).All(cell => cell.Length > 0);

        return [.. rows.SelectMany((row, i) =>
        {
            // Double lines around a table give some rows empty extra cells, so a full row is matched without them.
            var filled = row.Where(cell => cell.Length > 0).ToArray();
            var cells = filled.Length == header.Length ? filled : row;
            var named = i > 0 && isGrid && row.Length == rows[0].Length
                ? row.Select((cell, column) => column == 0 || cell.Length == 0 ? cell : $"{rows[0][column]}: {cell}").Where(cell => cell.Length > 0).ToArray()
                : i > 0 && hasHeader && cells.Length == header.Length
                ? cells.Select((cell, column) => cell.Length == 0 ? "" : $"{header[column]}: {cell}").Where(cell => cell.Length > 0).ToArray()
                : filled;

            var line = string.Join(" | ", named);
            if (line.Length <= LongestRow || named.Length < 2) return [LineMark + line];

            // A long row will be cut into several passages, so each part repeats the first cell, which says what the row is about.
            return named.Skip(1).SelectMany(cell => SplitCell(cell, LongestRow - Math.Min(named[0].Length, 100)))
                .Select(part => $"{LineMark}{named[0]} | {part}").ToArray();
        })];
    }

    /// <summary>Cuts a long cell after a sentence. Every part keeps the column name.</summary>
    private static IEnumerable<string> SplitCell(string cell, int longest)
    {
        var name = cell.IndexOf(": ", StringComparison.Ordinal) is > 0 and <= 60 and var end ? cell[..(end + 2)] : "";
        var part = "";
        foreach (var sentence in SentenceEnd().Split(cell[name.Length..]))
        {
            if (part.Length > 0 && part.Length + sentence.Length > longest)
            {
                yield return name + part;
                part = "";
            }
            part = part.Length == 0 ? sentence : part + " " + sentence;
        }
        yield return name + part;
    }

    /// <summary>
    /// Finds runs of lines whose pieces share the same columns. Returns each table with the boxes it used.
    /// </summary>
    public static IReadOnlyList<(IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<TextBox> Boxes)> Find(IReadOnlyList<TextBox> boxes)
    {
        var lines = Lines(boxes);
        var tables = new List<(IReadOnlyList<IReadOnlyList<string>>, IReadOnlyList<TextBox>)>();

        for (var start = 0; start < lines.Count; start++)
        {
            var columns = lines[start];
            if (columns.Count < 2) continue;

            var rows = new List<List<string>> { columns.Select(box => box.Text).ToList() };
            var used = new List<TextBox>(columns);
            var end = start + 1;
            for (; end < lines.Count; end++)
            {
                var line = lines[end];
                var height = line.Average(box => box.Height);
                var gap = line.Min(box => box.Top) - lines[end - 1].Max(box => box.Bottom);
                if (gap > 2.5 * height) break;

                var places = line.Select(box => ColumnOf(box, columns)).ToList();
                if (places.Contains(-1) || places.Distinct().Count() != places.Count) break;

                if (places.Count == 1 && places[0] == 0) break;
                // A line with nothing in the first column continues the cells above it.
                if (places[0] == 0) rows.Add([.. columns.Select(_ => "")]);
                for (var i = 0; i < line.Count; i++)
                {
                    var cell = rows[^1][places[i]];
                    rows[^1][places[i]] = cell.Length == 0 ? line[i].Text : cell + " " + line[i].Text;
                }
                used.AddRange(line);
            }

            // Two columns of ordinary text also line up, but their pieces are long.
            var typicalLength = used.Select(box => box.Text.Length).Order().ElementAt(used.Count / 2);
            // A bulleted or numbered list looks like a table with the bullets as its first column.
            var bullets = rows.Count(row => Bullet().IsMatch(row[0]));
            if (rows.Count < 3 || typicalLength > 30 || bullets > rows.Count / 2) continue;

            tables.Add((rows, used));
            start = end - 1;
        }
        return tables;
    }

    /// <summary>Groups boxes into lines from top to bottom, each from left to right.</summary>
    public static IReadOnlyList<IReadOnlyList<TextBox>> Lines(IEnumerable<TextBox> boxes)
    {
        var lines = new List<List<TextBox>>();
        foreach (var box in boxes.OrderBy(box => box.MiddleY))
        {
            var line = lines.Count == 0 ? null : lines[^1];
            if (line is not null && Math.Abs(line.Average(other => other.MiddleY) - box.MiddleY) < 0.5 * Math.Min(box.Height, line.Average(other => other.Height)))
                line.Add(box);
            else
                lines.Add([box]);
        }
        foreach (var line in lines) line.Sort((a, b) => a.Left.CompareTo(b.Left));
        return lines;
    }

    private static int ColumnOf(TextBox box, IReadOnlyList<TextBox> columns)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            // A cell may be wider than its header, but it can't reach into the next column.
            var rightLimit = i + 1 < columns.Count ? columns[i + 1].Left : double.MaxValue;
            var overlaps = box.Left < columns[i].Right && box.Right > columns[i].Left;
            if (overlaps && box.Left < rightLimit && box.Right <= rightLimit + box.Height) return i;
        }
        return -1;
    }

    [GeneratedRegex(@"^(\W*|o|\(?\w{1,2}[.)])$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z0-9])")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^[^\p{L}]*\d")]
    private static partial Regex StartsWithNumber();
}
