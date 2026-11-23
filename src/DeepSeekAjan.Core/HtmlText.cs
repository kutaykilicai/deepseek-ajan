using System.Net;
using System.Text.RegularExpressions;

namespace DeepSeekAjan.Core;

/// <summary>Turns an HTML page into readable plain text.</summary>
public static class HtmlText
{
    static readonly Regex Drop = new(@"<(script|style|noscript|svg|head|nav|footer|form|iframe|template)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Block = new(@"</?(p|div|br|ul|ol|tr|table|section|article|header|h[1-6]|pre|blockquote|dd|dt)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Heading = new(@"<h([1-6])\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Item = new(@"<li\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);
    static readonly Regex Spaces = new(@"[ \t\u00A0]+", RegexOptions.Compiled);
    static readonly Regex Lines = new(@"\s*\n\s*(\n\s*)+", RegexOptions.Compiled);
    static readonly Regex TitleRx = new(@"<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Title(string html)
    {
        var m = TitleRx.Match(html);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
    }

    public static string ToText(string html)
    {
        var body = Regex.Match(html, @"<body\b[^>]*>(.*)</body>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var s = body.Success ? body.Groups[1].Value : html;
        s = Drop.Replace(s, " ");
        s = Heading.Replace(s, m => "\n\n" + new string('#', int.Parse(m.Groups[1].Value)) + " ");
        s = Item.Replace(s, "\n- ");
        s = Block.Replace(s, "\n");
        s = Tag.Replace(s, "");
        s = WebUtility.HtmlDecode(s);
        s = Spaces.Replace(s, " ");
        s = string.Join("\n", s.Split('\n').Select(l => l.Trim()));
        s = Lines.Replace(s, "\n\n");
        return s.Trim();
    }
}
