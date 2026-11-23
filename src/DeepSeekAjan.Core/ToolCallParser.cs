using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeepSeekAjan.Core;

/// <summary>Joins the streamed tool_calls deltas (OpenAI format) into whole calls.</summary>
public sealed class ToolCallAccumulator
{
    readonly SortedDictionary<int, ToolCall> _calls = new();

    public void Add(JsonElement toolCallsDelta)
    {
        foreach (var d in toolCallsDelta.EnumerateArray())
        {
            int index = d.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : _calls.Count;
            if (!_calls.TryGetValue(index, out var call)) _calls[index] = call = new ToolCall();
            if (d.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) call.Id = id.GetString()!;
            if (!d.TryGetProperty("function", out var f)) continue;
            if (f.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) call.Function.Name += n.GetString();
            if (f.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.String) call.Function.Arguments += a.GetString();
        }
    }

    public List<ToolCall> Build()
    {
        var list = _calls.Values.Where(c => c.Function.Name.Length > 0).ToList();
        foreach (var c in list)
        {
            if (string.IsNullOrEmpty(c.Id)) c.Id = "call_" + Guid.NewGuid().ToString("N")[..12];
            if (string.IsNullOrWhiteSpace(c.Function.Arguments)) c.Function.Arguments = "{}";
        }
        return list;
    }
}

/// <summary>
/// Fallback for when the model writes a tool call as text instead of using native tool_calls:
/// &lt;tool_call&gt;{"name": "...", "arguments": {...}}&lt;/tool_call&gt; or a ```tool_call fenced block.
/// </summary>
public static class FallbackToolCallParser
{
    static readonly Regex Block = new(@"<tool_call>\s*(\{.*?\})\s*</tool_call>|```tool_call\s*(\{.*?\})\s*```", RegexOptions.Singleline | RegexOptions.Compiled);

    public static (string Text, List<ToolCall> Calls) Parse(string content)
    {
        var calls = new List<ToolCall>();
        var text = Block.Replace(content, m =>
        {
            var json = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) return m.Value;
                var args = root.TryGetProperty("arguments", out var a)
                    ? (a.ValueKind == JsonValueKind.String ? a.GetString()! : a.GetRawText())
                    : "{}";
                calls.Add(new ToolCall { Id = "call_" + Guid.NewGuid().ToString("N")[..12], Function = new ToolFunction { Name = n.GetString()!, Arguments = args } });
                return "";
            }
            catch (JsonException) { return m.Value; }
        });
        return (text.Trim(), calls);
    }
}
