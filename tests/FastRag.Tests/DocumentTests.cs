using FastRag.Services;
using FastRag.Services.Reading;
using Microsoft.Data.Sqlite;

namespace FastRag.Tests;

public class DocumentTests
{
    [Fact]
    public void Reader_keeps_page_numbers()
    {
        var pages = PdfReader.Read(Workspace.Sample("ebike-manual.pdf"), 500, new FakeOcr());

        Assert.Equal(6, pages.Count);
        Assert.Contains("E07", pages.Single(page => page.Number == 5).Text);
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("damaged")]
    [InlineData("long")]
    public void Reader_explains_why_a_file_is_refused(string kind)
    {
        var (pdf, expected) = kind switch
        {
            "blank" => (Workspace.Pdf("", ""), "No text was found"),
            "damaged" => ("not a pdf"u8.ToArray(), "couldn't be read"),
            _ => (Workspace.Pdf("a", "b", "c"), "limit is 2"),
        };

        var error = Assert.Throws<UserException>(() => PdfReader.Read(pdf, maxPages: 2, new FakeOcr()));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Passages_stay_short_lose_nothing_and_never_cross_a_page()
    {
        var first = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"First page sentence number {i} is here."));
        var second = string.Join(' ', Enumerable.Range(0, 600).Select(i => $"cell{i}"));

        var passages = Chunker.Split([new PageText(1, first), new PageText(2, second)]);

