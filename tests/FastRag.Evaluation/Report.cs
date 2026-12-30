using System.Runtime.InteropServices;
using System.Text;
using FastRag.Services;

namespace FastRag.Evaluation;

internal sealed record Run(ModelChoice Model, bool Gpu, IReadOnlyList<Result> Results);

internal static class Report
{
    public static string Write(IReadOnlyList<Run> runs, IReadOnlyList<Document> documents)
    {
        var total = runs[0].Results.Count;
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024.0 / 1024 / 1024;
        var text = new StringBuilder($"""
            # FastRAG test results

            {DateTime.Now:d MMMM yyyy, HH:mm}. {total} questions over {documents.Count} PDFs ({documents.Sum(document => document.Pages)} pages), on {RuntimeInformation.OSDescription} with {Environment.ProcessorCount} processor threads and {memory:0} GB of RAM.

            "Passed" means that the answer was correct and every reference was to a page that states it. For questions without an answer in the PDFs, it means that the app gave none. "GPU on" lets Ollama use a graphics card if there is one.

            | Model | GPU | Passed | Answer correct | References correct | Wrong or incomplete answer shown | Claims removed | Typical time | Longest time |
            |---|---|---|---|---|---|---|---|---|

            """);

        foreach (var run in runs)
        {
            var times = run.Results.Select(result => result.Time.TotalSeconds).Order().ToList();
            text.AppendLine($"| {run.Model.Name} ({run.Model.Model}) | {(run.Gpu ? "on" : "off")} " +
                $"| {run.Results.Count(result => result.Score.Passed)} of {total} | {run.Results.Count(result => result.Score.Correct)} " +
                $"| {run.Results.Count(result => result.Score.References)} | {run.Results.Count(result => result.Misled)} | {run.Results.Sum(result => result.Answer.Removed)} " +
                $"| {times[times.Count / 2]:0.0} s | {times[^1]:0.0} s |");
        }

        foreach (var run in runs)
        {
            text.AppendLine($"\n## {run.Model.Name}, GPU {(run.Gpu ? "on" : "off")}\n");
            foreach (var kind in run.Results.GroupBy(result => result.Question.Kind))
                text.AppendLine($"- {kind.Key}: {kind.Count(result => result.Score.Passed)} of {kind.Count()} passed");
            text.AppendLine();

            foreach (var result in run.Results)
            {
                var pages = string.Join(", ", result.Answer.Sources.Select(source => $"{source.FileName} p. {source.Page}").Distinct());
                text.AppendLine($"- **{(result.Score.Passed ? "Pass" : "Fail")}**, {result.Time.TotalSeconds:0.0} s: {result.Question.Text}");
                if (result.Question.After is { } earlier) text.AppendLine($"  - Asked after: {earlier}");
                if (result.Answer.Question != result.Question.Text) text.AppendLine($"  - Searched for: {result.Answer.Question}");
                text.AppendLine($"  - {(result.Answer.Status == AnswerStatus.Answered ? $"{result.Answer.Text} ({pages})" : result.Answer.Status == AnswerStatus.Blocked ? "Blocked" : "Not found")}");
                foreach (var search in result.Searches.Skip(1)) text.AppendLine($"  - Scout: {search}");
                foreach (var removed in result.Removed) text.AppendLine($"  - {removed}");
            }
        }
        return text.ToString();
    }
}
