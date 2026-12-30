using System.Diagnostics;

namespace FastRag.Services.Agents;

/// <summary>Runs the four agents in order. An answer is returned only after Arbiter has checked it.</summary>
public sealed class AgentTeam(Sentry sentry, Scout scout, Scribe scribe, Arbiter arbiter)
{
    /// <param name="run">Filled in as the agents work.</param>
    /// <param name="onChange">Called after each change to <paramref name="run"/>, so the page can show it.</param>
    public async Task<Answer> AskAsync(string question, IReadOnlyList<PastQuestion> history, AgentRun run,
        Action? onChange = null, CancellationToken cancel = default)
    {
        var screened = await Work(run.Sentry, "Checking the question", () => sentry.ScreenAsync(question, history, cancel));
        if (screened.BlockedBecause is { } reason)
        {
            Finish(run.Sentry, "Blocked the question", [reason], flagged: true);
            return Stop(new Answer(AnswerStatus.Blocked, [], [], question, reason));
        }
        Finish(run.Sentry, screened.Text == question ? "The question is clear" : "Reworded the question", [$"Searching for: {screened.Text}"]);

        var steps = new List<string>();
        var findings = await Work(run.Scout, "Searching", () => scout.FindAsync(screened.Text, step =>
        {
            steps.Add(step);
            (run.Scout.Summary, run.Scout.Details) = ("Judging what was found", [.. steps]);
            onChange?.Invoke();
        }, cancel));
        if (findings.Passages.Count == 0)
        {
            Finish(run.Scout, "Found nothing to read", steps, flagged: true);
            return Stop(new Answer(AnswerStatus.NotFound, [], [], screened.Text));
        }
        Finish(run.Scout, $"Picked {Count(findings.Passages.Count, "passage")}", steps);

        var claims = await Work(run.Scribe, "Writing", () => scribe.WriteAsync(screened.Text, findings, cancel));
        if (claims.Count == 0)
        {
            Finish(run.Scribe, "The passages don't answer this", []);
            return Stop(new Answer(AnswerStatus.NotFound, [], [], screened.Text));
        }
        Finish(run.Scribe, $"Drafted {Count(claims.Count, "claim")}", []);

        var verdicts = new List<Verdict>();
        await Work(run.Arbiter, $"Checking claim 1 of {claims.Count}", async () =>
        {
            foreach (var claim in claims)
            {
                run.Arbiter.Summary = $"Checking claim {Math.Min(verdicts.Count + 1, claims.Count)} of {claims.Count}";
                onChange?.Invoke();
                if (claim.IsConclusion && verdicts.Any(earlier => earlier.IsConfirmed && claim.Repeats(earlier.Claim))) continue;
                if (claim.IsConclusion && verdicts.Count > 0 && !verdicts.Any(earlier => earlier.IsConfirmed))
                {
                    verdicts.Add(new Verdict(claim, "none of the facts it rests on could be confirmed"));
                    continue;
                }
                var verdict = await arbiter.CheckAsync(screened.Text, claim, FactsFor(claim), cancel);

                // The small models often name the wrong passage for a true claim, so the closest one gets a check too.
                if (!verdict.IsConfirmed && !claim.IsConclusion && Scribe.ClosestPassage(claim.Text, screened.Text, findings.Passages) is var closest && !claim.Sources.Contains(closest))
                {
                    var moved = claim.WithOnlySource(closest);
                    if (await arbiter.CheckAsync(screened.Text, moved, FactsFor(moved), cancel) is { IsConfirmed: true } second) verdict = second;
                }
                verdicts.Add(verdict);
            }
            return true;
        });

        var confirmed = verdicts.Where(verdict => verdict.IsConfirmed).Select(verdict => verdict.Claim).ToList();
        var workedOut = verdicts.Where(verdict => verdict.WorkedOut).Select(verdict => verdict.Claim).ToList();
        var removed = verdicts.Where(verdict => !verdict.IsConfirmed).ToList();
        Finish(run.Arbiter, $"Confirmed {confirmed.Count} of {Count(verdicts.Count, "claim")}",
            [.. workedOut.Select(claim => $"Worked out: \"{claim.Text}\""), .. removed.Select(verdict => $"Removed \"{verdict.Claim.Text}\" because {verdict.Problem}.")], flagged: removed.Count > 0);

        if (confirmed.Count == 0) return new Answer(AnswerStatus.NotFound, [], [], screened.Text, Removed: removed.Count);

        return new Answer(AnswerStatus.Answered, Join(confirmed.Except(workedOut)), [.. confirmed.SelectMany(claim => claim.Sources).Distinct()],
            screened.Text, Removed: removed.Count) { WorkedOut = Join(workedOut) };

        // What a conclusion may rest on: the claims that passed, and the lines Scout quoted from the pages the claim refers to.
        IReadOnlyList<string> FactsFor(Claim claim) =>
        [
            .. verdicts.Where(verdict => verdict.IsConfirmed).Select(verdict => verdict.Claim.Text),
            .. findings.Evidence.Where(evidence => evidence.Passage > 0 && claim.Sources.Contains(findings.Passages[evidence.Passage - 1])).Select(evidence => evidence.Line).Distinct(),
        ];

        static IReadOnlyList<AnswerPart> Join(IEnumerable<Claim> claims) =>
            [.. claims.SelectMany((claim, i) => i == 0 ? claim.Parts : [new AnswerPart(" "), .. claim.Parts])];

        async Task<T> Work<T>(AgentStep step, string summary, Func<Task<T>> work)
        {
            (step.State, step.Summary) = (AgentState.Working, summary);
            onChange?.Invoke();
            var watch = Stopwatch.StartNew();
            try
            {
                return await work();
            }
            catch
            {
                (step.State, step.Summary) = (AgentState.Flagged, "Stopped");
                Stop(null);
                throw;
            }
            finally
            {
                step.Time = watch.Elapsed;
            }
        }

        void Finish(AgentStep step, string summary, IReadOnlyList<string> details, bool flagged = false)
        {
            (step.State, step.Summary, step.Details) = (flagged ? AgentState.Flagged : AgentState.Done, summary, details);
            onChange?.Invoke();
        }

        Answer Stop(Answer? answer)
        {
            foreach (var step in run.Steps.Where(step => step.State == AgentState.Waiting))
                (step.State, step.Summary) = (AgentState.Skipped, "Not needed");
            onChange?.Invoke();
            return answer!;
        }
    }

    private static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";
}
