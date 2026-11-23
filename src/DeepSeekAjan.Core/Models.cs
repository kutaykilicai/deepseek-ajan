using System.Text.Json.Serialization;

namespace DeepSeekAjan.Core;

public sealed class ChatMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "user";
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("tool_calls")] public List<ToolCall>? ToolCalls { get; set; }
    [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }

    /// <summary>Saved locally for display only; never sent to the API.</summary>
    [JsonPropertyName("reasoning")] public string? Reasoning { get; set; }

    public static ChatMessage System(string text) => new() { Role = "system", Content = text };
    public static ChatMessage User(string text) => new() { Role = "user", Content = text };
    public static ChatMessage Tool(string id, string name, string text) => new() { Role = "tool", ToolCallId = id, Name = name, Content = text };
}

public sealed class ToolCall
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public ToolFunction Function { get; set; } = new();
}

public sealed class ToolFunction
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("arguments")] public string Arguments { get; set; } = "";
}

public sealed class Conversation
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonPropertyName("title")] public string Title { get; set; } = "Yeni sohbet";
    [JsonPropertyName("updated")] public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    [JsonPropertyName("messages")] public List<ChatMessage> Messages { get; set; } = new();
}

public sealed record ModelSettings(string BaseUrl, string Model, string ApiKey)
{
    public const string DefaultBaseUrl = "https://api.allmodels.io/oai";
    public const string DefaultModel = "deepseek/deepseek-v4.1-flash-abliterated";
}
