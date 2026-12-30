namespace FastRag.Services.Agents;

public enum AgentState
{
    Waiting,
    Working,
    Done,

    /// <summary>The agent found a reason to stop the question or to remove part of the answer.</summary>
    Flagged,
    Skipped,
}

/// <summary>What one agent did for one question, as shown in the sidebar.</summary>
public sealed class AgentStep(string name, string role)
{
    public string Name { get; } = name;
    public string Role { get; } = role;
    public AgentState State { get; set; } = AgentState.Waiting;
    public string Summary { get; set; } = "";
    public IReadOnlyList<string> Details { get; set; } = [];
    public TimeSpan Time { get; set; }
}

/// <summary>The four agents' work on one question, in the order they run.</summary>
public sealed class AgentRun
{
    public AgentStep Sentry { get; } = new("Sentry", "Cleans up and screens your question");
    public AgentStep Scout { get; } = new("Scout", "Searches the ticked PDFs until it has enough");
    public AgentStep Scribe { get; } = new("Scribe", "Writes an answer from what Scout found");
    public AgentStep Arbiter { get; } = new("Arbiter", "Checks every claim against its page");

    public IReadOnlyList<AgentStep> Steps => [Sentry, Scout, Scribe, Arbiter];
}
