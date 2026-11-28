using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace DeepSeekAjan.Core;

public enum ConfirmKind { WriteFile, RunCommand, OpenFile }

/// <summary>What the user is asked to approve. <see cref="Detail"/> is the diff or the exact command.</summary>
public sealed record ConfirmRequest(ConfirmKind Kind, string Title, string Detail);

/// <summary>The UI side of a tool run.</summary>
public interface IToolHost
{
    Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct);
    void OpenWithShell(string path);
}

public sealed class Tools
{
    public const int MaxResultChars = 30_000;
    const long MaxReadBytes = 2_000_000;
    static readonly string[] SkipDirs = { ".git", "node_modules", "bin", "obj", "$Recycle.Bin", "AppData" };
    static readonly string[] LaunchExtensions = { ".exe", ".bat", ".cmd", ".com", ".ps1", ".vbs", ".js", ".msi", ".lnk", ".scr", ".reg", ".jar" };

    readonly IToolHost _host;
    public string WorkingDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    /// <summary>powershell.exe on Windows; tests on Linux can point this at pwsh.</summary>
    public string PowerShellPath { get; set; } = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";

    public Tools(IToolHost host) => _host = host;

    public static JsonArray Definitions() => new()
    {
        Def("read_file", "Bir metin dosyasını okur. Uzun dosyalarda offset (1'den başlayan satır) ve limit ile parça parça oku.",
            ("path", "string", "Dosya yolu", true), ("offset", "integer", "Başlangıç satırı (varsayılan 1)", false), ("limit", "integer", "En fazla satır (varsayılan 500)", false)),
        Def("write_file", "Bir dosyayı oluşturur ya da tamamen yeniden yazar. Kullanıcıya fark gösterilir, o onaylarsa yazılır.",
            ("path", "string", "Dosya yolu", true), ("content", "string", "Dosyanın tam yeni içeriği", true)),
        Def("list_dir", "Bir klasördeki dosya ve klasörleri listeler.", ("path", "string", "Klasör yolu", true)),
        Def("search_files", "Bir klasörde (alt klasörler dahil) adı kalıba uyan dosyaları bulur; contains verilirse içinde o metni geçenleri döndürür.",
            ("path", "string", "Aranacak klasör", true), ("pattern", "string", "Dosya adı kalıbı, örn. *.txt (varsayılan *)", false), ("contains", "string", "Dosya içinde aranacak metin", false)),
        Def("open_file", "Bir dosyayı, klasörü ya da adresi Windows'ta varsayılan programıyla açar.", ("path", "string", "Dosya, klasör ya da URL", true)),
        Def("web_search", "Web'de arama yapar, başlık, adres ve özet döndürür.", ("query", "string", "Arama sorgusu", true)),
        Def("fetch_url", "Bir web sayfasını indirip okunabilir metne çevirir.", ("url", "string", "http(s) adresi", true)),
        Def("run_powershell", "Bir PowerShell komutu çalıştırır. Kullanıcı komutu görüp onaylamadan çalışmaz.",
            ("command", "string", "Çalıştırılacak komut", true), ("cwd", "string", "Çalışma klasörü", false)),
    };

