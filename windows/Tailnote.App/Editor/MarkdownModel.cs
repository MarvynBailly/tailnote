using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Tailnote.Core;

namespace Tailnote.App.Editor;

public enum StyleKind { Bold, Italic, Strike, Code, Link, WikiLink, WikiLinkMissing, TaskDone }

public readonly record struct StyleRange(int Start, int End, StyleKind Kind);

public enum ReplaceKind { Hide, Checkbox, Bullet, Images, QuoteBar, CodeIndent }

public sealed class Replacement
{
    public int Start;
    public int Length;
    public ReplaceKind Kind;
    public int Line;
    public bool Checked;
    public List<string>? Urls;
}

public sealed record LinkTarget(int Start, int End, string Target, bool IsWiki);

/// <summary>
/// What the live preview needs to know about a note body, built from the Markdig syntax tree
/// (with precise source positions) plus the [[wiki links]] that Markdig does not know.
/// </summary>
public sealed class MarkdownModel
{
    public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UsePipeTables()
        .UseAutoLinks()
        .Build();

    public List<StyleRange> Styles { get; } = new();
    /// <summary>Markdown marks, shown in text.syntax on the caret line (and in raw mode).</summary>
    public List<(int Start, int End)> Marks { get; } = new();
    /// <summary>Sorted, non-overlapping replacements for the live preview.</summary>
    public List<Replacement> Replacements { get; private set; } = new();
    public Dictionary<int, int> HeadingLines { get; } = new();
    public HashSet<int> CodeLines { get; } = new();
    public HashSet<int> FenceLines { get; } = new();
    public HashSet<int> QuoteLines { get; } = new();
    public HashSet<int> RuleLines { get; } = new();
    public HashSet<int> TableLines { get; } = new();
    public List<LinkTarget> Links { get; } = new();

    private int[] _lineStarts = { 0 };
    private string _text = "";

    public static readonly MarkdownModel Empty = new();

    public int LineOf(int offset)
    {
        int i = Array.BinarySearch(_lineStarts, offset);
        if (i < 0) i = ~i - 1;
        return i + 1;
    }

    private int LineStart(int line) => _lineStarts[Math.Clamp(line - 1, 0, _lineStarts.Length - 1)];

    private int LineEnd(int line)
    {
        int next = line < _lineStarts.Length ? _lineStarts[line] : _text.Length + 1;
        int end = next - 1; // the '\n'
        if (end > 0 && end <= _text.Length && _text[end - 1] == '\r') end--;
        return Math.Min(end, _text.Length);
    }

    public static MarkdownModel Build(string text, Func<string, bool> wikiExists)
    {
        var m = new MarkdownModel { _text = text };
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1);
        m._lineStarts = starts.ToArray();
        var hides = new List<Replacement>();
        var codeRanges = new List<(int, int)>();

        MarkdownDocument doc;
        try { doc = Markdown.Parse(text, Pipeline); }
        catch (Exception) { return m; }

