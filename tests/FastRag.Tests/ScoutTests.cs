using FastRag.Services;

namespace FastRag.Tests;

public class ScoutTests
{
    [Theory]
    [InlineData("What does fault code E07 mean?", "ebike-manual.pdf", 5)]
    [InlineData("How long is the motor warranty?", "ebike-manual.pdf", 6)]
    [InlineData("What is the late fee for a book?", "library-handbook.pdf", 3)]
    [InlineData("How many days of paid leave do staff get?", "library-handbook.pdf", 4)]
    public async Task Search_across_two_pdfs_finds_the_right_file_and_page(string question, string file, int page)
    {
        using var workspace = await Workspace.WithBothSamples();

        var best = (await workspace.Scout.SearchAsync(question, 6))[0];

        Assert.Equal((file, page), (best.FileName, best.Page));
    }

    [Fact]
    public async Task Search_ignores_pdfs_that_are_not_selected()
    {
        using var workspace = await Workspace.WithBothSamples();
        workspace.Documents.SetSelected(workspace.Documents.GetAll()[0].Id, false);

        var found = await workspace.Scout.SearchAsync("What does fault code E07 mean?", 6);

        Assert.NotEmpty(found);
        Assert.All(found, passage => Assert.Equal("library-handbook.pdf", passage.FileName));
    }

    [Theory]
    [InlineData("\"unclosed AND (NEAR* text:")]
    [InlineData("???")]
    [InlineData("'; DROP TABLE documents; --")]
    public async Task Search_accepts_any_punctuation(string question)
    {
        using var workspace = await Workspace.WithBothSamples();
        await workspace.Scout.SearchAsync(question, 6);
        Assert.Equal(2, workspace.Documents.GetAll().Count);
    }

    [Fact]
    public async Task Scout_searches_again_for_what_is_missing_and_stops_when_it_has_enough()
    {
        using var workspace = await Workspace.WithBothSamples();
        workspace.Model.Decisions.Enqueue("""{"items":[{"asked":"the code","quote":"E07","passage":1},{"asked":"leave days","quote":"none","passage":0,"action":"search","query":"days of paid leave for staff"}]}""");
        var steps = new List<string>();

        var found = (await workspace.Scout.FindAsync("What does fault code E07 mean?", steps.Add)).Passages;

        Assert.Contains(found, passage => passage is { FileName: "ebike-manual.pdf", Page: 5 });
        Assert.Contains(found, passage => passage is { FileName: "library-handbook.pdf", Page: 4 });
        Assert.Equal(found.Count, found.Select(passage => passage.Id).Distinct().Count());
        Assert.Equal(3, steps.Count);
        Assert.Contains("days of paid leave", steps[1]);
    }

    [Theory]
    [InlineData("""{"items":[{"asked":"x","quote":"none","passage":0,"action":"search","query":"What does fault code E07 mean?"}]}""")]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"items":[{"asked":"What does fault code E07 mean?","quote":"none","passage":99,"action":"open_page","page_of":99}]}""")]
    [InlineData("""{"items":[{"ask""")]
    public async Task Scout_stops_when_a_decision_is_no_use(string decision)
    {
        using var workspace = await Workspace.WithBothSamples();
        for (var i = 0; i < 9; i++) workspace.Model.Decisions.Enqueue(decision);

        await workspace.Scout.FindAsync("What does fault code E07 mean?");

        // One message plans and one judges.
        Assert.Equal(2, workspace.Model.Messages.Count);
    }

    [Fact]
    public async Task Scout_never_searches_more_than_the_limit()
    {
        using var workspace = await Workspace.WithBothSamples();
        foreach (var query in new[] { "motor warranty", "late fee", "paid leave", "battery", "brakes" })
            workspace.Model.Decisions.Enqueue($$"""{"items":[{"asked":"x","quote":"none","passage":0,"query":"{{query}}"}]}""");

        await workspace.Scout.FindAsync("What does fault code E07 mean?");

        Assert.InRange(workspace.Model.Messages.Count, 2, 3);
    }

    [Fact]
    public async Task Opening_a_page_adds_the_rest_of_it()
    {
        using var workspace = new Workspace();
        var id = workspace.Store.AddDocument("a.pdf", "x", 1, true);
        workspace.Store.ReplacePassages(id, [new Passage(1, "Zebra list begins"), .. Enumerable.Range(0, 3).Select(i => new Passage(1, $"part {i}"))]);
        workspace.Model.Decisions.Enqueue("""{"items":[{"asked":"the rest","quote":"none","passage":0,"action":"open_page","page_of":1}]}""");

        var found = (await workspace.Scout.FindAsync("zebra")).Passages;

        Assert.Equal(["Zebra list begins", "part 0", "part 1", "part 2"], found.Select(passage => passage.Text));
    }

    [Fact]
    public async Task The_best_of_each_search_is_kept_whatever_the_other_search_says()
    {
        using var workspace = new Workspace();
        var id = workspace.Store.AddDocument("a.pdf", "x", 1, true);
        // Shorter texts rank higher by words, so the rare passage is third by words and missing by meaning.
        var ids = workspace.Store.ReplacePassages(id, [.. Enumerable.Range(0, 12).Select(i => new Passage(1, "zebra" + string.Concat(Enumerable.Repeat(" filler", i))))]);
        await workspace.Index.ReplaceAsync(id, [.. ids.Where((_, i) => i != 2)], [.. Enumerable.Range(0, 11).Select(i => Enumerable.Repeat(1f, 512).ToArray())]);

        var found = await workspace.Scout.SearchAsync("zebra", 6);

        Assert.Equal(6, found.Count);
        Assert.Contains(found, passage => passage.Id == ids[2]);
    }

    [Fact]
    public async Task An_invented_quote_counts_as_missing()
    {
        using var workspace = await Workspace.WithBothSamples();
        workspace.Model.Decisions.Enqueue("""{"items":[{"asked":"motor warranty","quote":"The warranty lasts ninety years","passage":1}]}""");
        var steps = new List<string>();

        await workspace.Scout.FindAsync("What does fault code E07 mean?", steps.Add);

        Assert.StartsWith("Missing: motor warranty. Searched for \"motor warranty\"", steps[1]);
    }

    [Fact]
    public async Task Two_searches_in_one_round_add_each_passage_once()
    {
        using var workspace = await Workspace.WithBothSamples();
        workspace.Model.Decisions.Enqueue("""{"items":[{"asked":"paid leave days","quote":"none","passage":0},{"asked":"days of paid leave","quote":"none","passage":0}]}""");

        var found = (await workspace.Scout.FindAsync("What does fault code E07 mean?")).Passages;

        Assert.Equal(found.Count, found.Select(passage => passage.Id).Distinct().Count());
    }

    [Fact]
    public async Task Each_planned_fact_gets_its_own_search()
    {
        using var workspace = await Workspace.WithBothSamples();
        workspace.Model.Plan = ["fault code E07", "paid leave for full-time staff", "late fee per item"];
        var steps = new List<string>();

        var found = (await workspace.Scout.FindAsync("What does fault code E07 mean?", steps.Add)).Passages;

        Assert.Contains(found, passage => passage is { FileName: "library-handbook.pdf", Page: 4 });
        Assert.Contains(found, passage => passage is { FileName: "library-handbook.pdf", Page: 3 });
        Assert.Equal(found.Count, found.Select(passage => passage.Id).Distinct().Count());
        Assert.StartsWith("Searched for \"paid leave for full-time staff\"", steps[2]);
        Assert.Contains("Facts to find: fault code E07; paid leave for full-time staff; late fee per item", workspace.Model.Messages[^1]);
    }
}
