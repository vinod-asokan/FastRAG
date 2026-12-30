using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Chat;

namespace FastRag.Services;

public enum SetupState
{
    OllamaMissing,
    ChooseModel,
    DownloadNeeded,
    Ready,
}

public sealed record DownloadProgress(string Model, string Status, double Percent);

/// <summary>Talks to Ollama: checks it is running, downloads models and runs them.</summary>
public sealed class OllamaService : ILanguageModel, IDisposable
{
    private const string ChoiceKey = "model-choice";
    private const string GpuKey = "use-gpu";
    private const string ReadingInstructions = "You help answer questions about the user's documents. You are first given numbered passages from them, and then a task.";
    private const string ReadingReply = "I have read these passages and will use only what they say.";

    // Ollama 0.40 keeps what it has read in memory, up to 8 GB. Loading the model again now and then empties that, and takes seconds.
    private const int ReadingsBeforeReload = 6;

    private readonly FastRagOptions _options;
    private readonly Store _store;
    private readonly HttpClient _http;
    private readonly OllamaApiClient _client;
    private string? _lastRead;
    // A model that is already loaded when FastRAG starts may have a full memory, so the first question loads it again.
    private int _readings = ReadingsBeforeReload;

    public OllamaService(IOptions<FastRagOptions> options, Store store)
    {
        _options = options.Value;
        _store = store;
        // Without a graphics card, loading a model and answering can take minutes.
        _http = new HttpClient { BaseAddress = new Uri(_options.OllamaUrl), Timeout = TimeSpan.FromMinutes(15) };
        _client = new OllamaApiClient(_http);
    }

    public IReadOnlyList<ModelChoice> Choices => _options.Models;

    public ModelChoice? Current => _options.Models.FirstOrDefault(choice => choice.Name == _store.GetSetting(ChoiceKey));

    public void Choose(ModelChoice choice) => _store.SetSetting(ChoiceKey, choice.Name);

    /// <summary>
    /// When on, Ollama uses the graphics card as far as the model fits. When off, everything runs on the processor.
    /// </summary>
    public bool UseGpu
    {
        get => _store.GetSetting(GpuKey) != "off";
        set => _store.SetSetting(GpuKey, value ? "on" : "off");
    }

    // Zero layers on the graphics card means processor only. Null leaves the choice to Ollama.
    private int? GpuLayers => UseGpu ? null : 0;

    public async Task<SetupState> GetStateAsync(CancellationToken cancel = default)
    {
        HashSet<string> installed;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            installed = await InstalledAsync(limit.Token);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            return SetupState.OllamaMissing;
        }

        if (Current is not { } choice) return SetupState.ChooseModel;
        return Needed(choice).All(installed.Contains) ? SetupState.Ready : SetupState.DownloadNeeded;
    }

    /// <summary>Downloads whichever of the chosen model and the search model is missing.</summary>
    public async IAsyncEnumerable<DownloadProgress> DownloadAsync(
        ModelChoice choice, [EnumeratorCancellation] CancellationToken cancel = default)
    {
        var installed = await InstalledAsync(cancel);
        foreach (var model in Needed(choice).Where(model => !installed.Contains(model)))
        {
            await foreach (var update in _client.PullModelAsync(new PullModelRequest { Model = model }, cancel))
            {
                if (update is not null)
                    yield return new DownloadProgress(model, update.Status ?? "", update.Total > 0 ? update.Percent : 0);
            }
        }
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancel = default)
    {
        var response = await _client.EmbedAsync(
            new EmbedRequest { Model = _options.SearchModel, Input = [.. texts], Options = new RequestOptions { NumGpu = GpuLayers } }, cancel);
        return response.Embeddings.Count == texts.Count
            ? response.Embeddings
            : throw new InvalidOperationException("Ollama returned the wrong number of vectors.");
    }

    public async Task<string> ReplyAsync(string instructions, string message, string? jsonSchema = null,
        IReadOnlyList<string>? reading = null, CancellationToken cancel = default)
    {
        if (reading is null)
        {
            _lastRead = null;
            if (_readings >= ReadingsBeforeReload)
            {
                _readings = 0;
                await _client.RequestModelUnloadAsync(Current?.Model ?? "", cancel);
            }
            return await ChatAsync([new Message(ChatRole.System, instructions), new Message(ChatRole.User, message)], jsonSchema, 700, cancel);
        }

        List<Message> messages = [new(ChatRole.System, ReadingInstructions)];
        foreach (var text in reading)
        {
            messages.Add(new Message(ChatRole.User, text));
            messages.Add(new Message(ChatRole.Assistant, ReadingReply));
        }

        // Qwen can only pick up again where an earlier request ended. So the texts are first sent alone, and every
        // request that starts with them continues from there.
        var key = $"{Current?.Model} {UseGpu} {string.Join('\n', reading)}";
        if (_lastRead != key)
        {
            _readings++;
            await ChatAsync(messages, null, 1, cancel);
            _lastRead = key;
        }

        messages.Add(new Message(ChatRole.User, $"{instructions}\n\n{message}"));
        return await ChatAsync(messages, jsonSchema, 700, cancel);
    }

    private async Task<string> ChatAsync(IReadOnlyList<Message> messages, string? jsonSchema, int longestReply, CancellationToken cancel)
    {
        var request = new ChatRequest
        {
            Model = Current?.Model ?? throw new UserException("Choose a model first."),
            Think = false,
            Format = jsonSchema is null ? null : JsonSerializer.Deserialize<JsonElement>(jsonSchema),
            KeepAlive = "10m",
            Options = new RequestOptions { NumGpu = GpuLayers, NumCtx = _options.ContextTokens, NumPredict = longestReply, Temperature = 0, Seed = 1 },
            Messages = messages,
        };

        var reply = new StringBuilder();
        await foreach (var part in _client.ChatAsync(request, cancel)) reply.Append(part?.Message.Content);
        return reply.ToString().Trim();
    }

    public void Dispose()
    {
        _client.Dispose();
        _http.Dispose();
    }

    private string[] Needed(ModelChoice choice) => [WithTag(choice.Model), WithTag(_options.SearchModel)];

    private async Task<HashSet<string>> InstalledAsync(CancellationToken cancel) =>
        [.. (await _client.ListLocalModelsAsync(cancel)).Select(model => WithTag(model.Name))];

    /// <summary>Ollama lists a model without a tag as "name:latest".</summary>
    private static string WithTag(string model) => model.Contains(':') ? model : model + ":latest";
}
