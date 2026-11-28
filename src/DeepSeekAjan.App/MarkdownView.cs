using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WpfBlock = System.Windows.Documents.Block;
using WpfInline = System.Windows.Documents.Inline;
using WpfTable = System.Windows.Documents.Table;
using WpfList = System.Windows.Documents.List;

namespace DeepSeekAjan.App;

/// <summary>Read-only, selectable Markdown view built on Markdig's syntax tree.</summary>
public sealed class MarkdownView : RichTextBox
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseAutoLinks().UseTaskLists().Build();
    string _last = "";

    public MarkdownView()
    {
        IsReadOnly = true;
        IsDocumentEnabled = true;
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        Padding = new Thickness(0);
        SetResourceReference(ForegroundProperty, "Text");
        SetResourceReference(CaretBrushProperty, "Text");
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Document = NewDoc();
    }

    FlowDocument NewDoc()
    {
        var d = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 22 };
        d.SetResourceReference(FlowDocument.FontFamilyProperty, "UiFont");
        d.FontSize = 14.5;
        return d;
    }

    public void SetMarkdown(string markdown)
    {
        if (markdown == _last) return;
        _last = markdown;
        var doc = NewDoc();
        try
        {
            foreach (var b in Markdown.Parse(markdown, Pipeline)) { var x = ToBlock(b); if (x != null) doc.Blocks.Add(x); }
        }
        catch (Exception ex)
        {
            // A half-streamed or odd Markdown fragment must never crash the app: show it as plain text.
            AppLog.Write("MarkdownView.SetMarkdown", ex);
            doc = NewDoc();
            doc.Blocks.Add(new Paragraph(new Run(markdown)));
        }
        Document = doc;
    }

    WpfBlock? ToBlock(MdBlock b)
    {
        switch (b)
        {
            case HeadingBlock h:
            {
                var p = Para(h.Inline);
                p.FontSize = h.Level switch { 1 => 22, 2 => 19, 3 => 16.5, _ => 15 };
                p.FontWeight = FontWeights.SemiBold;
                p.Margin = new Thickness(0, 10, 0, 6);
                return p;
            }
            case ParagraphBlock pb: return Para(pb.Inline);
            case ListBlock lb:
            {
                var list = new WpfList { MarkerStyle = lb.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(22, 0, 0, 0) };
                foreach (var item in lb.OfType<ListItemBlock>())
                {
                    var li = new ListItem();
                    foreach (var child in item) { var x = ToBlock(child); if (x != null) { x.Margin = new Thickness(0, 0, 0, 2); li.Blocks.Add(x); } }
                    list.ListItems.Add(li);
                }
                return list;
            }
            case CodeBlock cb:
            {
                var text = CodeText(cb);
                var p = new Paragraph(new Run(text)) { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 2, 0, 10), LineHeight = 19 };
                p.SetResourceReference(Paragraph.FontFamilyProperty, "MonoFont");
                p.FontSize = 13;
                p.SetResourceReference(Paragraph.BackgroundProperty, "Surface");
                return p;
            }
            case QuoteBlock qb:
            {
                var s = new Section { Padding = new Thickness(12, 0, 0, 0), BorderThickness = new Thickness(3, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8) };
                s.SetResourceReference(Section.BorderBrushProperty, "Divider");
                s.SetResourceReference(Section.ForegroundProperty, "TextSecondary");
                foreach (var child in qb) { var x = ToBlock(child); if (x != null) s.Blocks.Add(x); }
                return s;
            }
            case ThematicBreakBlock:
            {
                var p = new Paragraph { BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 4, 0, 12) };
                p.SetResourceReference(Paragraph.BorderBrushProperty, "Divider");
                return p;
            }
            case Markdig.Extensions.Tables.Table t: return ToTable(t);
            case LeafBlock leaf when leaf.Inline != null: return Para(leaf.Inline);
            default: return null;
        }
    }

    /// <summary>Lines of a code block. A fence that has just opened while streaming has no lines yet (Lines.Lines is null).</summary>
    static string CodeText(CodeBlock cb)
    {
        var group = cb.Lines;
        var lines = group.Lines;
        if (lines == null || group.Count == 0) return "";
        var parts = new List<string>(group.Count);
        for (int i = 0; i < group.Count && i < lines.Length; i++) parts.Add(lines[i].ToString());
        return string.Join("\n", parts);
    }

    WpfTable ToTable(Markdig.Extensions.Tables.Table t)
    {
        var table = new WpfTable { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 10) };
        int cols = t.OfType<Markdig.Extensions.Tables.TableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (int i = 0; i < cols; i++) table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var row in t.OfType<Markdig.Extensions.Tables.TableRow>())
        {
            var tr = new System.Windows.Documents.TableRow();
            if (row.IsHeader) tr.FontWeight = FontWeights.SemiBold;
            foreach (var cell in row.OfType<Markdig.Extensions.Tables.TableCell>())
            {
                var c = new System.Windows.Documents.TableCell { Padding = new Thickness(8, 4, 8, 4), BorderThickness = new Thickness(0, 0, 0, 1) };
                c.SetResourceReference(System.Windows.Documents.TableCell.BorderBrushProperty, "Divider");
                foreach (var child in cell) { var x = ToBlock(child); if (x != null) { x.Margin = new Thickness(0); c.Blocks.Add(x); } }
                tr.Cells.Add(c);
            }
            group.Rows.Add(tr);
        }
        table.RowGroups.Add(group);
        return table;
    }

    Paragraph Para(ContainerInline? inlines)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
        if (inlines != null) AddInlines(p.Inlines, inlines);
        return p;
    }

    void AddInlines(InlineCollection target, ContainerInline container)
    {
        foreach (var i in container) { var x = ToInline(i); if (x != null) target.Add(x); }
    }

    WpfInline? ToInline(MdInline i)
    {
        switch (i)
        {
            case LiteralInline l: return new Run(l.Content.ToString());
            case CodeInline c:
            {
                var r = new Run(c.Content) { FontSize = 13 };
                r.SetResourceReference(Run.FontFamilyProperty, "MonoFont");
                r.SetResourceReference(Run.BackgroundProperty, "Surface");
                return r;
            }
            case EmphasisInline e:
            {
                Span s = e.DelimiterChar == '~' ? new Span { TextDecorations = TextDecorations.Strikethrough }
                    : e.DelimiterCount >= 2 ? new Bold() : new Italic();
                AddInlines(s.Inlines, e);
                return s;
            }
            case LinkInline link when link.IsImage: return new Run("[görsel: " + link.Url + "]");
            case LinkInline link:
            {
                var h = Link(link.Url);
                AddInlines(h.Inlines, link);
                return h;
            }
            case AutolinkInline a:
            {
                var h = Link(a.Url);
                h.Inlines.Add(new Run(a.Url));
                return h;
            }
            case LineBreakInline br: return br.IsHard ? new LineBreak() : new Run(" ");
            case HtmlEntityInline he: return new Run(he.Transcoded.ToString());
            case HtmlInline html: return new Run(html.Tag);
            case ContainerInline ci: { var s = new Span(); AddInlines(s.Inlines, ci); return s; }
            default: return null;
        }
    }

    static Hyperlink Link(string? url)
    {
        var h = new Hyperlink { Cursor = System.Windows.Input.Cursors.Hand };
        h.SetResourceReference(Hyperlink.ForegroundProperty, "Text");
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
        {
            h.NavigateUri = u;
            h.ToolTip = u.ToString();
            h.RequestNavigate += (_, e) => { Process.Start(new ProcessStartInfo(e.Uri.ToString()) { UseShellExecute = true }); e.Handled = true; };
        }
        return h;
    }
}
