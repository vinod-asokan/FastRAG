using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace FastRag.Services.Agents;

/// <param name="Passage">The number of the passage that contains the quote, or 0 if there is none.</param>
/// <param name="Line">The whole sentence or table row on the page that contains the quote.</param>
public sealed record Evidence(string Asked, string Quote, int Passage, string Line = "");

/// <summary>The passages Scout found, in one batch for each round. They are numbered from 1 across all batches.</summary>
/// <param name="Evidence">For each thing the question asks for, the words in the passages that state it, if Scout found them.</param>
public sealed record Findings(IReadOnlyList<IReadOnlyList<StoredPassage>> Batches, IReadOnlyList<Evidence> Evidence)
{
    public IReadOnlyList<StoredPassage> Passages { get; } = [.. Batches.SelectMany(batch => batch)];

    /// <summary>The batches as text for the model. A new round adds a text and leaves the earlier ones as they were.</summary>
    public IReadOnlyList<string> Texts
    {
        get
        {
            var number = 0;
            return [.. Batches.Select(batch =>
                "Passages:\n\n" + string.Join("\n\n", batch.Select(passage => $"[{++number}] From {passage.FileName}: {passage.Text}")))];
        }
    }
}

/// <summary>
/// Plans which facts a question needs, searches for each, judges whether the passages state them, and decides what to do
/// about anything missing: search again in other words, or open a whole page.
/// </summary>
public sealed partial class Scout(Store store, IVectorIndex index, ILanguageModel model, IOptions<FastRagOptions> options)
{
    private const int CandidatesPerSearch = 20;

    /// <summary>The best few of each search are always kept, however the other search ranks them.</summary>
    private const int KeptFromEachSearch = 3;

    /// <summary>Later searches add fewer passages. The small models lose track when they are given many.</summary>
    private const int AddedPerRound = 4;

    /// <summary>How many passages each planned fact adds. One long PDF can't crowd out the others this way.</summary>
    private const int KeptPerFact = 2;

    private const int MostFacts = 4;

    private const string PlanSchema = """
        {"type":"object","properties":{"facts":{"type":"array","minItems":1,"maxItems":4,"items":{"type":"string","maxLength":100}}},"required":["facts"]}
        """;

    private const string PlanInstructions = """
        You plan how to look up the answer to a question in the user's documents. List the facts to look up, each as a short search in words a document would use. Do not answer the question.

        - A question that asks for one stated fact needs one search.
        - A question that compares things or asks about several things needs one search for each thing. Name the thing in each search.
        - A question about the user's own case needs the general rule, so leave out the user's own numbers.
        - Never list more than 4.

        Example:
        Question: When does the pool open?
        {"facts": ["pool opening time"]}

        Example:
        Question: I am 15. Can I rent a kayak and a tent?
        {"facts": ["minimum age to rent a kayak", "minimum age to rent a tent"]}

        Example:
        Question: How do gold, silver and basic membership differ in price?
        {"facts": ["gold membership price", "silver membership price", "basic membership price"]}
        """;

    // The fields that only a missing item needs are optional, because the small models write slowly without a GPU.
    private const string Schema = """
        {"type":"object","properties":{"items":{"type":"array","minItems":1,"maxItems":4,"items":{"type":"object","properties":{
        "asked":{"type":"string","maxLength":120},
        "quote":{"type":"string","maxLength":160},
        "passage":{"type":"integer"},
        "action":{"type":"string","enum":["search","open_page"]},
        "query":{"type":"string","maxLength":120},
        "page_of":{"type":"integer"}},
        "required":["asked","quote","passage"]}}},"required":["items"]}
        """;

    // Asked directly whether the passages were enough, the 2B model said yes to almost anything. Having to quote the evidence makes it look.
    private const string Instructions = """
        Task: check whether the passages answer a question, and decide what to do about anything missing. Do not write the answer.

        Give one item for each fact to find, in the same order. For each item, copy the few words that state it into "quote" and give the passage's number. A passage about the same subject that does not state it does not count. If no passage states it, write "none" as the quote and 0 as the passage, and choose an action:
        - "search": look for it elsewhere. Write a short search in "query", in words the document would use.
        - "open_page": a passage breaks off just before it. Give that passage's number in "page_of" to read its whole page.

        Example, when passage 2 says when the pool opens:
        Question: When does the pool open?
        Facts to find: opening time of the pool
        {"items": [{"asked": "opening time of the pool", "quote": "opens at 7", "passage": 2}]}

        Example, when passage 1 gives the price of the pool and no passage gives its phone number:
        Question: How much is the pool and what is its phone number?
        Facts to find: price of the pool; phone number of the pool
        {"items": [{"asked": "price of the pool", "quote": "Swimming costs 4 pounds", "passage": 1}, {"asked": "phone number of the pool", "quote": "none", "passage": 0, "action": "search", "query": "pool telephone contact"}]}
        """;