    static JsonObject Def(string name, string description, params (string Name, string Type, string Desc, bool Required)[] ps)
    {
        var props = new JsonObject();
        foreach (var p in ps) props[p.Name] = new JsonObject { ["type"] = p.Type, ["description"] = p.Desc };
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = props,
                    ["required"] = new JsonArray(ps.Where(p => p.Required).Select(p => (JsonNode)p.Name).ToArray()),
                },
            },
        };
    }

    /// <summary>Runs one call. Errors come back as text so the model can react to them.</summary>
    public async Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct)
    {
        JsonElement args;
        try { args = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson).RootElement; }
        catch (JsonException) { return "Hata: argümanlar geçerli JSON değil."; }
        try
        {
            var result = name switch
            {
                "read_file" => await OffUiThread(() => ReadFile(Path(args, "path"), Int(args, "offset", 1), Int(args, "limit", 500))),
                "write_file" => await WriteFileAsync(Path(args, "path"), Str(args, "content") ?? "", ct),
                "list_dir" => await OffUiThread(() => ListDir(Path(args, "path"))),
                "search_files" => await OffUiThread(() => SearchFiles(Path(args, "path"), Str(args, "pattern") ?? "*", Str(args, "contains"), ct)),
                "open_file" => await OpenFileAsync(Str(args, "path") ?? "", ct),
                "web_search" => await SearchAsync(Str(args, "query") ?? "", ct),
                "fetch_url" => await FetchAsync(Str(args, "url") ?? "", ct),
                "run_powershell" => await RunPowerShellAsync(Str(args, "command") ?? "", Str(args, "cwd"), ct),
                _ => $"Hata: '{name}' adında bir araç yok.",
            };
            return result.Length > MaxResultChars ? result[..MaxResultChars] + $"\n… (kısaltıldı, toplam {result.Length} karakter)" : result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return "Hata: " + ex.Message; }
    }

    // Disk walks run off the caller's (UI) thread; tools that ask the user stay on it.
    static Task<string> OffUiThread(Func<string> work) => Task.Run(work);

    static string? Str(JsonElement a, string key) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;

    static int Int(JsonElement a, string key, int fallback) => int.TryParse(Str(a, key), out var n) && n > 0 ? n : fallback;

    string Path(JsonElement a, string key) => Resolve(Str(a, key) ?? throw new ArgumentException($"'{key}' gerekli."));

    public string Resolve(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (path == "~" || path.StartsWith("~/") || path.StartsWith("~\\"))
            path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "");
        return System.IO.Path.GetFullPath(path, WorkingDirectory);
    }

    public static string ReadFile(string path, int offset, int limit)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return $"Hata: dosya yok: {path}";
        if (info.Length > MaxReadBytes) return $"Hata: dosya çok büyük ({info.Length / 1024} KB).";
        var bytes = File.ReadAllBytes(path);
        if (LooksBinary(bytes)) return $"Hata: {path} metin dosyası değil ({info.Length} bayt).";
        var lines = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n").Split('\n');
        var slice = lines.Skip(offset - 1).Take(limit).ToArray();
        var sb = new StringBuilder();
        sb.Append($"{path} — satır {offset}-{offset + slice.Length - 1} / {lines.Length}\n");
        sb.Append(string.Join("\n", slice));
        if (offset - 1 + slice.Length < lines.Length) sb.Append($"\n… devamı için offset={offset + slice.Length}");
        return sb.ToString();
    }

    public static bool LooksBinary(byte[] bytes) => bytes.Take(8000).Any(b => b == 0);

    /// <summary>Unified-style diff text: "+ " added, "- " removed, "  " unchanged (context trimmed).</summary>
    public static string Diff(string? oldText, string newText)
    {
        if (oldText == null) return string.Join("\n", newText.Replace("\r\n", "\n").Split('\n').Select(l => "+ " + l));
        var model = InlineDiffBuilder.Diff(oldText.Replace("\r\n", "\n"), newText.Replace("\r\n", "\n"));
        var lines = model.Lines;
        var keep = new bool[lines.Count];
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Type != ChangeType.Unchanged)
                for (int j = Math.Max(0, i - 2); j <= Math.Min(lines.Count - 1, i + 2); j++) keep[j] = true;
        var sb = new StringBuilder();
        bool gap = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!keep[i]) { if (!gap) sb.Append("  …\n"); gap = true; continue; }
            gap = false;
            sb.Append(lines[i].Type switch { ChangeType.Inserted => "+ ", ChangeType.Deleted => "- ", _ => "  " }).Append(lines[i].Text).Append('\n');
        }
        var s = sb.ToString().TrimEnd('\n');
        return s.Replace("  …", "").Trim().Length == 0 ? "(değişiklik yok)" : s;
    }

    async Task<string> WriteFileAsync(string path, string content, CancellationToken ct)
    {
        string? old = File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : null;
        if (old != null && old.Replace("\r\n", "\n") == content.Replace("\r\n", "\n")) return "Dosya zaten bu içerikte, değiştirilmedi.";
        var title = old == null ? $"Yeni dosya oluşturulsun mu? {path}" : $"Dosya değiştirilsin mi? {path}";
        if (!await _host.ConfirmAsync(new ConfirmRequest(ConfirmKind.WriteFile, title, Diff(old, content)), ct))
            return "Kullanıcı yazmayı reddetti; dosya değişmedi.";
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), ct);
        return $"{(old == null ? "Oluşturuldu" : "Güncellendi")}: {path} ({content.Length} karakter)";
    }

    public static string ListDir(string path)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return $"Hata: klasör yok: {path}";
        var sb = new StringBuilder($"{dir.FullName}\n");
        int n = 0;
        foreach (var d in dir.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        { sb.Append($"[klasör] {d.Name}\n"); if (++n >= 500) break; }
        foreach (var f in dir.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        { sb.Append($"{f.Name}  ({Size(f.Length)})\n"); if (++n >= 500) break; }
        if (n == 0) sb.Append("(boş)");
        return sb.ToString().TrimEnd();
    }

    static string Size(long b) => b < 1024 ? $"{b} B" : b < 1 << 20 ? $"{b / 1024.0:0.#} KB" : $"{b / 1048576.0:0.#} MB";

    public static string SearchFiles(string root, string pattern, string? contains, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return $"Hata: klasör yok: {root}";
        var results = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        int scanned = 0;
        while (stack.Count > 0 && results.Count < 100 && scanned < 200_000)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                    if (!SkipDirs.Contains(System.IO.Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)) stack.Push(sub);
                foreach (var file in Directory.EnumerateFiles(dir, pattern))
                {
                    scanned++;
                    if (contains == null) { results.Add(file); }
                    else
                    {
                        var hit = FindInFile(file, contains);
                        if (hit != null) results.Add($"{file}:{hit}");
                    }
                    if (results.Count >= 100) break;
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        if (results.Count == 0) return "Eşleşen dosya bulunamadı.";
        return string.Join("\n", results) + (results.Count >= 100 ? "\n… (ilk 100 sonuç)" : "");
    }

    static string? FindInFile(string file, string text)
    {
        try
        {
            if (new FileInfo(file).Length > MaxReadBytes) return null;
            var bytes = File.ReadAllBytes(file);
            if (LooksBinary(bytes)) return null;
            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            for (int i = 0; i < lines.Length; i++)
                if (lines[i].Contains(text, StringComparison.OrdinalIgnoreCase))
                    return $"{i + 1}: {lines[i].Trim()[..Math.Min(lines[i].Trim().Length, 160)]}";
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    async Task<string> OpenFileAsync(string target, CancellationToken ct)
    {
        bool isUrl = Uri.TryCreate(target, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");
        var path = isUrl ? target : Resolve(target);
        if (!isUrl && !File.Exists(path) && !Directory.Exists(path)) return $"Hata: bulunamadı: {path}";
        // Opening a program or script runs it, so that needs the same click as a command.
        if (!isUrl && LaunchExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            && !await _host.ConfirmAsync(new ConfirmRequest(ConfirmKind.OpenFile, "Bu program/betik çalıştırılsın mı?", path), ct))
            return "Kullanıcı açmayı reddetti.";
        _host.OpenWithShell(path);
        return $"Açıldı: {path}";
    }

    static async Task<string> SearchAsync(string query, CancellationToken ct)
    {
        if (query.Trim().Length == 0) return "Hata: sorgu boş.";
        var (source, hits) = await WebSearch.SearchAsync(query, 8, ct);
        if (hits.Count == 0) return $"Sonuç yok ({source}).";
        var sb = new StringBuilder($"Kaynak: {source}\n");
        for (int i = 0; i < hits.Count; i++) sb.Append($"{i + 1}. {hits[i].Title}\n   {hits[i].Url}\n   {hits[i].Snippet}\n");
        return sb.ToString().TrimEnd();
    }

    static async Task<string> FetchAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return "Hata: geçerli bir http(s) adresi değil.";
        using var resp = await WebSearch.Http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
        var type = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (!resp.IsSuccessStatusCode) return $"Hata: HTTP {(int)resp.StatusCode}";
        if (!(type.Contains("html") || type.StartsWith("text/") || type.Contains("json") || type.Contains("xml") || type == ""))
            return $"Hata: metin olmayan içerik ({type}).";
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!type.Contains("html")) return $"{u}\n\n{raw}";
        var title = HtmlText.Title(raw);
        return $"{title}\n{u}\n\n{HtmlText.ToText(raw)}";
    }

    async Task<string> RunPowerShellAsync(string command, string? cwd, CancellationToken ct)
    {
        if (command.Trim().Length == 0) return "Hata: komut boş.";
        var dir = cwd != null ? Resolve(cwd) : WorkingDirectory;
        if (!await _host.ConfirmAsync(new ConfirmRequest(ConfirmKind.RunCommand, $"Bu komut çalıştırılsın mı? ({dir})", command), ct))
            return "Kullanıcı komutu reddetti; çalıştırılmadı.";
        return await RunProcessAsync(PowerShellPath, command, dir, TimeSpan.FromMinutes(2), ct);
    }

    static async Task<string> RunProcessAsync(string exe, string command, string dir, TimeSpan timeout, CancellationToken ct)
    {
        var script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8;$ProgressPreference='SilentlyContinue';" + command;
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            if (ct.IsCancellationRequested) throw;
            return $"Hata: komut {timeout.TotalSeconds} saniyede bitmedi, durduruldu.";
        }
        var output = (await stdout).TrimEnd();
        var err = (await stderr).TrimEnd();
        var sb = new StringBuilder($"Çıkış kodu: {p.ExitCode}\n");
        if (output.Length > 0) sb.Append(output).Append('\n');
        if (err.Length > 0) sb.Append("[hata çıktısı]\n").Append(err);
        return sb.ToString().TrimEnd();
    }
}

public static class Attachments
{
    public const int MaxChars = 100_000;
    public const string TextModelImageNote =
        "Bu model görüntü okuyamaz (metin modeli). Görüntü bu yola kaydedildi; içeriğini göremem. Görüntü destekleyen bir modele geçersen doğrudan iletilir.";

    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };

    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path));

    public static string FileRef(string path) => $"[Ek dosya: {path}]";

    /// <summary>Text of a dropped file wrapped for the prompt, or null when it is not a readable text file.</summary>
    public static string? Format(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 2_000_000) return null;
        var bytes = File.ReadAllBytes(path);
        if (Tools.LooksBinary(bytes)) return null;
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Length > MaxChars) text = text[..MaxChars] + "\n… (kısaltıldı)";
        return $"{FileRef(path)}\n```\n{text}\n```";
    }
}
