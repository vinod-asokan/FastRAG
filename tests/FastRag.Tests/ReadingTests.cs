using FastRag.Services.Reading;

namespace FastRag.Tests;

/// <summary>These use the real text recognition, which needs no download.</summary>
public class ReadingTests
{
    [Fact]
    public void Scanned_pages_and_their_tables_are_read()
    {
        using var ocr = new PageOcr();
        var pages = PdfReader.Read(Workspace.Sample("lifeboat-scan.pdf"), 500, ocr);

        Assert.Equal([1, 2, 3], pages.Select(page => page.Number));
        Assert.Contains("eighteen volunteers", pages[0].Text);
        Assert.Contains("Boat: Northern Light | In service: 1946 to 1974 | Length: 42 feet | Top speed: 9 knots | Rescues: 187", pages[1].Text);
        Assert.Contains("channel 16", pages[2].Text);
    }

    [Fact]
    public void Tables_with_and_without_lines_and_text_in_pictures_are_read()
    {
        using var ocr = new PageOcr();
        var passages = Chunker.Split(PdfReader.Read(Workspace.Sample("garden-guide.pdf"), 500, ocr));

        Assert.Contains(passages, passage => passage.Page == 1 && passage.Text.Contains("\nPlot size: Medium, 50 m² | Yearly fee: £64 | Waiting list: 11 months\n"));
        Assert.Contains(passages, passage => passage.Page == 2 && passage.Text.Contains("Imogen Farrow"));
        Assert.Contains(passages, passage => passage.Page == 3 && passage.Text.Contains("Season: Autumn | Jobs for every plot: Dig in the manure, which is delivered in the second week of October. | Shared jobs: Press the apples"));
        Assert.DoesNotContain(passages, passage => passage.Text.Contains(TableText.LineMark));
    }

    [Fact]
    public void Ordinary_pages_are_not_sent_to_text_recognition()
    {
        var ocr = new FakeOcr();
        PdfReader.Read(Workspace.Sample("library-handbook.pdf"), 500, ocr);
        Assert.Empty(ocr.Pages);
    }

    [Fact]
    public void Scanned_columns_are_read_one_after_the_other()
    {
        var boxes = Enumerable.Range(0, 5).SelectMany(i => new[]
        {
            new TextBox($"Left column line {i} with plenty of words in it", 50, 100 + 15 * i, 280, 110 + 15 * i),
            new TextBox($"Right column line {i} with plenty of words in it", 310, 100 + 15 * i, 540, 110 + 15 * i),
        }).Prepend(new TextBox("A heading over both columns of the page", 50, 60, 540, 80)).ToList();

        var lines = ReadingOrder.Read(boxes).Split('\n');

        Assert.StartsWith("A heading", lines[0]);
        Assert.All(lines[1..6], line => Assert.StartsWith("Left", line));
        Assert.All(lines[6..11], line => Assert.StartsWith("Right", line));
    }

    [Fact]
    public void A_bulleted_list_is_not_a_table()
    {
        var boxes = Enumerable.Range(0, 5).SelectMany(i => new[]
        {
            new TextBox("•", 50, 100 + 15 * i, 55, 110 + 15 * i),
            new TextBox($"Point {i}", 70, 100 + 15 * i, 120, 110 + 15 * i),
        }).ToList();

        Assert.Empty(TableText.Find(boxes));
    }

    [Fact]
    public void A_table_without_a_header_keeps_its_rows_as_they_are()
    {
        var rows = TableText.Write([["Oil", "40"], ["Fuel", "220"]]);
        Assert.Equal(["Oil | 40", "Fuel | 220"], rows.Select(row => row.Trim(TableText.LineMark)));
    }

    [Fact]
    public void Every_part_of_a_long_row_says_what_the_row_is_about()
    {
        var text = string.Join(' ', Enumerable.Repeat("The organization knows about its risks.", 40));
        var rows = TableText.Write([["Tier", "Governance", "Management"], ["Partial", text, "Short."]]);

        Assert.InRange(rows.Count, 4, 8);
        Assert.All(rows.Skip(1).SkipLast(1), row => Assert.StartsWith("Tier: Partial | Governance: The organization", row.Trim(TableText.LineMark)));
        Assert.Equal("Tier: Partial | Management: Short.", rows[^1].Trim(TableText.LineMark));
    }

    [Fact]
    public void A_grid_repeats_the_column_name_in_every_row()
    {
        var rows = TableText.Write([["", "Water", "Fire"], ["Water", "25%", "90%"], ["Fire", "150%", "25%"]]);
        Assert.Equal($"{TableText.LineMark}Fire | Water: 150% | Fire: 25%", rows[2]);
    }
}