    /// <param name="onStep">Told about each step as it is taken.</param>
    public async Task<Findings> FindAsync(string question, Action<string>? onStep = null, CancellationToken cancel = default)
    {
        var facts = await PlanAsync(question, cancel);
        var found = (await SearchAsync(question, facts.Count > 1 ? KeptFromEachSearch : options.Value.PassagesPerQuestion, cancel)).ToList();
        onStep?.Invoke($"Searched for the question: {Describe(found)}");
        if (found.Count == 0) return new Findings([], []);

        var searches = new List<string> { question };
        if (facts.Count > 1)
        {
            foreach (var fact in facts)
            {
                searches.Add(fact);
                var best = (await SearchAsync(fact, KeptPerFact, cancel)).Where(passage => found.All(other => other.Id != passage.Id)).ToList();
                found.AddRange(best);
                onStep?.Invoke($"Searched for \"{fact}\": {Describe(best)}");
            }
        }
        var batches = new List<IReadOnlyList<StoredPassage>> { found };
        var openedPages = new HashSet<(long, int)>();
        IReadOnlyList<Item> items = [];
        for (var round = 1; round < options.Value.SearchRounds; round++)
        {
            items = await JudgeAsync(question, facts, new Findings(batches, []), cancel);
            var missing = items.Where(item => !item.IsFound).ToList();
            if (missing.Count == 0)
            {
                // An unreadable reply also ends the search. Scribe and Arbiter still check what the passages say.
                onStep?.Invoke(items.Count == 0 ? "Couldn't judge the passages" : $"Has enough: \"{string.Join("\", \"", items.Select(item => item.Evidence.Quote))}\"");
                break;
            }

            var added = new List<StoredPassage>();
            foreach (var item in missing)
            {
                IReadOnlyList<StoredPassage> candidates;
                string step;
                if (item.PageOf is { } source && openedPages.Add((source.DocumentId, source.Page)))
                {
                    candidates = store.GetPage(source.DocumentId, source.Page);
                    step = $"Opened {source.FileName}, p. {source.Page}";
                }
                else if (!searches.Contains(item.Query, StringComparer.OrdinalIgnoreCase))
                {
                    searches.Add(item.Query);
                    candidates = await SearchAsync(item.Query, options.Value.PassagesPerQuestion, cancel);
                    step = $"Searched for \"{item.Query}\"";
                }
                else continue;

                var fresh = candidates.Where(passage => IsNew(passage) && !added.Contains(passage)).Take(AddedPerRound).ToList();
                added.AddRange(fresh);
                onStep?.Invoke($"Missing: {item.Evidence.Asked}. {step}: {Describe(fresh)}");
            }

