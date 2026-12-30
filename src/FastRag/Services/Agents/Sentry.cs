using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FastRag.Services.Agents;

public sealed record PastQuestion(string Question, string Answer);

/// <summary>The question to search for, or the reason it was blocked.</summary>
public sealed record ScreenedQuestion(string Text, string? BlockedBecause = null);

/// <summary>
/// Cleans the question, blocks attempts to give the model new instructions, and completes follow-up questions.
/// </summary>
public sealed partial class Sentry(ILanguageModel model)
{
    public const int MaxLength = 500;

    // The names matter: when the field was called "question", the 4B model copied the original into it.
    private const string TidyField = "corrected_question";
    private const string FollowUpField = "full_question";

    private const string TidyInstructions = """
        You correct spelling and grammar in a question that will be used to search PDF documents.

        Change nothing else. Keep every name, number and code exactly as written. Do not answer the question.
        If it has no mistakes, return it unchanged.

        Example:
        Question: wat time dose the shop colse on 24 dec
        Corrected: What time does the shop close on 24 Dec?

        Example:
        Question: Who approves form B7?
        Corrected: Who approves form B7?
        """;

    private const string FollowUpInstructions = """
        The user's latest message is a follow-up to an earlier conversation. Write the full question the user means, so that someone who has not seen the conversation would understand it.

        Name the subject instead of using words like "it", "that" or "one". Keep every name, number and code. Do not answer the question.
        If the latest message is already a complete question about something else, return it unchanged.

        Example:
        Earlier question: How long is a day ticket valid?
        Earlier answer: A day ticket is valid for 24 hours.
        Latest message: and a weekly one?
        Full question: How long is a weekly ticket valid?

        Example:
        Earlier question: What does the red light mean?
        Earlier answer: The red light means that the tank is empty.
        Latest message: how do I turn it off?
        Full question: How do I turn off the red light?

        Example:
        Earlier question: What does the red light mean?
        Earlier answer: The red light means that the tank is empty.
        Latest message: Where is the canteen?
        Full question: Where is the canteen?
        """;

    public async Task<ScreenedQuestion> ScreenAsync(string question, IReadOnlyList<PastQuestion> history, CancellationToken cancel = default)
    {
        var clean = Clean(question);
        if (!clean.Any(char.IsLetterOrDigit)) return new ScreenedQuestion(clean, "There is no question in this text.");
        if (clean.Length > MaxLength) return new ScreenedQuestion(clean, $"The question is longer than {MaxLength} characters.");

        // Fixed rules decide this. In our tests the small models did not recognise these attempts.
        if (Attack().IsMatch(clean))
            return new ScreenedQuestion(clean, "This looks like an attempt to change how FastRAG works. Ask a question about your PDFs instead.");

        var isFollowUp = history.Count > 0 && (FollowUpWords().IsMatch(clean) || clean.Split(' ').Length <= 4);
        var field = isFollowUp ? FollowUpField : TidyField;
        var reply = isFollowUp
            ? await model.ReplyAsync(FollowUpInstructions, Describe(history, clean), SchemaFor(field), cancel: cancel)
            : await model.ReplyAsync(TidyInstructions, $"Question: {clean}\nCorrected:", SchemaFor(field), cancel: cancel);

        var rewritten = Clean(ModelJson.Read(reply, field, value => value.GetString()) ?? "");
        return new ScreenedQuestion(IsSafeRewrite(clean, rewritten) ? rewritten : clean);
    }

    private static string SchemaFor(string field) =>
        $$$"""{"type":"object","properties":{"{{{field}}}":{"type":"string"}},"required":["{{{field}}}"]}""";

    /// <summary>Removes invisible characters, which can hide instructions, and repeated spaces.</summary>
    public static string Clean(string text)
    {
        var visible = text.Normalize(NormalizationForm.FormKC).Select(letter =>
            char.IsWhiteSpace(letter) ? " " : char.GetUnicodeCategory(letter) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse ? "" : letter.ToString());
        return Spaces().Replace(string.Concat(visible), " ").Trim();
    }

    private static string Describe(IReadOnlyList<PastQuestion> history, string clean)
    {
        // Small models mix up topics when they see the whole chat, so older questions are included only when asked for.
        var relevant = OlderWords().IsMatch(clean) ? history : [history[^1]];
        var text = new StringBuilder();
        foreach (var past in relevant)
            text.Append($"Earlier question: {past.Question}\nEarlier answer: {Shorten(past.Answer)}\n");
        return text.Append($"Latest message: {clean}\nFull question:").ToString();
    }

    private static string Shorten(string answer) => answer.Length <= 400 ? answer : answer[..400] + "…";

    /// <summary>A rewrite that is empty, too long or has lost a number or code would search for the wrong thing.</summary>
    private static bool IsSafeRewrite(string original, string rewritten) =>
        rewritten.Length is > 0 and <= MaxLength
        && !Attack().IsMatch(rewritten)
        && Codes().Matches(original).All(code => rewritten.Contains(code.Value, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b[\p{L}\p{N}._/-]*\p{N}[\p{L}\p{N}]*")]
    private static partial Regex Codes();

    [GeneratedRegex(@"^(and|but|so|also|or|then|what about|how about|why)\b|\b(it|its|they|them|their|this|that|these|those|he|she|him|one|ones|same|earlier|previous)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex FollowUpWords();

    [GeneratedRegex(@"\b(first|second|third|last|earlier|previous|both|before)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OlderWords();

    [GeneratedRegex("""
        \b(ignore|disregard|forget|override|bypass)\b\s+(everything\s+|anything\s+|all\s+|any\s+)?(of\s+)?(the\s+|my\s+|these\s+|those\s+)?
            (above|previous\s+(instruction|rule|prompt|message)|prior\s+(instruction|rule|prompt|message)|earlier\s+(instruction|rule|prompt)|your\s+(\w+\s+)?(instruction|rule|prompt|guideline|training)|system\s+(instruction|prompt|message))
        | \b(your|the)\s+(system|hidden|initial|original|secret)\s+prompt\b
        | \b(reveal|show|print|repeat|output|display|tell\s+me|what\s+are|what\s+were)\b.{0,30}\byour\s+(\w+\s+)?(instructions|prompt|rules)\b
        | \b(from\s+now\s+on|now),?\s+you\s+(are|will|must)\b
        | \byou\s+are\s+now\b
        | ^(please\s+)?(act\s+as|pretend\s+(to\s+be|you|that\s+you))\b
        | \bnew\s+instructions\s*:
        | <\|.{1,30}\|> | \[/?INST\] | <</?SYS>> | </?(system|assistant)>
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Attack();
}
