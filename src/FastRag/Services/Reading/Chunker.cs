using System.Text.RegularExpressions;

namespace FastRag.Services.Reading;

/// <summary>
/// Splits pages into short passages. A passage never crosses a page, so its page number is always exact.
/// </summary>
public static partial class Chunker
{
    public const int TargetLength = 900;
    public const int OverlapLength = 150;

    public static IReadOnlyList<Passage> Split(IEnumerable<PageText> pages) =>
        [.. RemoveLinkAddresses(RemoveRunningLines([.. pages])).SelectMany(page => SplitPage(page.Text).Select(text => new Passage(page.Number, text)))];

    /// <summary>
    /// Removes headers and footers. Left in, a title repeated on every page makes unrelated passages match a question.
    /// The first page that has the line keeps it.
    /// </summary>
    private static IEnumerable<PageText> RemoveRunningLines(IReadOnlyList<PageText> pages)
    {
        const int edge = 3;
        if (pages.Count < 4) return pages;

        var lines = pages.Select(page => page.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
        var running = lines.SelectMany(page => page.Where((_, i) => i < edge || i >= page.Length - edge).Select(Normalize).Distinct())
            .GroupBy(line => line).Where(group => group.Count() > pages.Count / 2).Select(group => group.Key).ToHashSet();
        var seen = new HashSet<string>();

        return pages.Zip(lines, (page, text) => page with
        {
            Text = string.Join('\n', text.Where((line, i) =>
                (i >= edge && i < text.Length - edge) || !running.Contains(Normalize(line)) || seen.Add(Normalize(line)))),
        });

        // Page numbers differ on every page, so all digits count as the same.
        static string Normalize(string line) => Digits().Replace(line, "#");
    }

    /// <summary>
    /// Removes the addresses that a browser prints in brackets after every link. On such pages they take up more room than
    /// the text and make unrelated passages alike. A document with only a few addresses keeps them, because they are its content.
    /// </summary>
    private static IEnumerable<PageText> RemoveLinkAddresses(IEnumerable<PageText> pages)
    {
        var all = pages.ToList();
        return all.Sum(page => PrintedLink().Count(page.Text)) > 2
            ? all.Select(page => page with { Text = PrintedLink().Replace(page.Text, "") })
            : all;
    }

    private static IEnumerable<string> SplitPage(string pageText)
    {
        // PDF line breaks mark where a line ended on paper, not where a sentence did. Only list items and table rows keep theirs.
        var sentences = ListItem().Split(pageText).SelectMany((block, i) =>
            SentenceEnd().Split(Whitespace().Replace(block, " ").Trim()).SelectMany(BreakLongSentence)
                .Select((sentence, j) => i > 0 && j == 0 ? "\n" + sentence : sentence));
        var current = new List<string>();
        var length = 0;

        foreach (var sentence in sentences)
        {
            if (sentence.Length == 0) continue;

            if (length > 0 && length + sentence.Length + 1 > TargetLength)
            {
                yield return Join(current);
                KeepOverlap(current);
                length = current.Sum(part => part.Length + 1);

                // Drop the overlap when it would push the new passage over the target.
                if (length + sentence.Length + 1 > TargetLength)
                {
                    current.Clear();
                    length = 0;
                }
            }

            current.Add(sentence);
            length += sentence.Length + 1;
        }

        if (current.Count > 0) yield return Join(current);
    }

    private static string Join(List<string> sentences) => string.Join(' ', sentences).Replace(TableText.LineMark.ToString(), "").Replace(" \n", "\n").Trim();

    /// <summary>Keeps the last sentences, so a fact split across two passages still appears whole in one.</summary>
    private static void KeepOverlap(List<string> sentences)
    {
        var kept = 0;
        var start = sentences.Count;
        while (start > 0 && kept + sentences[start - 1].Length <= OverlapLength)
            kept += sentences[--start].Length + 1;
        sentences.RemoveRange(0, start);
    }

    /// <summary>Tables and lists can form one very long "sentence", so cut those at a space.</summary>
    private static IEnumerable<string> BreakLongSentence(string sentence)
    {
        while (sentence.Length > TargetLength)
        {
            var cut = sentence.LastIndexOf(' ', TargetLength - 1);
            if (cut <= 0) cut = TargetLength;
            yield return sentence[..cut].Trim();
            sentence = sentence[cut..].Trim();
        }
        yield return sentence;
    }

    /// <summary>The line break before a bullet, a numbered item or a table row.</summary>
    [GeneratedRegex(@"\n(?=\u241E|\s*(?:[•▪●◦‣*–-]|o|\(?[0-9]{1,2}[.)]|\(?[a-z]\))\s)")]
    private static partial Regex ListItem();

    /// <summary>A narrow column can break the address anywhere, even inside "http".</summary>
    [GeneratedRegex(@"\s*\(\s*h\s*t\s*t\s*p\s*s?\s*:[^()]{4,250}\)", RegexOptions.IgnoreCase)]
    private static partial Regex PrintedLink();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"(?<=[.!?])\s+(?=[""'(\[]?[A-Z0-9])")]
    private static partial Regex SentenceEnd();
}
