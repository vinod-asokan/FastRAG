namespace FastRag.Services;

public sealed record PageText(int Number, string Text);

public sealed record Passage(int Page, string Text);

public sealed record StoredPassage(long Id, long DocumentId, string FileName, int Page, string Text);

/// <param name="Reader">The version of the reader that prepared it. Zero means unfinished, or from the first version of FastRAG.</param>
public sealed record Document(long Id, string Name, int Pages, bool Selected, int Reader);

/// <summary>A piece of an answer: plain text, or a reference to one of the sources.</summary>
public sealed record AnswerPart(string Text, StoredPassage? Source = null);

/// <param name="Parts">What the pages state.</param>
/// <param name="Question">The question that was searched for, after Sentry's changes.</param>
/// <param name="BlockedBecause">Why Sentry blocked the question.</param>
/// <param name="Removed">How many claims Arbiter removed.</param>
public sealed record Answer(AnswerStatus Status, IReadOnlyList<AnswerPart> Parts, IReadOnlyList<StoredPassage> Sources,
    string Question, string? BlockedBecause = null, int Removed = 0)
{
    /// <summary>What the pages don't say themselves, but what follows from them. The user sees it apart from the rest.</summary>
    public IReadOnlyList<AnswerPart> WorkedOut { get; init; } = [];

    /// <summary>The answer without its references.</summary>
    public string Text => string.Concat([.. Parts.Select(part => part.Text), " ", .. WorkedOut.Select(part => part.Text)]).Replace(" .", ".").Trim();
}

public enum AnswerStatus
{
    Answered,
    NotFound,
    Blocked,
}

/// <summary>A problem whose message is written for the user and safe to show.</summary>
public class UserException(string message, Exception? cause = null) : Exception(message, cause);
