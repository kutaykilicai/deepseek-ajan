// Headless end-to-end check against the real API: web_search + fetch_url + read_file.
// Key comes from ALLMODELS_API_KEY or from the file named in ALLMODELS_API_KEY_FILE; it is never printed.
using System.Diagnostics;
using DeepSeekAjan.Core;

var key = Environment.GetEnvironmentVariable("ALLMODELS_API_KEY");
var keyFile = Environment.GetEnvironmentVariable("ALLMODELS_API_KEY_FILE");
if (string.IsNullOrWhiteSpace(key) && keyFile != null) key = File.ReadAllText(keyFile).Trim();
if (string.IsNullOrWhiteSpace(key)) { Console.Error.WriteLine("ALLMODELS_API_KEY ya da ALLMODELS_API_KEY_FILE gerekli."); return 2; }

var dir = Directory.CreateTempSubdirectory("dsa-e2e").FullName;
File.WriteAllText(Path.Combine(dir, "not.txt"), "Gizli sayı: 1900\n");

var host = new Host();
var tools = new Tools(host) { WorkingDirectory = dir };
var agent = new Agent(new ChatClient(new ModelSettings(ModelSettings.DefaultBaseUrl, ModelSettings.DefaultModel, key)), tools);
var convo = new Conversation();
convo.Messages.Add(ChatMessage.User(
    "Şu üç adımı araçlarla yap: 1) web_search ile 'Mustafa Kemal Atatürk' ara. 2) Bulduğun ilk Wikipedia ya da ansiklopedi sonucunu fetch_url ile aç ve doğum yılını bul. " +
    "3) read_file ile not.txt dosyasını oku. Sonra doğum yılı ile dosyadaki gizli sayının farkını tek cümleyle söyle."));

var events = new Events();
var sw = Stopwatch.StartNew();
await agent.RunAsync(convo, events, reasoning: false, CancellationToken.None);
Console.WriteLine();
Console.WriteLine($"--- süre {sw.Elapsed.TotalSeconds:0.0} sn, ilk token {agent.LastTimeToFirstToken?.TotalMilliseconds:0} ms");
Console.WriteLine($"--- araçlar: {string.Join(", ", events.Used)}");
var final = convo.Messages.Last().Content ?? "";
bool ok = new[] { "web_search", "fetch_url", "read_file" }.All(events.Used.Contains) && final.Contains("1881") && final.Contains("1900");
Console.WriteLine(ok ? "E2E BAŞARILI" : "E2E BAŞARISIZ");
Directory.Delete(dir, true);
return ok ? 0 : 1;

sealed class Host : IToolHost
{
    public Task<bool> ConfirmAsync(ConfirmRequest r, CancellationToken ct) { Console.WriteLine($"\n[onay istendi, reddedildi] {r.Title}"); return Task.FromResult(false); }
    public void OpenWithShell(string path) => Console.WriteLine($"\n[açılacaktı] {path}");
}

sealed class Events : IAgentEvents
{
    public readonly List<string> Used = new();
    public void OnAssistantStart() { }
    public void OnContent(string d) => Console.Write(d);
    public void OnReasoning(string d) { }
    public void OnToolStart(ToolCall c) { Used.Add(c.Function.Name); Console.WriteLine($"\n> {c.Function.Name} {c.Function.Arguments}"); }
    public void OnToolEnd(ToolCall c, string r) => Console.WriteLine($"  < {r.Length} karakter: {r.Split('\n')[0][..Math.Min(r.Split('\n')[0].Length, 100)]}");
}
