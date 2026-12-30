using System.Text.Json;
using System.Text.RegularExpressions;
using FastRag.Services;
using FastRag.Services.Reading;

namespace FastRag.Tests;

/// <summary>Stands in for Ollama. Texts that share words get similar vectors, and the replies are fixed by the test.</summary>
internal sealed class FakeModel : ILanguageModel
{
    public string Draft { get; set; } = "NOT_FOUND";

    /// <summary>What Scribe writes when it is asked to look again at Scout's quotes. Null means the same as before.</summary>
    public string? SecondDraft { get; set; }

    /// <summary>Sentry's rewrite of the question. Null means that the model's reply is unreadable.</summary>
    public string? Rewrite { get; set; }

    /// <summary>Claims containing any of these are judged unsupported.</summary>
    public string[] Unsupported { get; set; } = [];

    /// <summary>Claims containing any of these are judged to follow from the page.</summary>
    public string[] WorkedOut { get; set; } = [];

    /// <summary>The facts that Scout plans to look up. Null means that the model's reply is unreadable.</summary>
    public string[]? Plan { get; set; }

    /// <summary>Scout's decisions, one for each time it is asked. After the last one it decides to answer.</summary>
    public Queue<string> Decisions { get; } = [];

    public List<string> Messages { get; } = [];

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancel = default) =>
        Task.FromResult<IReadOnlyList<float[]>>([.. texts.Select(Vector)]);

    public Task<string> ReplyAsync(string instructions, string message, string? jsonSchema = null,
        IReadOnlyList<string>? reading = null, CancellationToken cancel = default)
    {
        Messages.Add(string.Join('\n', [.. reading ?? [], message]));
        return Task.FromResult(jsonSchema switch
        {
            null when SecondDraft is not null && message.Contains("These words may answer it") => SecondDraft,
            null => Draft,
            _ when jsonSchema.Contains("open_page") => Decisions.TryDequeue(out var decision) ? decision
                : """{"items":[{"asked":"it","quote":"the","passage":1}]}""",
            _ when jsonSchema.Contains("facts") => Plan is null ? "{" : JsonSerializer.Serialize(new { facts = Plan }),
            _ when jsonSchema.Contains("agrees") =>
                JsonSerializer.Serialize(new { rule = "x", applied = "x", agrees = WorkedOut.Any(message.Split("Conclusion: ")[1].Contains) }),
            _ when jsonSchema.Contains("supported") =>
                JsonSerializer.Serialize(new { supported = !Unsupported.Any(message.Split("Claim: ")[1].Contains) }),
            _ => Rewrite is null ? "{\"quest" : JsonSerializer.Serialize(new { corrected_question = Rewrite, full_question = Rewrite }),
        });
    }

    private static float[] Vector(string text)
    {
        var vector = new float[512];
        foreach (Match word in Regex.Matches(text.ToLowerInvariant(), @"\w{4,}"))
            vector[word.Value.Aggregate(17, (hash, letter) => (hash * 31 + letter) & 0xFFFFFF) % vector.Length]++;
        return vector;
    }
}

/// <summary>Stands in for Qdrant by comparing the question with every vector.</summary>
internal sealed class FakeIndex : IVectorIndex
{
    private readonly Dictionary<long, List<(long Id, float[] Vector)>> _documents = [];

    public Task ReplaceAsync(long documentId, IReadOnlyList<long> passageIds, IReadOnlyList<float[]> vectors, CancellationToken cancel = default)
    {
        _documents[documentId] = [.. passageIds.Zip(vectors)];
        return Task.CompletedTask;
    }

    public Task DeleteAsync(long documentId, CancellationToken cancel = default)
    {
        _documents.Remove(documentId);
        return Task.CompletedTask;
    }

    public Task<int> CountAsync(long documentId, CancellationToken cancel = default) =>
        Task.FromResult(_documents.TryGetValue(documentId, out var points) ? points.Count : 0);

    public Task<IReadOnlyList<long>> SearchAsync(float[] question, IReadOnlyList<long> documentIds, int limit, CancellationToken cancel = default) =>
        Task.FromResult<IReadOnlyList<long>>([.. documentIds.Where(_documents.ContainsKey).SelectMany(id => _documents[id])
            .OrderByDescending(point => point.Vector.Zip(question, (a, b) => a * b).Sum() / Math.Max(1e-6, Math.Sqrt(point.Vector.Sum(a => a * a))))
            .Take(limit).Select(point => point.Id)]);
}

/// <summary>Stands in for text recognition and records which pages were sent to it.</summary>
internal sealed class FakeOcr : IPageOcr
{
    public IReadOnlyList<TextBox> Boxes { get; set; } = [];
    public List<int> Pages { get; } = [];

    public IReadOnlyList<TextBox> Read(byte[] pdf, int pageNumber, IReadOnlyList<Area>? areas = null)
    {
        Pages.Add(pageNumber);
        return Boxes;
    }
}
