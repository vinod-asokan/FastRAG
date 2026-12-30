using System.Text.RegularExpressions;
using FastRag.Services;

namespace FastRag.Evaluation;

/// <param name="After">An earlier question in the same chat, for follow-ups.</param>
/// <param name="Answer">Patterns that must all appear in a correct answer. Empty when no answer should be given.</param>
/// <param name="Pages">The pages that state the answer, by file.</param>
internal sealed record Question(string Kind, [property: System.Text.Json.Serialization.JsonPropertyName("question")] string Text,
    string? After = null, string[]? Answer = null, Dictionary<string, int[]>? Pages = null)
{
    public Score Score(Answer given)
    {
        if (Answer is null)
        {
            var refused = given.Status != AnswerStatus.Answered;
            return new Score(refused, refused);
        }

        return new Score(
            given.Status == AnswerStatus.Answered && Answer.All(pattern => Regex.IsMatch(given.Text, pattern, RegexOptions.IgnoreCase)),
            given.Sources.Count > 0 && given.Sources.All(source => Pages!.TryGetValue(source.FileName, out var pages) && pages.Contains(source.Page)));
    }
}

/// <param name="Correct">The answer states the facts, or correctly says that there is none.</param>
/// <param name="References">Every reference is to a page that states the answer.</param>
internal sealed record Score(bool Correct, bool References)
{
    public bool Passed => Correct && References;
}

internal sealed record Result(Question Question, Answer Answer, Score Score, TimeSpan Time, IReadOnlyList<string> Removed, IReadOnlyList<string> Searches)
{
    /// <summary>The worst outcome: the user was shown an incorrect or incomplete answer.</summary>
    public bool Misled => Answer.Status == AnswerStatus.Answered && !Score.Correct;
}
