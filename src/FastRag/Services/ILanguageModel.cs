namespace FastRag.Services;

/// <summary>The two things FastRAG needs from a model runner. Tests replace it with a stand-in.</summary>
public interface ILanguageModel
{
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancel = default);

    /// <param name="jsonSchema">When given, the reply is JSON in this shape.</param>
    /// <param name="reading">Text to read before the instructions, oldest first. Calls that start with the same texts are
    /// much faster, because the model doesn't read them again.</param>
    Task<string> ReplyAsync(string instructions, string message, string? jsonSchema = null, IReadOnlyList<string>? reading = null, CancellationToken cancel = default);
}
