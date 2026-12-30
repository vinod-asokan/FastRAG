using System.Security.Cryptography;
using FastRag.Services.Reading;
using Microsoft.Extensions.Options;

namespace FastRag.Services;

public sealed record AddProgress(string Step, double Percent);

/// <summary>Adds, updates, selects and deletes PDFs, and enforces the page limit.</summary>
public sealed class DocumentService(Store store, IVectorIndex index, ILanguageModel model, IPageOcr ocr, IOptions<FastRagOptions> options)
{
    private const int BatchSize = 16;
    private readonly FastRagOptions _options = options.Value;
    private readonly string _folder = Path.Combine(options.Value.ResolveDataFolder(), "pdfs");

    private readonly SemaphoreSlim _saving = new(1, 1);

    public int MaxPages => _options.MaxPages;
    public long MaxBytes => _options.MaxFileMegabytes * 1024L * 1024L;

    public IReadOnlyList<Document> GetAll() => store.GetDocuments();

    /// <summary>Returns true when the new PDF was also selected for search.</summary>
    public async Task<bool> AddAsync(string fileName, byte[] pdf, IProgress<AddProgress>? progress = null, CancellationToken cancel = default)
    {
        var hash = Convert.ToHexString(SHA256.HashData(pdf));
        if (store.FindNameByHash(hash) is { } existing) throw new AlreadySavedException(existing);

        var (pages, passages, vectors) = await PrepareAsync(pdf, progress, cancel);

        var selected = SelectedPages() + pages <= MaxPages;
        var id = store.AddDocument(UnusedName(Path.GetFileName(fileName)), hash, pages, selected);
        try
        {
            Directory.CreateDirectory(_folder);
            await File.WriteAllBytesAsync(PathOf(id), pdf, cancel);
            await SaveAsync(id, passages, vectors, cancel);
        }
        catch
        {
            await DeleteAsync(id);
            throw;
        }
        return selected;
    }

    /// <summary>PDFs read by an older version of FastRAG, and any whose search data is incomplete.</summary>
    public async Task<IReadOnlyList<Document>> FindOutdatedAsync(CancellationToken cancel = default)
    {
        var outdated = new List<Document>();
        foreach (var document in GetAll())
            if (document.Reader != PdfReader.Version || await index.CountAsync(document.Id, cancel) != store.CountPassages(document.Id))
                outdated.Add(document);
        return outdated;
    }

    /// <summary>Reads a saved PDF again. The old passages stay in use until the new ones are ready.</summary>
    public async Task UpdateAsync(Document document, IProgress<AddProgress>? progress = null, CancellationToken cancel = default)
    {
        if (!File.Exists(PathOf(document.Id))) throw new UserException("The saved file is missing. Delete this PDF and add it again.");
        var (_, passages, vectors) = await PrepareAsync(await File.ReadAllBytesAsync(PathOf(document.Id), cancel), progress, cancel);
        await SaveAsync(document.Id, passages, vectors, cancel);
    }

    private async Task<(int Pages, IReadOnlyList<Passage> Passages, IReadOnlyList<float[]> Vectors)> PrepareAsync(
        byte[] pdf, IProgress<AddProgress>? progress, CancellationToken cancel)
    {
        progress?.Report(new AddProgress("Reading pages", 0));
        var reading = progress is null ? null : new Relay<ReadProgress>(read => progress.Report(new AddProgress(
            $"Reading page {read.Page} of {read.Pages}{(read.Scanned ? " (picture)" : "")}", 100.0 * (read.Page - 1) / read.Pages)));
        var (pages, passages) = await Task.Run(() =>
        {
            var read = PdfReader.Read(pdf, MaxPages, ocr, reading, cancel);
            return (read.Count, Chunker.Split(read));
        }, cancel);

        var vectors = new List<float[]>(passages.Count);
        foreach (var batch in passages.Chunk(BatchSize))
        {
            progress?.Report(new AddProgress("Preparing for search", 100.0 * vectors.Count / passages.Count));
            // The search model was trained with these prefixes to tell passages and questions apart.
            vectors.AddRange(await model.EmbedAsync([.. batch.Select(passage => "search_document: " + passage.Text)], cancel));
        }
        return (pages, passages, vectors);
    }

    private async Task SaveAsync(long id, IReadOnlyList<Passage> passages, IReadOnlyList<float[]> vectors, CancellationToken cancel)
    {
        // FastRAG may be open in two browser tabs, and their changes to one PDF must not mix.
        await _saving.WaitAsync(cancel);
        try
        {
            var ids = store.ReplacePassages(id, passages);
            await index.ReplaceAsync(id, ids, vectors, cancel);
            // The text and the vectors are in two databases. If the app stops before this line, the PDF is read again at the next start.
            store.MarkReady(id, PdfReader.Version);
        }
        finally
        {
            _saving.Release();
        }
    }

    public void SetSelected(long id, bool selected)
    {
        var document = GetAll().FirstOrDefault(item => item.Id == id);
        if (document is null || document.Selected == selected) return;

        var total = SelectedPages() + document.Pages;
        if (selected && total > MaxPages)
            throw new UserException($"Selecting \"{document.Name}\" would bring the total to {total} pages. " +
                $"The limit is {MaxPages}, so clear another PDF first.");
        store.SetSelected(id, selected);
    }

    public async Task DeleteAsync(long id)
    {
        store.DeleteDocument(id);
        // Vectors left behind by a failure here are never searched, because the search names the documents to look in.
        await index.DeleteAsync(id);
        if (File.Exists(PathOf(id))) File.Delete(PathOf(id));
    }

    public string PathOf(long id) => Path.Combine(_folder, $"{id}.pdf");

    /// <summary>Folders often hold different files with the same name, and answers must show which one they mean.</summary>
    private string UnusedName(string name)
    {
        var used = GetAll().Select(document => document.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unused = name;
        for (var i = 2; used.Contains(unused); i++) unused = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return unused;
    }

    private int SelectedPages() => GetAll().Where(document => document.Selected).Sum(document => document.Pages);

    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

public sealed class AlreadySavedException(string name) : UserException($"This PDF is already saved as \"{name}\".");