        Assert.All(passages, passage => Assert.InRange(passage.Text.Length, 1, Chunker.TargetLength));
        Assert.DoesNotContain(passages, passage => passage.Page == 1 && passage.Text.Contains("cell"));
        Assert.All(Enumerable.Range(0, 200), i => Assert.Contains(passages, p => p.Text.Contains($"number {i} is")));
        var cells = passages.Where(p => p.Page == 2).SelectMany(p => p.Text.Split(' ')).ToHashSet();
        Assert.All(Enumerable.Range(0, 600), i => Assert.Contains($"cell{i}", cells));
    }

    [Fact]
    public void List_items_stay_on_their_own_lines()
    {
        var passage = Assert.Single(Chunker.Split([new PageText(1, "Steps to\nfollow:\n 1. Scope the\nwork.\n2. Start.\no Item")]));
        Assert.Equal("Steps to follow:\n1. Scope the work.\n2. Start.\no Item", passage.Text);
    }

    [Fact]
    public void Headers_and_footers_are_removed_after_the_first_page()
    {
        var pages = Enumerable.Range(1, 6).Select(i => new PageText(i, $"The Big Manual\n{string.Join('\n', Enumerable.Range(0, 8).Select(line => $"Topic {(char)('a' + i)}{(char)('a' + line)}."))}\nPage {i}"));

        var passages = Chunker.Split(pages);

        Assert.Equal(1, passages.Single(passage => passage.Text.Contains("The Big Manual")).Page);
        Assert.Equal("Topic ga. Topic gb. Topic gc. Topic gd. Topic ge. Topic gf. Topic gg. Topic gh.", passages.Single(passage => passage.Page == 6).Text);
    }

    [Fact]
    public async Task Page_limit_applies_to_the_selected_pdfs_combined()
    {
        using var workspace = new Workspace(maxPages: 5);
        Assert.True(await workspace.Documents.AddAsync("a.pdf", Workspace.Pdf("a1", "a2", "a3")));
        Assert.True(await workspace.Documents.AddAsync("b.pdf", Workspace.Pdf("b1", "b2")));
        Assert.False(await workspace.Documents.AddAsync("c.pdf", Workspace.Pdf("c1")));
        var ids = workspace.Documents.GetAll().Select(document => document.Id).ToList();

        var error = Assert.Throws<UserException>(() => workspace.Documents.SetSelected(ids[2], true));
        Assert.Contains("6 pages", error.Message);

        workspace.Documents.SetSelected(ids[1], false);
        workspace.Documents.SetSelected(ids[2], true);
        Assert.Equal([true, false, true], workspace.Documents.GetAll().Select(document => document.Selected));
    }

    [Fact]
    public async Task Deleting_removes_the_file_and_its_passages()
    {
        using var workspace = new Workspace();
        await workspace.Documents.AddAsync("manual.pdf", Workspace.Sample("ebike-manual.pdf"));
        var id = workspace.Documents.GetAll().Single().Id;
        Assert.True(File.Exists(workspace.Documents.PathOf(id)));
        await Assert.ThrowsAsync<AlreadySavedException>(() =>
            workspace.Documents.AddAsync("copy.pdf", Workspace.Sample("ebike-manual.pdf")));

        await workspace.Documents.DeleteAsync(id);

        Assert.False(File.Exists(workspace.Documents.PathOf(id)));
        Assert.Empty(workspace.Documents.GetAll());
        Assert.Empty(await workspace.Scout.SearchAsync("What does code E07 mean?", 6));
    }

    [Fact]
    public async Task Files_with_the_same_name_can_be_told_apart()
    {
        using var workspace = new Workspace();
        await workspace.Documents.AddAsync("guide.pdf", Workspace.Pdf("one"));
        await workspace.Documents.AddAsync("guide.pdf", Workspace.Pdf("two"));
        Assert.Equal(["guide.pdf", "guide (2).pdf"], workspace.Documents.GetAll().Select(document => document.Name));
    }

    [Fact]
    public async Task Pdfs_with_old_or_missing_search_data_are_read_again()
    {
        using var workspace = await Workspace.WithBothSamples();
        Assert.Empty(await workspace.Documents.FindOutdatedAsync());
        var (first, second) = (workspace.Documents.GetAll()[0], workspace.Documents.GetAll()[1]);
        workspace.Store.MarkReady(first.Id, 1);
        await workspace.Index.DeleteAsync(second.Id);

        var outdated = await workspace.Documents.FindOutdatedAsync();
        Assert.Equal([first.Id, second.Id], outdated.Select(document => document.Id));
        foreach (var document in outdated) await workspace.Documents.UpdateAsync(document);

        Assert.Empty(await workspace.Documents.FindOutdatedAsync());
        Assert.Equal(5, (await workspace.Scout.SearchAsync("What does fault code E07 mean?", 6))[0].Page);
    }

    [Fact]
    public void A_database_from_the_first_version_still_opens()
    {
        var folder = Directory.CreateTempSubdirectory("fastrag-test-").FullName;
        try
        {
            var path = Path.Combine(folder, "fastrag.db");
            using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE documents (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, hash TEXT NOT NULL UNIQUE, pages INTEGER NOT NULL, selected INTEGER NOT NULL);
                    CREATE TABLE passages (id INTEGER PRIMARY KEY AUTOINCREMENT, document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE, page INTEGER NOT NULL, text TEXT NOT NULL, vector BLOB NOT NULL);
                    INSERT INTO documents VALUES (7, 'old.pdf', 'x', 3, 1);
                    INSERT INTO passages VALUES (1, 7, 2, 'old text', x'00');
                    """;
                command.ExecuteNonQuery();
            }

            _ = new Store(path);
            var store = new Store(path);

            Assert.Equal(new Document(7, "old.pdf", 3, true, 0), Assert.Single(store.GetDocuments()));
            Assert.Single(store.ReplacePassages(7, [new Passage(1, "new text")]));
            Assert.Single(store.SearchByWords("new", 5));
            Assert.Empty(store.SearchByWords("old", 5));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Addresses_printed_after_links_are_removed_unless_there_are_few()
    {
        const string link = " (http://db.example.or\ng/item/12/)";
        Assert.Equal("Ring, Dress and Suit cost 5.", Assert.Single(Chunker.Split([new PageText(1, $"Ring{link}, Dress{link} and Suit (htt\np://a.example/1) cost 5.")])).Text);
        Assert.Contains("db.example", Assert.Single(Chunker.Split([new PageText(1, $"See the shop{link}.")])).Text);
    }
}