            // Without anything new to read, another round would only repeat this one.
            if (added.Count == 0) break;
            batches.Add(added);
        }
        return new Findings(batches, [.. items.Select(item => item.Evidence)]);

        bool IsNew(StoredPassage passage) => batches.All(batch => batch.All(other => other.Id != passage.Id));
    }

    /// <summary>
    /// Finds passages by words and by meaning. Words find exact names and numbers, and meaning finds other phrasings.
    /// </summary>
    public async Task<IReadOnlyList<StoredPassage>> SearchAsync(string query, int limit, CancellationToken cancel = default)
    {
        var selected = store.GetDocuments().Where(document => document.Selected).Select(document => document.Id).ToList();
        var vector = (await model.EmbedAsync(["search_query: " + query], cancel))[0];
        IReadOnlyList<long>[] rankings =
        [
            await index.SearchAsync(vector, selected, CandidatesPerSearch, cancel),
            store.SearchByWords(query, CandidatesPerSearch),
        ];

        // Reciprocal rank fusion: a passage scores by its position in each list, so the two scales never need matching.
        var scores = new Dictionary<long, double>();
        foreach (var ranking in rankings)
            for (var rank = 0; rank < ranking.Count; rank++)
                scores[ranking[rank]] = scores.GetValueOrDefault(ranking[rank]) + 1.0 / (60 + rank + 1);

        // Fusion favours passages that are average in both lists over one that is near the top of a single list.
        var kept = rankings.SelectMany(ranking => ranking.Take(KeptFromEachSearch)).ToHashSet();
        var best = scores.OrderByDescending(item => kept.Contains(item.Key)).ThenByDescending(item => item.Value)
            .Take(limit).OrderByDescending(item => item.Value).Select(item => item.Key);

        // Best page first, but in reading order within a page, so that a list split across passages stays in sequence.
        return [.. store.GetPassages([.. best]).GroupBy(passage => (passage.DocumentId, passage.Page)).SelectMany(page => page.OrderBy(passage => passage.Id))];
    }

    /// <summary>One thing the question asks for, and what to do if it is missing.</summary>
    /// <param name="Query">What to search for.</param>
    /// <param name="PageOf">The passage whose whole page to open instead of searching.</param>
    private sealed record Item(Evidence Evidence, string Query, StoredPassage? PageOf)
    {
        public bool IsFound => Evidence.Passage > 0;
    }

    /// <summary>The facts to look up. An unreadable plan means looking for the question itself.</summary>
    private async Task<IReadOnlyList<string>> PlanAsync(string question, CancellationToken cancel)
    {
        var reply = await model.ReplyAsync(PlanInstructions, $"Question: {question}", PlanSchema, cancel: cancel);
        var facts = (ModelJson.Read<IReadOnlyList<string>>(reply, "facts", items => [.. items.EnumerateArray().Select(item => Sentry.Clean(item.GetString() ?? ""))]) ?? [])
            .Where(fact => fact.Any(char.IsLetterOrDigit))
            // "Rule for level 90" and "rule for level 100" are the same rule, so one search is enough.
            .DistinctBy(fact => Digits().Replace(fact.ToLowerInvariant(), "#")).Take(MostFacts).ToList();
        return facts.Count > 0 ? facts : [question];
    }

    private async Task<IReadOnlyList<Item>> JudgeAsync(string question, IReadOnlyList<string> facts, Findings findings, CancellationToken cancel)
    {
        var reply = await model.ReplyAsync(Instructions, $"Question: {question}\nFacts to find: {string.Join("; ", facts)}", Schema, findings.Texts, cancel);
        return ModelJson.Read<IReadOnlyList<Item>>(reply, "items", items => [.. items.EnumerateArray().Select(Read)]) ?? [];

        Item Read(JsonElement item)
        {
            var asked = Text("asked").TrimEnd('.', '?');
            var quote = Text("quote");
            var query = Text("query");
            var passage = FindQuote(quote, findings.Passages, preferred: PassageAt("passage"));
            var line = passage > 0 ? FindLine(quote, findings.Passages[passage - 1].Text) : "";
            return new Item(new Evidence(asked, quote, passage, line), query.Length > 0 ? query : asked,
                Text("action") == "open_page" ? PassageAt("page_of") : null);

            string Text(string name) => item.TryGetProperty(name, out var value) ? Sentry.Clean(value.GetString() ?? "") : "";

            StoredPassage? PassageAt(string name) => item.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
                ? findings.Passages.ElementAtOrDefault(number - 1) : null;
        }
    }

    /// <summary>The number of the passage with these words, or 0. The model's own number is often wrong, and sometimes the quote is invented.</summary>
    private static int FindQuote(string quote, IReadOnlyList<StoredPassage> passages, StoredPassage? preferred)
    {
        var words = Normalize(quote);
        if (words == "  " || words == " none ") return 0;
        return Enumerable.Range(1, passages.Count).Where(number => Normalize(passages[number - 1].Text).Contains(words))
            .OrderByDescending(number => passages[number - 1] == preferred).FirstOrDefault();
    }

    /// <summary>
    /// The sentence or table row around a quote. "Lv 55+" alone doesn't say what it is about, and the whole row does.
    /// </summary>
    private static string FindLine(string quote, string passage)
    {
        const int longestLine = 400;
        var words = Normalize(quote);
        return LineEnd().Split(passage).FirstOrDefault(line => line.Length <= longestLine && Normalize(line).Contains(words))?.Trim() ?? quote;
    }

    private static string Normalize(string text) => $" {string.Join(' ', Word().Matches(text.ToLowerInvariant()).Select(match => match.Value))} ";

    [GeneratedRegex(@"\n|(?<=[.!?])(?<!\b(?i:lv|no|vs|dr|mr|mrs|st|pp?|min|max|approx|req)\.)\s+(?=[""'(]?[A-Z0-9])")]
    private static partial Regex LineEnd();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    private static string Describe(IReadOnlyList<StoredPassage> passages) => passages.Count == 0 ? "nothing new" : string.Join("; ",
        passages.GroupBy(passage => passage.FileName).Select(file => $"{file.Key}, p. {string.Join(", ", file.Select(passage => passage.Page).Distinct().Order())}"));
}