        foreach (var block in doc.Descendants<Block>())
        {
            switch (block)
            {
                case HeadingBlock h:
                    {
                        int first = m.LineOf(h.Span.Start);
                        int last = m.LineOf(Math.Max(h.Span.Start, h.Span.End));
                        for (int l = first; l <= last; l++) m.HeadingLines[l] = h.Level;
                        if (!h.IsSetext)
                        {
                            int contentStart = h.Inline?.FirstChild?.Span.Start ?? m.LineEnd(first);
                            if (contentStart < h.Span.Start) contentStart = m.LineEnd(first);
                            m.AddMark(h.Span.Start, contentStart, hides, first);
                        }
                        else
                        {
                            // underline (=== or ---) is the last line of the block
                            int ul = m.LineOf(h.Span.End);
                            m.AddMark(m.LineStart(ul), m.LineEnd(ul), hides, ul);
                        }
                        break;
                    }
                case FencedCodeBlock f:
                    {
                        int first = m.LineOf(f.Span.Start), last = m.LineOf(f.Span.End);
                        for (int l = first; l <= last; l++) m.CodeLines.Add(l);
                        m.FenceLines.Add(first);
                        m.Marks.Add((m.LineStart(first), m.LineEnd(first)));
                        int lastLineText = m.LineEnd(last) - m.LineStart(last);
                        if (last > first && lastLineText > 0 && text.AsSpan(m.LineStart(last), lastLineText).TrimStart().StartsWith(f.FencedChar.ToString()))
                        {
                            m.FenceLines.Add(last);
                            m.Marks.Add((m.LineStart(last), m.LineEnd(last)));
                        }
                        codeRanges.Add((f.Span.Start, f.Span.End + 1));
                        break;
                    }
                case CodeBlock c:
                    {
                        int first = m.LineOf(c.Span.Start), last = m.LineOf(c.Span.End);
                        for (int l = first; l <= last; l++) m.CodeLines.Add(l);
                        codeRanges.Add((c.Span.Start, c.Span.End + 1));
                        break;
                    }
                case QuoteBlock q:
                    {
                        int first = m.LineOf(q.Span.Start), last = m.LineOf(q.Span.End);
                        for (int l = first; l <= last; l++)
                        {
                            m.QuoteLines.Add(l);
                            int s = m.LineStart(l), e = m.LineEnd(l), i = s;
                            while (i < e && text[i] == ' ') i++;
                            if (i < e && text[i] == '>')
                            {
                                int j = i + 1;
                                if (j < e && text[j] == ' ') j++;
                                m.Marks.Add((i, j));
                                hides.Add(new Replacement { Start = i, Length = j - i, Kind = ReplaceKind.QuoteBar, Line = l });
                            }
                        }
                        break;
                    }
                case ThematicBreakBlock t:
                    {
                        int l = m.LineOf(t.Span.Start);
                        m.RuleLines.Add(l);
                        m.AddMark(m.LineStart(l), m.LineEnd(l), hides, l);
                        break;
                    }
                case Table tb:
                    {
                        int first = m.LineOf(tb.Span.Start), last = m.LineOf(tb.Span.End);
                        for (int l = first; l <= last; l++) m.TableLines.Add(l);
                        break;
                    }
                case ListItemBlock li when li.Parent is ListBlock { IsOrdered: false }:
                    {
                        int bullet = li.Span.Start;
                        if (bullet >= text.Length || "-*+".IndexOf(text[bullet]) < 0) break;
                        int line = m.LineOf(bullet);
                        var task = (li.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild as TaskList;
                        if (task != null && m.LineOf(task.Span.Start) == line)
                        {
                            m.AddMark(bullet, task.Span.Start, hides, line);
                            m.Marks.Add((task.Span.Start, task.Span.End + 1));
                            hides.Add(new Replacement
                            {
                                Start = task.Span.Start, Length = task.Span.Length, Kind = ReplaceKind.Checkbox,
                                Line = line, Checked = task.Checked,
                            });
                            if (task.Checked)
                            {
                                var para = (ParagraphBlock)li.First();
                                int end = para.Span.End + 1, from = task.Span.End + 1;
                                while (from < end && from < text.Length && text[from] == ' ') from++;
                                if (from < end) m.Styles.Add(new StyleRange(from, end, StyleKind.TaskDone));
                            }
                        }
                        else
                        {
                            m.Marks.Add((bullet, bullet + 1));
                            hides.Add(new Replacement { Start = bullet, Length = 1, Kind = ReplaceKind.Bullet, Line = line });
                        }
                        break;
                    }
            }
        }

        foreach (var inline in doc.Descendants<Inline>())
        {
            switch (inline)
            {
                case EmphasisInline em:
                    {
                        int n = em.DelimiterCount;
                        int s = em.Span.Start, e = em.Span.End + 1;
                        if (e - s < 2 * n) break;
                        var kind = em.DelimiterChar == '~' ? StyleKind.Strike : (n >= 2 ? StyleKind.Bold : StyleKind.Italic);
                        m.Styles.Add(new StyleRange(s + n, e - n, kind));
                        m.AddMark(s, s + n, hides, m.LineOf(s));
                        m.AddMark(e - n, e, hides, m.LineOf(e - 1));
                        break;
                    }
                case CodeInline ci:
                    {
                        int n = ci.DelimiterCount, s = ci.Span.Start, e = ci.Span.End + 1;
                        if (e - s < 2 * n) break;
                        m.Styles.Add(new StyleRange(s + n, e - n, StyleKind.Code));
                        m.AddMark(s, s + n, hides, m.LineOf(s));
                        m.AddMark(e - n, e, hides, m.LineOf(e - 1));
                        codeRanges.Add((s, e));
                        break;
                    }
                case LinkInline link when link.IsImage:
                    {
                        int s = link.Span.Start, e = link.Span.End + 1;
                        int line = m.LineOf(s);
                        m.AddMark(s, e, hides, line);
                        var url = link.Url ?? "";
                        var existing = hides.FirstOrDefault(r => r.Kind == ReplaceKind.Images && r.Line == line);
                        if (existing != null) existing.Urls!.Add(url);
                        else hides.Add(new Replacement { Start = m.LineEnd(line), Length = 0, Kind = ReplaceKind.Images, Line = line, Urls = new List<string> { url } });
                        break;
                    }
                case LinkInline link when link.IsAutoLink:
                    {
                        int s = link.Span.Start, e = link.Span.End + 1;
                        m.Styles.Add(new StyleRange(s, e, StyleKind.Link));
                        m.Links.Add(new LinkTarget(s, e, link.Url ?? text[s..e], false));
                        break;
                    }
                case LinkInline link:
                    {
                        int s = link.Span.Start, e = link.Span.End + 1;
                        var label = link.LabelSpan;
                        int ls, le;
                        if (!label.IsEmpty && label.Start > s) { ls = label.Start; le = label.End + 1; }
                        else if (link.FirstChild != null) { ls = link.FirstChild.Span.Start; le = (link.LastChild ?? link.FirstChild).Span.End + 1; }
                        else break;
                        if (ls <= s || le > e) break;
                        m.Styles.Add(new StyleRange(ls, le, StyleKind.Link));
                        m.AddMark(s, ls, hides, m.LineOf(s));
                        m.AddMark(le, e, hides, m.LineOf(Math.Max(le, e - 1)));
                        m.Links.Add(new LinkTarget(s, e, link.Url ?? "", false));
                        break;
                    }
                case AutolinkInline al:
                    {
                        int s = al.Span.Start, e = al.Span.End + 1;
                        m.Styles.Add(new StyleRange(s + 1, e - 1, StyleKind.Link));
                        m.AddMark(s, s + 1, hides, m.LineOf(s));
                        m.AddMark(e - 1, e, hides, m.LineOf(s));
                        m.Links.Add(new LinkTarget(s, e, al.IsEmail ? "mailto:" + al.Url : al.Url, false));
                        break;
                    }
            }
        }

        foreach (var wl in Tailnote.Core.Links.FindWikiLinks(text))
        {
            if (codeRanges.Any(r => wl.Start < r.Item2 && wl.Start + wl.Length > r.Item1)) continue;
            int line = m.LineOf(wl.Start);
            if (m.LineOf(wl.Start + wl.Length - 1) != line) continue;
            bool exists = wikiExists(wl.Target);
            m.Styles.Add(new StyleRange(wl.DisplayStart, wl.DisplayStart + wl.DisplayLength, exists ? StyleKind.WikiLink : StyleKind.WikiLinkMissing));
            m.AddMark(wl.Start, wl.DisplayStart, hides, line);
            m.AddMark(wl.DisplayStart + wl.DisplayLength, wl.Start + wl.Length, hides, line);
            m.Links.Add(new LinkTarget(wl.Start, wl.Start + wl.Length, wl.Target, true));
        }

        foreach (var l in m.CodeLines)
            hides.Add(new Replacement { Start = m.LineStart(l), Length = 0, Kind = ReplaceKind.CodeIndent, Line = l });

        // Sort and drop overlaps (an outer hide wins over what is inside it).
        hides.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Length.CompareTo(a.Length));
        var result = new List<Replacement>();
        int covered = -1;
        foreach (var r in hides)
        {
            if (r.Length == 0)
            {
                if (r.Start >= covered || r.Kind is ReplaceKind.Images or ReplaceKind.CodeIndent) result.Add(r);
                continue;
            }
            if (r.Start < covered) continue;
            result.Add(r);
            covered = r.Start + r.Length;
        }
        // zero-length image replacements at a line end must come after any hide ending there
        m.Replacements = result.OrderBy(r => r.Start).ThenBy(r => r.Kind == ReplaceKind.CodeIndent ? 0 : r.Length == 0 ? 2 : 1).ToList();
        m.Styles.Sort((a, b) => a.Start.CompareTo(b.Start));
        m.Marks.Sort((a, b) => a.Start.CompareTo(b.Start));
        return m;
    }

    private void AddMark(int start, int end, List<Replacement> hides, int line)
    {
        if (end <= start) return;
        Marks.Add((start, end));
        hides.Add(new Replacement { Start = start, Length = end - start, Kind = ReplaceKind.Hide, Line = line });
    }

    public LinkTarget? LinkAt(int offset) =>
        Links.FirstOrDefault(l => offset >= l.Start && offset <= l.End);

    public Replacement? TaskOnLine(int line) =>
        Replacements.FirstOrDefault(r => r.Kind == ReplaceKind.Checkbox && r.Line == line);
}
