using DeepSeekAjan.Core;

namespace DeepSeekAjan.Tests;

sealed class FakeHost : IToolHost
{
    public bool Answer;
    public readonly List<ConfirmRequest> Asked = new();
    public readonly List<string> Opened = new();
    public Task<bool> ConfirmAsync(ConfirmRequest r, CancellationToken ct) { Asked.Add(r); return Task.FromResult(Answer); }
    public void OpenWithShell(string path) => Opened.Add(path);
}

public sealed class ToolTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsa-test").FullName;
    readonly FakeHost _host = new();
    readonly Tools _tools;

    public ToolTests() => _tools = new Tools(_host) { WorkingDirectory = _dir };
    public void Dispose() => Directory.Delete(_dir, true);

    Task<string> Run(string name, object args) => _tools.ExecuteAsync(name, System.Text.Json.JsonSerializer.Serialize(args), CancellationToken.None);

    [Fact]
    public async Task Read_file_pages_by_line_and_rejects_binary()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), string.Join("\n", Enumerable.Range(1, 10).Select(i => "satır" + i)));
        var r = await Run("read_file", new { path = "a.txt", offset = 3, limit = 2 });
        Assert.Contains("satır3\nsatır4", r);
        Assert.DoesNotContain("satır5", r);
        Assert.Contains("offset=5", r);
        File.WriteAllBytes(Path.Combine(_dir, "b.bin"), new byte[] { 1, 0, 2 });
        Assert.StartsWith("Hata", await Run("read_file", new { path = "b.bin" }));
        Assert.StartsWith("Hata", await Run("read_file", new { path = "yok.txt" }));
    }

    [Fact]
    public async Task Write_file_asks_with_diff_and_respects_refusal()
    {
        var f = Path.Combine(_dir, "c.txt");
        File.WriteAllText(f, "bir\niki\nüç\n");
        _host.Answer = false;
        var r = await Run("write_file", new { path = "c.txt", content = "bir\nIKI\nüç\n" });
        Assert.Contains("reddetti", r);
        Assert.Equal("bir\niki\nüç\n", File.ReadAllText(f));
        var ask = Assert.Single(_host.Asked);
        Assert.Equal(ConfirmKind.WriteFile, ask.Kind);
        Assert.Contains("- iki", ask.Detail);
        Assert.Contains("+ IKI", ask.Detail);

        _host.Answer = true;
        await Run("write_file", new { path = "yeni/d.txt", content = "merhaba" });
        Assert.Equal("merhaba", File.ReadAllText(Path.Combine(_dir, "yeni", "d.txt")));
        Assert.StartsWith("Yeni dosya", _host.Asked[1].Title);
        Assert.Equal("+ merhaba", _host.Asked[1].Detail);
    }

    [Fact]
    public async Task Write_file_with_same_content_does_not_ask()
    {
        File.WriteAllText(Path.Combine(_dir, "e.txt"), "aynı");
        Assert.Contains("değiştirilmedi", await Run("write_file", new { path = "e.txt", content = "aynı" }));
        Assert.Empty(_host.Asked);
    }

    [Fact]
    public async Task List_and_search_files()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "alt"));
        Directory.CreateDirectory(Path.Combine(_dir, "node_modules"));
        File.WriteAllText(Path.Combine(_dir, "alt", "x.md"), "başlık\nKutay burada\n");
        File.WriteAllText(Path.Combine(_dir, "node_modules", "y.md"), "Kutay");
        File.WriteAllText(Path.Combine(_dir, "z.txt"), "yok");
        var list = await Run("list_dir", new { path = "." });
        Assert.Contains("[klasör] alt", list);
        Assert.Contains("z.txt", list);
        var byName = await Run("search_files", new { path = ".", pattern = "*.md" });
        Assert.Contains("x.md", byName);
        Assert.DoesNotContain("node_modules", byName);
        var byText = await Run("search_files", new { path = ".", contains = "kutay" });
        Assert.Contains("x.md:2: Kutay burada", byText);
    }

    [Fact]
    public async Task Open_file_asks_only_for_programs()
    {
        File.WriteAllText(Path.Combine(_dir, "belge.txt"), "x");
        File.WriteAllText(Path.Combine(_dir, "kur.bat"), "echo");
        await Run("open_file", new { path = "belge.txt" });
        Assert.Empty(_host.Asked);
        _host.Answer = false;
        Assert.Contains("reddetti", await Run("open_file", new { path = "kur.bat" }));
        Assert.Single(_host.Opened);
        Assert.Equal(ConfirmKind.OpenFile, _host.Asked.Single().Kind);
    }

    [Fact]
    public async Task Run_powershell_always_asks_with_exact_command()
    {
        _host.Answer = false;
        var r = await Run("run_powershell", new { command = "Remove-Item C:\\x -Recurse" });
        Assert.Contains("reddetti", r);
        var ask = Assert.Single(_host.Asked);
        Assert.Equal(ConfirmKind.RunCommand, ask.Kind);
        Assert.Equal("Remove-Item C:\\x -Recurse", ask.Detail);
    }

    [Fact]
    public async Task Unknown_tool_and_bad_json_return_errors()
    {
        Assert.Contains("araç yok", await Run("sil_hepsini", new { }));
        Assert.Contains("JSON", await _tools.ExecuteAsync("read_file", "{bozuk", CancellationToken.None));
        Assert.Contains("http", await Run("fetch_url", new { url = "file:///etc/passwd" }));
    }

    [Fact]
    public void Attachment_wraps_text_and_skips_binary()
    {
        var t = Path.Combine(_dir, "ek.txt");
        File.WriteAllText(t, "içerik");
        Assert.Contains("```\niçerik\n```", Attachments.Format(t));
        var b = Path.Combine(_dir, "ek.bin");
        File.WriteAllBytes(b, new byte[] { 0, 1 });
        Assert.Null(Attachments.Format(b));
        Assert.True(Attachments.IsImage(@"C:\shot.PNG"));
        Assert.False(Attachments.IsImage(@"C:\notes.txt"));
    }
}

