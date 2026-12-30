namespace FastRag.Services;

/// <summary>Settings from the "FastRag" section of appsettings.json.</summary>
public sealed class FastRagOptions
{
    public string OllamaUrl { get; set; } = "http://localhost:11434";

    /// <summary>A Qdrant program to use instead of the one FastRAG downloads. Needed on anything but 64-bit Windows.</summary>
    public string QdrantPath { get; set; } = "";

    /// <summary>Where PDFs and the database are kept. Empty means %LOCALAPPDATA%\FastRAG.</summary>
    public string DataFolder { get; set; } = "";

    public int MaxPages { get; set; } = 500;
    public int MaxFileMegabytes { get; set; } = 100;
    public int QuestionsPerChat { get; set; } = 4;
    public int PassagesPerQuestion { get; set; } = 6;

    /// <summary>How many times Scout may search for one question, counting the first search.</summary>
    public int SearchRounds { get; set; } = 3;

    public int ContextTokens { get; set; } = 8192;
    public string SearchModel { get; set; } = "nomic-embed-text";
    public List<ModelChoice> Models { get; set; } = [];

    public string ResolveDataFolder() => string.IsNullOrWhiteSpace(DataFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastRAG")
        : Path.GetFullPath(DataFolder);
}

public sealed class ModelChoice
{
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public string Download { get; set; } = "";
    public string MeantFor { get; set; } = "";
}
