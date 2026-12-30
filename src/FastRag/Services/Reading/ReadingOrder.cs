namespace FastRag.Services.Reading;

/// <summary>Turns text boxes into text in the order a person would read them, with columns one after another.</summary>
public static class ReadingOrder
{
    public static string Read(IReadOnlyList<TextBox> boxes)
    {
        var tables = TableText.Find(boxes);
        var inTables = tables.SelectMany(table => table.Boxes).ToHashSet(ReferenceEqualityComparer.Instance);
        var parts = new List<string>();
        var rest = boxes.Where(box => !inTables.Contains(box)).ToList();

        // Tables span the page, so the text above one is read before it and the text below after it.
        foreach (var table in tables)
        {
            var top = table.Boxes.Min(box => box.Top);
            var above = rest.Where(box => box.MiddleY < top).ToList();
            rest.RemoveAll(above.Contains);
            AddText(above);
            parts.AddRange(TableText.Write(table.Rows));
            parts.Add(TableText.LineMark.ToString());
        }
        AddText(rest);
        return string.Join('\n', parts);

        void AddText(IReadOnlyList<TextBox> text)
        {
            foreach (var block in Split(text))
                parts.Add(string.Join('\n', TableText.Lines(block).Select(line => string.Join(' ', line.Select(box => box.Text)))));
        }
    }

    /// <summary>Cuts a page at its empty strips: first between columns, then between blocks above one another.</summary>
    private static IEnumerable<IReadOnlyList<TextBox>> Split(IReadOnlyList<TextBox> boxes)
    {
        if (boxes.Count < 2) return boxes.Count == 0 ? [] : [boxes];
        var height = boxes.Average(box => box.Height);

        if (Gap(boxes, box => box.Left, box => box.Right, 0.8 * height) is { } column)
        {
            var left = boxes.Where(box => box.MiddleX < column).ToList();
            var right = boxes.Where(box => box.MiddleX >= column).ToList();
            // A few short pieces side by side are one line, not two columns.
            if (TableText.Lines(left).Count >= 3 && TableText.Lines(right).Count >= 3)
                return Split(left).Concat(Split(right));
        }

        if (Gap(boxes, box => box.Top, box => box.Bottom, 0.3 * height) is { } row)
            return Split([.. boxes.Where(box => box.MiddleY < row)]).Concat(Split([.. boxes.Where(box => box.MiddleY >= row)]));

        return [boxes];
    }

    /// <summary>The middle of the widest empty strip, or null if none is wide enough.</summary>
    private static double? Gap(IReadOnlyList<TextBox> boxes, Func<TextBox, double> start, Func<TextBox, double> end, double smallest)
    {
        double? middle = null;
        var reached = double.MinValue;
        foreach (var box in boxes.OrderBy(start))
        {
            if (reached > double.MinValue && start(box) - reached > smallest)
            {
                smallest = start(box) - reached;
                middle = (start(box) + reached) / 2;
            }
            reached = Math.Max(reached, end(box));
        }
        return middle;
    }
}
