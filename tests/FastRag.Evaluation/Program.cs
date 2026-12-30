// Asks every question in questions.json with real models and scores the answers.
// Usage: FastRag.Evaluation [Low|Normal] [gpu|cpu] [folder]. Without a model or processor it tests every combination.
// A folder with PDFs and a questions.json in the same format replaces the samples.

using System.Diagnostics;
using System.Text.Json;
using FastRag.Evaluation;
using FastRag.Services;
using FastRag.Services.Agents;
using FastRag.Services.Reading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

var here = AppContext.BaseDirectory;
var settings = new FastRagOptions();
new ConfigurationBuilder().AddJsonFile(Path.Combine(here, "appsettings.json")).AddEnvironmentVariables().Build().GetSection("FastRag").Bind(settings);

// A separate folder keeps the test away from the user's own PDFs and settings.
var folder = Directory.CreateTempSubdirectory("fastrag-evaluation-").FullName;
settings.DataFolder = folder;
var options = Options.Create(settings);

var own = args.FirstOrDefault(Directory.Exists);
var questions = JsonSerializer.Deserialize<Question[]>(File.ReadAllText(Path.Combine(own ?? here, "questions.json")), JsonSerializerOptions.Web)!;
var models = settings.Models.Where(choice => Chosen(choice.Name, settings.Models.Select(model => model.Name))).ToList();
var processors = new[] { "gpu", "cpu" }.Where(name => Chosen(name, ["gpu", "cpu"])).ToList();

var store = new Store(Path.Combine(folder, "fastrag.db"));
using var ollama = new OllamaService(options, store);
using var qdrant = new QdrantServer(options, NullLogger<QdrantServer>.Instance);
using var ocr = new PageOcr();
var index = new QdrantIndex(qdrant, options);
var documents = new DocumentService(store, index, ollama, ocr, options);
var agents = new AgentTeam(new Sentry(ollama), new Scout(store, index, ollama, options), new Scribe(ollama), new Arbiter(ollama));
var runs = new List<Run>();
var path = Path.GetFullPath(Path.Combine("results", $"{DateTime.Now:yyyy-MM-dd-HHmm}.md"));

try
{
    if (await ollama.GetStateAsync() == SetupState.OllamaMissing)
    {
        Console.Error.WriteLine("Ollama isn't running. Start it and try again.");
        return 1;
    }

    if (!qdrant.IsInstalled) Console.WriteLine("Downloading Qdrant...");
    await foreach (var _ in qdrant.DownloadAsync()) { }

    foreach (var model in models)
    {
        Console.WriteLine($"Checking that {model.Model} is downloaded...");
        await foreach (var update in ollama.DownloadAsync(model))
            if (!Console.IsOutputRedirected) Console.Write($"\r{update.Model}: {update.Percent:0}%   ");
        Console.WriteLine();
    }

    foreach (var file in Directory.GetFiles(own ?? Path.Combine(here, "samples"), "*.pdf", SearchOption.AllDirectories).Order())
        await documents.AddAsync(Path.GetFileName(file), await File.ReadAllBytesAsync(file));

    foreach (var processor in processors)
        foreach (var model in models)
        {
            ollama.Choose(model);
            ollama.UseGpu = processor == "gpu";
            Console.WriteLine($"\n{model.Name} ({model.Model}), {(processor == "gpu" ? "GPU on" : "GPU off")}");

            // The first question loads the model, which would distort the times.
            await agents.AskAsync("What is this about?", [], new AgentRun());

            var results = new List<Result>();
            foreach (var question in questions)
            {
                List<PastQuestion> history = [];
                if (question.After is { } earlier)
                {
                    var first = await agents.AskAsync(earlier, [], new AgentRun());
                    history.Add(new PastQuestion(first.Question, first.Status == AnswerStatus.Answered ? first.Text : "Not found in the documents."));
                }

                var agentRun = new AgentRun();
                var watch = Stopwatch.StartNew();
                var answer = await agents.AskAsync(question.Text, history, agentRun);
                var result = new Result(question, answer, question.Score(answer), watch.Elapsed, agentRun.Arbiter.Details, agentRun.Scout.Details);
                results.Add(result);
                Console.WriteLine($"  {(result.Score.Passed ? "pass" : "FAIL")} {watch.Elapsed.TotalSeconds,5:0.0} s  {question.Text}");
            }
            runs.Add(new Run(model, processor == "gpu", results));
            SaveReport();
        }
}
finally
{
    // It keeps files open in the folder that is deleted next.
    qdrant.Dispose();
    SqliteConnection.ClearAllPools();
    Directory.Delete(folder, recursive: true);
}

Console.WriteLine($"\nResults saved to {path}");
return 0;

// Saved after each model, so that a test that is stopped keeps what it has.
void SaveReport()
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, Report.Write(runs, store.GetDocuments()));
}

bool Chosen(string name, IEnumerable<string> group) =>
    args.Contains(name, StringComparer.OrdinalIgnoreCase) || !group.Any(item => args.Contains(item, StringComparer.OrdinalIgnoreCase));
