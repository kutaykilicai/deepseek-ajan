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

    [Theory]
    [InlineData("deepseek/deepseek-v4.1-flash-abliterated", false)]
    [InlineData("deepseek-chat", false)]
    [InlineData("openai/gpt-4o", true)]
    [InlineData("gpt-4.1", true)]
    [InlineData("qwen2.5-vl-72b", true)]
    [InlineData("llava", true)]
    [InlineData("claude-sonnet-4", true)]
    [InlineData("gemini-2.0-flash", true)]
    [InlineData("meta-llama/llama-3.3-70b", false)]
    public void Model_vision_detection(string model, bool expected) =>
        Assert.Equal(expected, ModelSettings.SupportsVision(model));

    [Fact]
    public void Request_body_sends_image_parts_for_vision_models()
    {
        var png = Path.Combine(Path.GetTempPath(), "dsa-test-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg=="));
        try
        {
            var s = new ModelSettings(ModelSettings.DefaultBaseUrl, "openai/gpt-4o", "k");
            var msg = ChatMessage.User("bak");
            msg.ImagePaths = new() { png };
            var body = JsonDocument.Parse(ChatClient.BuildBody(s, new[] { msg }, null, false)).RootElement;
            var content = body.GetProperty("messages")[0].GetProperty("content");
            Assert.Equal(JsonValueKind.Array, content.ValueKind);
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal("bak", content[0].GetProperty("text").GetString());
            Assert.Equal("image_url", content[1].GetProperty("type").GetString());
            var url = content[1].GetProperty("image_url").GetProperty("url").GetString();
            Assert.StartsWith("data:image/png;base64,", url);
            Assert.False(body.GetProperty("messages")[0].TryGetProperty("images", out _));
        }
        finally { File.Delete(png); }
    }

    [Fact]
    public void Request_body_keeps_string_content_for_text_models_even_with_images()
    {
        var s = new ModelSettings(ModelSettings.DefaultBaseUrl, ModelSettings.DefaultModel, "k");
        var msg = ChatMessage.User("bak\n\n[Ek dosya: C:\\x.png]");
        msg.ImagePaths = new() { @"C:\x.png" };
        var body = JsonDocument.Parse(ChatClient.BuildBody(s, new[] { msg }, null, false)).RootElement;
        var content = body.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal(JsonValueKind.String, content.ValueKind);
        Assert.Contains("x.png", content.GetString());
        Assert.False(body.GetProperty("messages")[0].TryGetProperty("images", out _));
    }
}
