using FastRag.Services;
using FastRag.Services.Agents;
using FastRag.Services.Reading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace FastRag.Tests;

/// <summary>A temporary data folder with every service wired to the fake model.</summary>
internal sealed class Workspace : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fastrag-test-").FullName;

    public Workspace(int maxPages = 500)
    {
        var options = Options.Create(new FastRagOptions { DataFolder = _folder, MaxPages = maxPages });
        Store = new Store(Path.Combine(_folder, "fastrag.db"));
        Documents = new DocumentService(Store, Index, Model, Ocr, options);
        Scout = new Scout(Store, Index, Model, options);
        Agents = new AgentTeam(new Sentry(Model), Scout, new Scribe(Model), Arbiter = new Arbiter(Model));
    }

    public FakeModel Model { get; } = new();
    public FakeIndex Index { get; } = new();
    public FakeOcr Ocr { get; } = new();
    public Store Store { get; }
    public DocumentService Documents { get; }
    public Scout Scout { get; }
    public Arbiter Arbiter { get; }
    public AgentTeam Agents { get; }

    public static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "samples", name));

    public static byte[] Pdf(params string[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            if (text.Length > 0) page.AddText(text, 12, new PdfPoint(50, 700), font);
        }
        return builder.Build();
    }

    public static async Task<Workspace> WithBothSamples()
    {
        var workspace = new Workspace();
        foreach (var name in new[] { "ebike-manual.pdf", "library-handbook.pdf" })
            await workspace.Documents.AddAsync(name, Sample(name));
        return workspace;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }
}
