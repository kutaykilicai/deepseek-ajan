using System.Text.Json;
using DeepSeekAjan.Core;

namespace DeepSeekAjan.Tests;

public class ParserTests
{
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Accumulator_joins_streamed_argument_fragments()
    {
        // Same shape the real API streamed in the capability test.
        var acc = new ToolCallAccumulator();
        acc.Add(J("""[{"id":"call_1","type":"function","index":0,"function":{"name":"read_file"}}]"""));
        acc.Add(J("""[{"index":0,"function":{"arguments":"{\"path\": \""}}]"""));
        acc.Add(J("""[{"index":0,"function":{"arguments":"C:\\\\notes.txt\"}"}}]"""));
        var calls = acc.Build();
        Assert.Single(calls);
        Assert.Equal("call_1", calls[0].Id);
        Assert.Equal("read_file", calls[0].Function.Name);
        Assert.Equal(@"C:\notes.txt", JsonDocument.Parse(calls[0].Function.Arguments).RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Accumulator_keeps_parallel_calls_apart_and_fills_missing_ids()
    {
        var acc = new ToolCallAccumulator();
        acc.Add(J("""[{"index":1,"function":{"name":"read_file","arguments":"{\"path\":\"b\"}"}}]"""));
        acc.Add(J("""[{"index":0,"id":"a","function":{"name":"web_search","arguments":""}}]"""));
        var calls = acc.Build();
        Assert.Equal(new[] { "web_search", "read_file" }, calls.Select(c => c.Function.Name));
        Assert.Equal("{}", calls[0].Function.Arguments);
        Assert.StartsWith("call_", calls[1].Id);
    }

    [Fact]
    public void Fallback_parses_tag_and_fence_forms_and_strips_them()
    {
        var text = "Bakıyorum.\n<tool_call>{\"name\":\"list_dir\",\"arguments\":{\"path\":\"C:\\\\\"}}</tool_call>\n```tool_call\n{\"name\":\"web_search\",\"arguments\":\"{\\\"query\\\":\\\"x\\\"}\"}\n```";
        var (rest, calls) = FallbackToolCallParser.Parse(text);
        Assert.Equal("Bakıyorum.", rest);
        Assert.Equal(2, calls.Count);
        Assert.Equal("list_dir", calls[0].Function.Name);
        Assert.Equal(@"C:\", JsonDocument.Parse(calls[0].Function.Arguments).RootElement.GetProperty("path").GetString());
        Assert.Equal("""{"query":"x"}""", calls[1].Function.Arguments);
    }

    [Fact]
    public void Fallback_leaves_plain_text_and_broken_json_alone()
    {
        Assert.Empty(FallbackToolCallParser.Parse("Merhaba **dünya**").Calls);
        var (rest, calls) = FallbackToolCallParser.Parse("<tool_call>{bozuk}</tool_call>");
        Assert.Empty(calls);
        Assert.Contains("bozuk", rest);
    }

    [Fact]
    public void Request_body_has_tools_and_no_local_fields()
    {
        var s = new ModelSettings(ModelSettings.DefaultBaseUrl, ModelSettings.DefaultModel, "k");
        var msgs = new[] { ChatMessage.User("hi"), new ChatMessage { Role = "assistant", Reasoning = "düşünce", ToolCalls = new() { new ToolCall { Id = "1", Function = new() { Name = "x", Arguments = "{}" } } } } };
        var body = JsonDocument.Parse(ChatClient.BuildBody(s, msgs, Tools.Definitions(), false)).RootElement;
        Assert.Equal("auto", body.GetProperty("tool_choice").GetString());
        Assert.Equal(8, body.GetProperty("tools").GetArrayLength());
        Assert.Equal("none", body.GetProperty("reasoning_effort").GetString());
        var assistant = body.GetProperty("messages")[1];
        Assert.False(assistant.TryGetProperty("reasoning", out _));
        Assert.Equal("", assistant.GetProperty("content").GetString());
    }
}
