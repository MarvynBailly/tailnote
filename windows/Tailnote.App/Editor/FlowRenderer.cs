using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WBlock = System.Windows.Documents.Block;
using WInline = System.Windows.Documents.Inline;
using WTable = System.Windows.Documents.Table;
using WList = System.Windows.Documents.List;

namespace Tailnote.App.Editor;

/// <summary>Renders a note body to a native FlowDocument (Split view, history preview).</summary>
public sealed partial class FlowRenderer
{
    private const string WikiScheme = "tailnote-wiki:";
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UsePipeTables()
        .UseAutoLinks()
        .Build();

    public FontFamily Sans { get; init; } = new("Segoe UI");
    public FontFamily Mono { get; init; } = new("Consolas");
    public Func<string, string?> ResolveImage { get; init; } = _ => null;
    public Func<string, bool> WikiExists { get; init; } = _ => true;
    /// <summary>Called when a link is clicked: (target, isWiki).</summary>
    public Action<string, bool>? OpenLink { get; init; }
    public double MaxImageWidth { get; set; } = 560;

    public FlowDocument Render(string markdown)
    {
        var doc = new FlowDocument
        {
            FontFamily = Sans,
            FontSize = LivePreview.BodySize,
            Foreground = LivePreview.BodyBrush,
            Background = Brushes.Transparent,
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left,
            LineHeight = 23,
        };
        MarkdownDocument md;
        try { md = Markdown.Parse(RewriteWikiLinks(markdown), Pipeline); }
        catch (Exception) { md = Markdown.Parse(markdown); }
        foreach (var b in md) AddBlock(doc.Blocks, b, 0);
        return doc;
    }

