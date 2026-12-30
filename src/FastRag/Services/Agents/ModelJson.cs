using System.Text.Json;

namespace FastRag.Services.Agents;

internal static class ModelJson
{
    /// <summary>Reads one value from a model's JSON reply, or returns the default if the reply is cut off or malformed.</summary>
    public static T? Read<T>(string reply, string name, Func<JsonElement, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(reply);
            return document.RootElement.TryGetProperty(name, out var value) ? read(value) : default;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return default;
        }
    }
}