public class WebTests
{
    [Fact]
    public void Html_to_text_drops_scripts_and_keeps_structure()
    {
        var html = "<html><head><title>Başlık &amp; Test</title></head><body><nav>menü</nav><script>var x=1</script><h1>Ana</h1><p>Bir&nbsp;paragraf</p><ul><li>a</li><li>b</li></ul></body></html>";
        Assert.Equal("Başlık & Test", HtmlText.Title(html));
        var text = HtmlText.ToText(html);
        Assert.DoesNotContain("var x", text);
        Assert.DoesNotContain("menü", text);
        Assert.Contains("# Ana", text);
        Assert.Contains("Bir paragraf", text);
        Assert.Contains("- a\n- b", text);
    }

    [Fact]
    public void Parses_duckduckgo_results_and_skips_ads()
    {
        var html = """
            <div class="result"><a rel="nofollow" class="result__a" href="//duckduckgo.com/y.js?ad=1">Reklam</a><a class="result__snippet" href="#">ad</a></div>
            <div class="result"><h2><a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Ftr.wikipedia.org%2Fwiki%2FAtat%C3%BCrk&amp;rut=abc">Atatürk &amp; <b>Vikipedi</b></a></h2>
            <a class="result__snippet" href="#">Türk <b>asker</b> ve devlet adamı</a></div>
            """;
        var hits = WebSearch.ParseDuckDuckGo(html, 8);
        var hit = Assert.Single(hits);
        Assert.Equal("Atatürk & Vikipedi", hit.Title);
        Assert.Equal("https://tr.wikipedia.org/wiki/Atatürk", hit.Url);
        Assert.Equal("Türk asker ve devlet adamı", hit.Snippet);
    }

    [Fact]
    public void Detects_duckduckgo_bot_check() =>
        Assert.True(WebSearch.IsBotCheck("<p>Unfortunately, bots use DuckDuckGo too.</p>"));
}

public class StoreTests
{
    [Fact]
    public void Saves_loads_and_orders_conversations()
    {
        var dir = Directory.CreateTempSubdirectory("dsa-store").FullName;
        var s = new ConversationStore(dir);
        var a = new Conversation { Title = "a", Updated = DateTimeOffset.Now.AddHours(-1) };
        a.Messages.Add(ChatMessage.User("merhaba"));
        a.Messages.Add(ChatMessage.Tool("1", "read_file", "x"));
        var b = new Conversation { Title = "b" };
        s.Save(a); s.Save(b);
        var all = s.LoadAll();
        Assert.Equal(new[] { "b", "a" }, all.Select(c => c.Title));
        Assert.Equal("read_file", all[1].Messages[1].Name);
        s.Delete(a.Id);
        Assert.Single(s.LoadAll());
        Directory.Delete(dir, true);
        Assert.Equal("Yeni sohbet", ConversationStore.TitleFrom("  "));
        Assert.EndsWith("…", ConversationStore.TitleFrom(new string('x', 60)));
    }
}
