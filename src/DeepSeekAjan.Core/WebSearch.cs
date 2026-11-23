using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeepSeekAjan.Core;

public sealed record SearchHit(string Title, string Url, string Snippet);

/// <summary>
/// Key-free web search. DuckDuckGo's HTML page first; if it answers with its bot check
/// (it does from datacenter IPs), the check is not bypassed: Wikipedia's open search API is used instead.
/// </summary>
public static class WebSearch
{
    internal static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36 DeepSeekAjan/1.0");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("tr-TR,tr;q=0.9,en;q=0.8");
        return http;
    }

    static readonly Regex DdgLink = new(@"<a[^>]*class=""result__a""[^>]*href=""([^""]+)""[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex DdgSnippet = new(@"class=""result__snippet""[^>]*>(.*?)</(a|div|td)>", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);

    public static async Task<(string Source, List<SearchHit> Hits)> SearchAsync(string query, int max, CancellationToken ct)
    {
        string? ddgNote = null;
        try
        {
            using var resp = await Http.PostAsync("https://html.duckduckgo.com/html/",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["q"] = query, ["kl"] = "tr-tr" }), ct);
            var html = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == HttpStatusCode.OK && !IsBotCheck(html))
            {
                var hits = ParseDuckDuckGo(html, max);
                if (hits.Count > 0) return ("DuckDuckGo", hits);
            }
            ddgNote = "DuckDuckGo doğrulama istedi";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            ddgNote = "DuckDuckGo'ya ulaşılamadı";
        }

        var wiki = await SearchWikipediaAsync(query, max, ct);
        return ($"Wikipedia ({ddgNote})", wiki);
    }

    public static bool IsBotCheck(string html) =>
        html.Contains("anomaly-modal", StringComparison.Ordinal) || html.Contains("bots use DuckDuckGo too", StringComparison.Ordinal);

    public static List<SearchHit> ParseDuckDuckGo(string html, int max)
    {
        var hits = new List<SearchHit>();
        var links = DdgLink.Matches(html);
        var snippets = DdgSnippet.Matches(html);
        for (int i = 0; i < links.Count && hits.Count < max; i++)
        {
            var url = DecodeDdgUrl(WebUtility.HtmlDecode(links[i].Groups[1].Value));
            if (url.Contains("duckduckgo.com/y.js")) continue; // ad
            var title = Clean(links[i].Groups[2].Value);
            var snippet = i < snippets.Count ? Clean(snippets[i].Groups[1].Value) : "";
            hits.Add(new SearchHit(title, url, snippet));
        }
        return hits;
    }

    public static string DecodeDdgUrl(string href)
    {
        if (href.StartsWith("//")) href = "https:" + href;
        if (Uri.TryCreate(href, UriKind.Absolute, out var u) && u.Host.EndsWith("duckduckgo.com") && u.AbsolutePath.StartsWith("/l/"))
        {
            foreach (var part in u.Query.TrimStart('?').Split('&'))
                if (part.StartsWith("uddg=")) return Uri.UnescapeDataString(part[5..]);
        }
        return href;
    }

    static string Clean(string html) => WebUtility.HtmlDecode(Tag.Replace(html, "")).Trim();

    static async Task<List<SearchHit>> SearchWikipediaAsync(string query, int max, CancellationToken ct)
    {
        var hits = new List<SearchHit>();
        foreach (var lang in new[] { "tr", "en" })
        {
            var url = $"https://{lang}.wikipedia.org/w/api.php?action=query&list=search&format=json&srlimit={max}&srsearch={Uri.EscapeDataString(query)}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
            foreach (var r in doc.RootElement.GetProperty("query").GetProperty("search").EnumerateArray())
            {
                var title = r.GetProperty("title").GetString()!;
                hits.Add(new SearchHit(title, $"https://{lang}.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}", Clean(r.GetProperty("snippet").GetString() ?? "")));
                if (hits.Count >= max) return hits;
            }
        }
        return hits;
    }
}
