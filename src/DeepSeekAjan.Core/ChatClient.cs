using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeepSeekAjan.Core;

public sealed class StreamResult
{
    public string Content { get; set; } = "";
    public string Reasoning { get; set; } = "";
    public List<ToolCall> ToolCalls { get; set; } = new();
    public string? FinishReason { get; set; }
    public TimeSpan? TimeToFirstToken { get; set; }
}

/// <summary>Streaming client for an OpenAI-compatible /chat/completions endpoint.</summary>
public sealed class ChatClient
{
    static readonly HttpClient Http = CreateHttp();
    static readonly JsonSerializerOptions JsonOpts = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    readonly ModelSettings _settings;
    public ChatClient(ModelSettings settings) => _settings = settings;

    static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10), AutomaticDecompression = System.Net.DecompressionMethods.All };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        // The API sits behind a firewall that rejects requests with no User-Agent.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeepSeekAjan/1.0");
        return http;
    }

    /// <summary>Opens the TLS connection ahead of the first message so the first reply starts sooner.</summary>
    public async Task WarmUpAsync()
    {
        try { using var _ = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, _settings.BaseUrl.TrimEnd('/') + "/models"), HttpCompletionOption.ResponseHeadersRead); }
        catch { /* warm-up only */ }
    }

    public static string BuildBody(ModelSettings s, IEnumerable<ChatMessage> messages, JsonArray? tools, bool reasoning)
    {
        var msgs = new JsonArray();
        foreach (var m in messages)
        {
            var node = JsonSerializer.SerializeToNode(m, JsonOpts)!.AsObject();
            node.Remove("reasoning");
            node.Remove("images");
            if (m.ImagePaths is { Count: > 0 } paths && ModelSettings.SupportsVision(s.Model))
            {
                var parts = ImageContentParts(m.Content, paths);
                if (parts.Count > 0) node["content"] = parts;
                else if (m.Role == "assistant" && m.Content == null) node["content"] = "";
            }
            else if (m.Role == "assistant" && m.Content == null) node["content"] = "";
            msgs.Add(node);
        }
        var body = new JsonObject
        {
            ["model"] = s.Model,
            ["stream"] = true,
            ["messages"] = msgs,
            ["max_tokens"] = 8192,
            ["reasoning_effort"] = reasoning ? "medium" : "none",
        };
        if (tools != null) { body["tools"] = tools.DeepClone(); body["tool_choice"] = "auto"; }
        return body.ToJsonString();
    }

    public async Task<StreamResult> StreamAsync(IEnumerable<ChatMessage> messages, JsonArray? tools, bool reasoning,
        Action<string>? onContent, Action<string>? onReasoning, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, _settings.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(BuildBody(_settings, messages, tools, reasoning), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);
        req.Headers.Accept.ParseAdd("text/event-stream");

        var sw = Stopwatch.StartNew();
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync(ct);
            if (_settings.ApiKey.Length > 0) err = err.Replace(_settings.ApiKey, "***");
            throw new HttpRequestException($"API hatası {(int)resp.StatusCode}: {Shorten(err, 400)}");
        }

        var result = new StreamResult();
        var acc = new ToolCallAccumulator();
        var content = new StringBuilder();
        var reasoningText = new StringBuilder();
        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) != null)
        {
            if (!line.StartsWith("data:")) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.TryGetProperty("error", out var e)) throw new HttpRequestException("API hatası: " + Shorten(e.GetRawText(), 400));
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String) result.FinishReason = fr.GetString();
            if (!choice.TryGetProperty("delta", out var delta)) continue;
            result.TimeToFirstToken ??= sw.Elapsed;
            if (delta.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String)
            {
                reasoningText.Append(rc.GetString()); onReasoning?.Invoke(rc.GetString()!);
            }
            if (delta.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String && c.GetString()!.Length > 0)
            {
                content.Append(c.GetString()); onContent?.Invoke(c.GetString()!);
            }
            if (delta.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array) acc.Add(tc);
        }

        result.Content = content.ToString();
        result.Reasoning = reasoningText.ToString();
        result.ToolCalls = acc.Build();
        if (result.ToolCalls.Count == 0 && tools != null)
        {
            var (text, calls) = FallbackToolCallParser.Parse(result.Content);
            if (calls.Count > 0) { result.Content = text; result.ToolCalls = calls; }
        }
        return result;
    }

    internal static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    const int MaxImageBytes = 12_000_000;

    static JsonArray ImageContentParts(string? text, IReadOnlyList<string> paths)
    {
        var parts = new JsonArray();
        if (!string.IsNullOrEmpty(text))
            parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            var info = new FileInfo(path);
            if (info.Length == 0 || info.Length > MaxImageBytes) continue;
            var ext = info.Extension.ToLowerInvariant();
            var mime = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                _ => "image/png",
            };
            var url = "data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(path));
            parts.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = url },
            });
        }
        return parts;
    }
}