    [GeneratedRegex(@"^(\s*)(`{3,}|~{3,})")]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"(`+)[^`\n]*?\1")]
    private static partial Regex CodeSpanRegex();

    /// <summary>[[Target|Text]] becomes [Text](tailnote-wiki:Target) outside code, so Markdig keeps it in one piece.</summary>
    private static string RewriteWikiLinks(string text)
    {
        if (!text.Contains("[[")) return text;
        var sb = new StringBuilder(text.Length + 32);
        bool inFence = false;
        foreach (var rawLine in text.Split('\n'))
        {
            if (sb.Length > 0) sb.Append('\n');
            if (FenceRegex().IsMatch(rawLine)) { inFence = !inFence; sb.Append(rawLine); continue; }
            if (inFence || !rawLine.Contains("[[")) { sb.Append(rawLine); continue; }
            var codes = CodeSpanRegex().Matches(rawLine).Select(m => (m.Index, m.Index + m.Length)).ToList();
            int pos = 0;
            foreach (var wl in Tailnote.Core.Links.FindWikiLinks(rawLine))
            {
                if (codes.Any(c => wl.Start < c.Item2 && wl.Start + wl.Length > c.Item1)) continue;
                sb.Append(rawLine, pos, wl.Start - pos);
                var display = wl.Display.Replace("[", "\\[").Replace("]", "\\]");
                sb.Append('[').Append(display).Append("](<").Append(WikiScheme).Append(wl.Target.Replace(">", "")).Append(">)");
                pos = wl.Start + wl.Length;
            }
            sb.Append(rawLine, pos, rawLine.Length - pos);
        }
        return sb.ToString();
    }

    private void AddBlock(BlockCollection target, MdBlock block, int depth)
    {
        switch (block)
        {
            case HeadingBlock h:
                {
                    var p = new Paragraph
                    {
                        FontSize = h.Level switch { 1 => 24, 2 => 20, 3 => 17, _ => 15.5 },
                        FontWeight = FontWeights.SemiBold,
                        Foreground = LivePreview.TextBrush,
                        Margin = new Thickness(0, h.Level <= 2 ? 18 : 12, 0, 6),
                        LineHeight = double.NaN,
                    };
                    AddInlines(p.Inlines, h.Inline);
                    target.Add(p);
                    break;
                }
            case ParagraphBlock pb:
                {
                    var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
                    AddInlines(p.Inlines, pb.Inline);
                    target.Add(p);
                    break;
                }
            case FencedCodeBlock or CodeBlock:
                {
                    var cb = (LeafBlock)block;
                    var text = string.Join("\n", cb.Lines.Lines.Take(cb.Lines.Count).Select(l => l.ToString()));
                    var p = new Paragraph(new Run(text))
                    {
                        FontFamily = Mono,
                        FontSize = LivePreview.CodeSize,
                        Foreground = LivePreview.TextBrush,
                        Background = LivePreview.CodeBgBrush,
                        Padding = new Thickness(12, 10, 12, 10),
                        Margin = new Thickness(0, 2, 0, 12),
                        LineHeight = 20,
                    };
                    target.Add(p);
                    break;
                }
            case QuoteBlock q:
                {
                    var s = new Section
                    {
                        BorderBrush = LivePreview.Frozen("#3A424D"),
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(12, 0, 0, 0),
                        Margin = new Thickness(0, 0, 0, 10),
                        Foreground = LivePreview.MutedBrush,
                    };
                    foreach (var b in q) AddBlock(s.Blocks, b, depth);
                    if (s.Blocks.LastBlock is { } last) last.Margin = new Thickness(0);
                    target.Add(s);
                    break;
                }
            case ListBlock lb:
                {
                    var list = new WList
                    {
                        MarkerStyle = lb.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 0, 0, 10),
                        Padding = new Thickness(22, 0, 0, 0),
                    };
                    if (lb.IsOrdered && int.TryParse(lb.OrderedStart, out var st)) list.StartIndex = st;
                    bool allTasks = !lb.IsOrdered && lb.All(i => IsTask(i as ListItemBlock));
                    if (allTasks) { list.MarkerStyle = TextMarkerStyle.None; list.Padding = new Thickness(2, 0, 0, 0); }
                    foreach (var item in lb.OfType<ListItemBlock>())
                    {
                        var li = new ListItem();
                        foreach (var b in item) AddBlock(li.Blocks, b, depth + 1);
                        foreach (var p in li.Blocks.OfType<Paragraph>()) p.Margin = new Thickness(0, 0, 0, 2);
                        list.ListItems.Add(li);
                    }
                    target.Add(list);
                    break;
                }
            case ThematicBreakBlock:
                target.Add(new BlockUIContainer(new Border
                {
                    Height = 1,
                    Background = LivePreview.BorderBrush,
                    Margin = new Thickness(0, 8, 0, 8),
                }));
                break;
            case MdTable t:
                target.Add(RenderTable(t));
                break;
            case HtmlBlock html:
                target.Add(new Paragraph(new Run(html.Lines.ToString()))
                {
                    FontFamily = Mono,
                    FontSize = LivePreview.CodeSize,
                    Foreground = LivePreview.SyntaxBrush,
                });
                break;
            case LinkReferenceDefinitionGroup:
                break;
            case ContainerBlock cbk:
                foreach (var b in cbk) AddBlock(target, b, depth);
                break;
            case LeafBlock leaf when leaf.Inline != null:
                {
                    var p = new Paragraph();
                    AddInlines(p.Inlines, leaf.Inline);
                    target.Add(p);
                    break;
                }
        }
    }

    private static bool IsTask(ListItemBlock? item) =>
        item?.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList };

    private WTable RenderTable(MdTable t)
    {
        var table = new WTable { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 12), BorderBrush = LivePreview.BorderBrush, BorderThickness = new Thickness(1, 1, 0, 0) };
        int cols = t.OfType<MdTableRow>().Select(r => r.Count).DefaultIfEmpty(1).Max();
        for (int i = 0; i < cols; i++) table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var row in t.OfType<MdTableRow>())
        {
            var tr = new System.Windows.Documents.TableRow();
            foreach (var cell in row.OfType<MdTableCell>())
            {
                var tc = new System.Windows.Documents.TableCell
                {
                    BorderBrush = LivePreview.BorderBrush,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(8, 4, 8, 4),
                };
                foreach (var b in cell) AddBlock(tc.Blocks, b, 0);
                foreach (var p in tc.Blocks.OfType<Paragraph>()) p.Margin = new Thickness(0);
                if (row.IsHeader) { tc.FontWeight = FontWeights.SemiBold; tc.Foreground = LivePreview.TextBrush; }
                tr.Cells.Add(tc);
            }
            group.Rows.Add(tr);
        }
        table.RowGroups.Add(group);
        return table;
    }

    private void AddInlines(InlineCollection target, ContainerInline? container)
    {
        if (container == null) return;
        foreach (var inline in container) AddInline(target, inline);
    }

    private void AddInline(InlineCollection target, MdInline inline)
    {
        switch (inline)
        {
            case LiteralInline lit:
                target.Add(new Run(lit.Content.ToString()));
                break;
            case EmphasisInline em:
                {
                    Span span = em.DelimiterChar == '~'
                        ? new Span { TextDecorations = TextDecorations.Strikethrough }
                        : em.DelimiterCount >= 2 ? new Bold { Foreground = LivePreview.TextBrush } : new Italic();
                    AddInlines(span.Inlines, em);
                    target.Add(span);
                    break;
                }
            case CodeInline code:
                target.Add(new Run(code.Content)
                {
                    FontFamily = Mono,
                    FontSize = LivePreview.CodeSize,
                    Background = LivePreview.CodeBgBrush,
                    Foreground = LivePreview.TextBrush,
                });
                break;
            case TaskList task:
                target.Add(new InlineUIContainer(TaskBox(task.Checked)) { BaselineAlignment = BaselineAlignment.Center });
                break;
            case LinkInline link when link.IsImage:
                {
                    var file = ResolveImage(link.Url ?? "");
                    var img = file != null ? LivePreview.LoadImage(file) : null;
                    if (img == null)
                    {
                        target.Add(new Run("image not found: " + link.Url) { Foreground = LivePreview.SyntaxBrush, FontFamily = Mono, FontSize = 12 });
                        break;
                    }
                    double natural = img.PixelWidth * 96.0 / Math.Max(1, img.DpiX > 1 ? img.DpiX : 96);
                    target.Add(new InlineUIContainer(new Image
                    {
                        Source = img,
                        Stretch = Stretch.Uniform,
                        MaxWidth = Math.Min(MaxImageWidth, natural),
                        Margin = new Thickness(0, 4, 0, 4),
                    }));
                    break;
                }
            case LinkInline link:
                {
                    var url = link.Url ?? "";
                    bool wiki = url.StartsWith(WikiScheme, StringComparison.Ordinal);
                    var targetUrl = wiki ? url[WikiScheme.Length..] : url;
                    var h = new Hyperlink
                    {
                        Foreground = wiki && !WikiExists(targetUrl) ? LivePreview.AccentDimBrush : LivePreview.AccentBrush,
                        TextDecorations = null,
                        Cursor = System.Windows.Input.Cursors.Hand,
                        ToolTip = targetUrl,
                    };
                    h.Click += (_, _) => OpenLink?.Invoke(targetUrl, wiki);
                    AddInlines(h.Inlines, link);
                    if (h.Inlines.Count == 0) h.Inlines.Add(new Run(targetUrl));
                    target.Add(h);
                    break;
                }
            case AutolinkInline al:
                {
                    var h = new Hyperlink(new Run(al.Url)) { Foreground = LivePreview.AccentBrush, TextDecorations = null, Cursor = System.Windows.Input.Cursors.Hand };
                    var u = al.IsEmail ? "mailto:" + al.Url : al.Url;
                    h.Click += (_, _) => OpenLink?.Invoke(u, false);
                    target.Add(h);
                    break;
                }
            case LineBreakInline lb:
                if (lb.IsHard) target.Add(new LineBreak());
                else target.Add(new Run(" "));
                break;
            case HtmlInline html:
                target.Add(new Run(html.Tag) { Foreground = LivePreview.SyntaxBrush });
                break;
            case HtmlEntityInline ent:
                target.Add(new Run(ent.Transcoded.ToString()));
                break;
            case ContainerInline ci:
                AddInlines(target, ci);
                break;
        }
    }

    private static FrameworkElement TaskBox(bool done)
    {
        var box = new Border
        {
            Width = 15,
            Height = 15,
            CornerRadius = new CornerRadius(3.5),
            BorderThickness = new Thickness(1.5),
            BorderBrush = done ? LivePreview.AccentBrush : LivePreview.MutedBrush,
            Background = done ? LivePreview.AccentBrush : Brushes.Transparent,
            Margin = new Thickness(0, 0, 8, 0),
        };
        if (done)
            box.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M3,7.2 L5.8,10 L11,4.2"),
                Stroke = LivePreview.CodeBgBrush,
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Margin = new Thickness(-1.5, -1.5, 0, 0),
            };
        return box;
    }
}
