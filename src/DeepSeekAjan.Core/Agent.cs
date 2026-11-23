using System.Text.Json.Nodes;

namespace DeepSeekAjan.Core;

/// <summary>What the UI hears while the agent runs.</summary>
public interface IAgentEvents
{
    void OnAssistantStart();
    void OnContent(string delta);
    void OnReasoning(string delta);
    void OnToolStart(ToolCall call);
    void OnToolEnd(ToolCall call, string result);
}

/// <summary>The chat loop: stream a reply, run the tools it asks for, repeat until it answers.</summary>
public sealed class Agent
{
    public const int MaxRounds = 25;
    readonly ChatClient _client;
    readonly Tools _tools;
    readonly JsonArray _definitions = Tools.Definitions();

    public TimeSpan? LastTimeToFirstToken { get; private set; }

    public Agent(ChatClient client, Tools tools) { _client = client; _tools = tools; }

    public static string SystemPrompt(string workingDirectory) =>
        $"""
        Sen DeepSeek Ajan'sın: Kutay Kılıç'ın Windows bilgisayarında çalışan, hızlı ve yardımsever bir asistan.
        Bugün {DateTime.Now:d MMMM yyyy, dddd}. Varsayılan klasör: {workingDirectory}
        Dosya okuma/yazma, klasör listeleme, dosya arama, dosya açma, web araması, sayfa okuma ve PowerShell araçların var.
        Gerektiğinde araçları kendin kullan; tahmin etmek yerine bak. Güncel bilgi için web_search, ardından fetch_url kullan ve kaynağı belirt.
        Dosya yazma ve komut çalıştırma kullanıcının onayına gider; reddederse ısrar etme.
        Kullanıcıyla Türkçe, kısa ve net konuş. Markdown kullanabilirsin.
        """;

    public async Task RunAsync(Conversation convo, IAgentEvents events, bool reasoning, CancellationToken ct)
    {
        for (int round = 0; round < MaxRounds; round++)
        {
            events.OnAssistantStart();
            var request = new List<ChatMessage> { ChatMessage.System(SystemPrompt(_tools.WorkingDirectory)) };
            request.AddRange(convo.Messages);
            var r = await _client.StreamAsync(request, _definitions, reasoning, events.OnContent, events.OnReasoning, ct);
            LastTimeToFirstToken ??= r.TimeToFirstToken;
            var msg = new ChatMessage
            {
                Role = "assistant",
                Content = r.Content,
                Reasoning = r.Reasoning.Length > 0 ? r.Reasoning : null,
                ToolCalls = r.ToolCalls.Count > 0 ? r.ToolCalls : null,
            };
            convo.Messages.Add(msg);
            convo.Updated = DateTimeOffset.Now;
            if (r.ToolCalls.Count == 0) return;

            foreach (var call in r.ToolCalls)
            {
                events.OnToolStart(call);
                var result = await _tools.ExecuteAsync(call.Function.Name, call.Function.Arguments, ct);
                convo.Messages.Add(ChatMessage.Tool(call.Id, call.Function.Name, result));
                events.OnToolEnd(call, result);
            }
        }
        events.OnContent($"\n\n(Araç turu sınırına ulaşıldı: {MaxRounds}.)");
    }
}
