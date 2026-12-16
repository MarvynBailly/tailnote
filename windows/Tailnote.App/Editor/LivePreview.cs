using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Tailnote.App.Editor;

/// <summary>
/// Turns an AvalonEdit TextEditor into the Live preview (marks hidden except on the caret line)
/// or the raw side of Split (monospace, colored marks).
/// </summary>
public sealed class LivePreview
{
    public const double BodySize = 15;
    public const double CodeSize = 13.5;
    /// <summary>Inset of code text inside its background band.</summary>
    public const double CodeInset = 12;

    private readonly TextEditor _editor;
    private readonly LiveColorizer _colorizer;
    private readonly LiveGenerator _generator;
    private readonly LiveBackground _background;
    private bool _live = true;

    public MarkdownModel Model { get; private set; } = MarkdownModel.Empty;
    public int CaretLine { get; private set; } = -1;
    public bool Live
    {
        get => _live;
        set
        {
            _live = value;
            ApplyFonts();
            _editor.TextArea.TextView.Redraw();
        }
    }

    /// <summary>Maps an image URL in the note to a file on disk (or null).</summary>
    public Func<string, string?> ResolveImage { get; set; } = _ => null;
    public Func<string, bool> WikiExists { get; set; } = _ => true;

    public FontFamily Sans { get; }
    public FontFamily Mono { get; }

    public static readonly Brush TextBrush = Frozen("#E6E8EB");
    public static readonly Brush BodyBrush = Frozen("#D5DAE0");
    public static readonly Brush MutedBrush = Frozen("#A3ACB6");
    public static readonly Brush SyntaxBrush = Frozen("#8A939D");
    public static readonly Brush AccentBrush = Frozen("#6CB6FF");
    public static readonly Brush AccentDimBrush = Frozen("#806CB6FF");
    public static readonly Brush RaisedBrush = Frozen("#20262D");
    public static readonly Brush CodeBgBrush = Frozen("#111418");
    public static readonly Brush BorderBrush = Frozen("#2F3640");
    public static readonly Brush QuoteBarBrush = Frozen("#4C5664");

    public static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public LivePreview(TextEditor editor, FontFamily sans, FontFamily mono)
    {
        _editor = editor;
        Sans = sans;
        Mono = mono;
        _colorizer = new LiveColorizer(this);
        _generator = new LiveGenerator(this);
        _background = new LiveBackground(this);
        var tv = editor.TextArea.TextView;
        tv.LineTransformers.Add(_colorizer);
        tv.ElementGenerators.Add(_generator);
        tv.BackgroundRenderers.Add(_background);
        editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaretLine();
        editor.TextChanged += (_, _) => Rebuild();
        editor.DocumentChanged += (_, _) => Rebuild();
        tv.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1 && Model.Replacements.Any(r => r.Kind == ReplaceKind.Images))
                tv.Redraw();
        };
        ApplyFonts();
    }

    private void ApplyFonts()
    {
        _editor.FontFamily = _live ? Sans : Mono;
        _editor.FontSize = _live ? BodySize : CodeSize;
        _editor.WordWrap = true;
    }

    public void Rebuild()
    {
        Model = MarkdownModel.Build(_editor.Document.Text, WikiExists);
        CaretLine = _editor.TextArea.Caret.Line;
        _editor.TextArea.TextView.Redraw();
    }

    private void UpdateCaretLine()
    {
        int line = _editor.TextArea.Caret.Line;
        if (line == CaretLine) return;
        var old = CaretLine;
        CaretLine = line;
        var doc = _editor.Document;
        var tv = _editor.TextArea.TextView;
        if (old >= 1 && old <= doc.LineCount) tv.Redraw(doc.GetLineByNumber(old));
        if (line >= 1 && line <= doc.LineCount) tv.Redraw(doc.GetLineByNumber(line));
        tv.InvalidateLayer(KnownLayer.Background);
    }

    public bool IsCaretLine(int line) => _live && line == CaretLine;

    internal void ToggleTask(Replacement r)
    {
        var doc = _editor.Document;
        if (r.Start + 1 >= doc.TextLength) return;
        var c = doc.GetCharAt(r.Start + 1);
        doc.Replace(r.Start + 1, 1, c == ' ' ? "x" : " ");
    }

    internal double AvailableWidth()
    {
        var w = _editor.TextArea.TextView.ActualWidth;
        return w > 40 ? w - 6 : 600;
    }

    internal TextEditor Editor => _editor;

    // ------------------------------------------------------------ images

    private static readonly Dictionary<string, (DateTime Stamp, BitmapSource Image)> ImageCache = new(StringComparer.OrdinalIgnoreCase);

    public static BitmapSource? LoadImage(string file)
    {
        try
        {
            var fi = new FileInfo(file);
            if (!fi.Exists) return null;
            if (ImageCache.TryGetValue(file, out var c) && c.Stamp == fi.LastWriteTimeUtc) return c.Image;
            var bmp = new BitmapImage();
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = fs;
                bmp.EndInit();
            }
            bmp.Freeze();
            ImageCache[file] = (fi.LastWriteTimeUtc, bmp);
            return bmp;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal UIElement BuildImages(IEnumerable<string> urls)
    {
        double width = AvailableWidth();
        var panel = new StackPanel { Width = width, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var url in urls)
        {
            var file = ResolveImage(url);
            var img = file != null ? LoadImage(file) : null;
            if (img == null)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "image not found: " + url,
                    Foreground = SyntaxBrush,
                    FontFamily = Mono,
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 2),
                });
                continue;
            }
            double natural = img.PixelWidth * 96.0 / Math.Max(1, img.DpiX > 1 ? img.DpiX : 96);
            panel.Children.Add(new Image
            {
                Source = img,
                Stretch = Stretch.Uniform,
                MaxWidth = Math.Min(width, natural),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 2),
            });
        }
        return panel;
    }
}

/// <summary>Heading sizes, bold/italic, code, links; marks in text.syntax where they are shown.</summary>
internal sealed class LiveColorizer : DocumentColorizingTransformer
{
    private readonly LivePreview _p;
    public LiveColorizer(LivePreview p) => _p = p;

    protected override void ColorizeLine(DocumentLine line)
    {
        var m = _p.Model;
        int ln = line.LineNumber, ls = line.Offset, le = line.EndOffset;
        bool live = _p.Live;
        var mono = new Typeface(_p.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        if (le > ls)
        {
            if (live) Change(ls, le, e => e.TextRunProperties.SetForegroundBrush(LivePreview.BodyBrush));
            if (m.CodeLines.Contains(ln) || m.TableLines.Contains(ln))
            {
                Change(ls, le, e =>
                {
                    e.TextRunProperties.SetTypeface(mono);
                    if (live) e.TextRunProperties.SetFontRenderingEmSize(LivePreview.CodeSize);
                    e.TextRunProperties.SetForegroundBrush(LivePreview.BodyBrush);
                });
            }
            if (m.HeadingLines.TryGetValue(ln, out var level))
            {
                double size = level switch { 1 => 24, 2 => 20, 3 => 17, _ => 15.5 };
                Change(ls, le, e =>
                {
                    if (live)
                    {
                        e.TextRunProperties.SetFontRenderingEmSize(size);
                        e.TextRunProperties.SetTypeface(new Typeface(_p.Sans, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal));
                    }
                    else e.TextRunProperties.SetTypeface(new Typeface(_p.Mono, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal));
                    e.TextRunProperties.SetForegroundBrush(LivePreview.TextBrush);
                });
            }
            if (m.QuoteLines.Contains(ln) && live)
                Change(ls, le, e => e.TextRunProperties.SetForegroundBrush(LivePreview.MutedBrush));
        }

        foreach (var s in m.Styles)
        {
            if (s.Start > le) break;
            if (s.End <= ls) continue;
            int a = Math.Max(s.Start, ls), b = Math.Min(s.End, le);
            if (b <= a) continue;
            Change(a, b, e => ApplyStyle(e, s.Kind, live));
        }

        bool showMarks = !live || _p.IsCaretLine(ln);
        foreach (var (start, end) in m.Marks)
        {
            if (start > le) break;
            if (end <= ls) continue;
            int a = Math.Max(start, ls), b = Math.Min(end, le);
            if (b <= a) continue;
            if (showMarks)
            {
                Change(a, b, e =>
                {
                    e.TextRunProperties.SetForegroundBrush(LivePreview.SyntaxBrush);
                    e.TextRunProperties.SetTextDecorations(new TextDecorationCollection());
                    var tf = e.TextRunProperties.Typeface;
                    e.TextRunProperties.SetTypeface(new Typeface(_p.Mono, FontStyles.Normal, tf.Weight, FontStretches.Normal));
                    if (live) e.TextRunProperties.SetFontRenderingEmSize(Math.Max(LivePreview.CodeSize, e.TextRunProperties.FontRenderingEmSize * 0.9));
                });
            }
            else
            {
                // Bullets stay visible (as •) off the caret line.
                Change(a, b, e => e.TextRunProperties.SetForegroundBrush(LivePreview.SyntaxBrush));
            }
        }
    }

    private void Change(int a, int b, Action<VisualLineElement> act)
    {
        if (b > a) ChangeLinePart(a, b, act);
    }

    private void ApplyStyle(VisualLineElement e, StyleKind kind, bool live)
    {
        var p = e.TextRunProperties;
        var tf = p.Typeface;
        switch (kind)
        {
            case StyleKind.Bold:
                p.SetTypeface(new Typeface(tf.FontFamily, tf.Style, FontWeights.Bold, tf.Stretch));
                if (live) p.SetForegroundBrush(LivePreview.TextBrush);
                break;
            case StyleKind.Italic:
                p.SetTypeface(new Typeface(tf.FontFamily, FontStyles.Italic, tf.Weight, tf.Stretch));
                break;
            case StyleKind.Strike:
                p.SetTextDecorations(TextDecorations.Strikethrough);
                break;
            case StyleKind.Code:
                p.SetTypeface(new Typeface(_p.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal));
                if (live) p.SetFontRenderingEmSize(LivePreview.CodeSize);
                p.SetBackgroundBrush(LivePreview.CodeBgBrush);
                p.SetForegroundBrush(LivePreview.TextBrush);
                break;
            case StyleKind.Link:
            case StyleKind.WikiLink:
                p.SetForegroundBrush(LivePreview.AccentBrush);
                break;
            case StyleKind.WikiLinkMissing:
                p.SetForegroundBrush(LivePreview.AccentDimBrush);
                break;
            case StyleKind.TaskDone:
                if (live)
                {
                    p.SetForegroundBrush(LivePreview.MutedBrush);
                    p.SetTextDecorations(TextDecorations.Strikethrough);
                }
                break;
        }
    }
}

/// <summary>Hides marks off the caret line, draws task boxes and bullets, and puts images under their line.</summary>
internal sealed class LiveGenerator : VisualLineElementGenerator
{
    private readonly LivePreview _p;
    public LiveGenerator(LivePreview p) => _p = p;

    private bool Active(Replacement r) =>
        r.Kind == ReplaceKind.CodeIndent || (_p.Live && (r.Kind == ReplaceKind.Images || !_p.IsCaretLine(r.Line)));

    public override int GetFirstInterestedOffset(int startOffset)
    {
        int end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        foreach (var r in _p.Model.Replacements)
        {
            if (r.Start < startOffset) continue;
            if (r.Start > end) return -1;
            if (r.Start + r.Length > end && r.Length > 0) continue;
            if (Active(r)) return r.Start;
        }
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        var doc = CurrentContext.Document;
        foreach (var r in _p.Model.Replacements)
        {
            if (r.Start < offset) continue;
            if (r.Start > offset) break;
            if (!Active(r)) continue;
            if (r.Start + r.Length > doc.TextLength) return null;
            switch (r.Kind)
            {
                case ReplaceKind.Hide:
                    return new HiddenElement(r.Length);
                case ReplaceKind.Bullet:
                    return new FormattedTextElement("•", 1);
                case ReplaceKind.Checkbox:
                    return new InlineObjectElement(r.Length, MakeCheckbox(r));
                case ReplaceKind.Images:
                    return new InlineObjectElement(0, _p.BuildImages(r.Urls!));
                case ReplaceKind.CodeIndent:
                    return new InlineObjectElement(0, new FrameworkElement { Width = LivePreview.CodeInset, Height = 1 });
                case ReplaceKind.QuoteBar:
                    return new InlineObjectElement(r.Length, new Border
                    {
                        Width = 3,
                        Height = 20,
                        Background = LivePreview.QuoteBarBrush,
                        Margin = new Thickness(0, 0, 12, -5),
                    });
            }
        }
        return null;
    }

    private FrameworkElement MakeCheckbox(Replacement r)
    {
        var box = new Border
        {
            Width = 15,
            Height = 15,
            CornerRadius = new CornerRadius(3.5),
            BorderThickness = new Thickness(1.5),
            BorderBrush = r.Checked ? LivePreview.AccentBrush : LivePreview.MutedBrush,
            Background = r.Checked ? LivePreview.AccentBrush : Brushes.Transparent,
            Margin = new Thickness(1, 0, 7, -2),
            Cursor = Cursors.Hand,
            ToolTip = r.Checked ? "Mark as not done" : "Mark as done",
        };
        if (r.Checked)
        {
            box.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M3,7.2 L5.8,10 L11,4.2"),
                Stroke = LivePreview.CodeBgBrush,
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Margin = new Thickness(-1.5, -1.5, 0, 0),
            };
        }
        box.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _p.ToggleTask(r);
        };
        return box;
    }
}

/// <summary>A run of Markdown marks that takes no space.</summary>
internal sealed class HiddenElement : VisualLineElement
{
    public HiddenElement(int documentLength) : base(1, documentLength) { }

    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) => new TextHidden(1);

    public override bool IsWhitespace(int visualColumn) => true;
}

/// <summary>Caret line band, code block backgrounds, quote bars and rules.</summary>
internal sealed class LiveBackground : IBackgroundRenderer
{
    private readonly LivePreview _p;
    private static readonly Pen RulePen = new(LivePreview.BorderBrush, 1);

    public LiveBackground(LivePreview p) => _p = p;

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        var m = _p.Model;
        double w = textView.ActualWidth;
        foreach (var vl in textView.VisualLines)
        {
            int ln = vl.FirstDocumentLine.LineNumber;
            double top = vl.VisualTop - textView.VerticalOffset;
            double h = vl.Height;
            if (m.CodeLines.Contains(ln))
                dc.DrawRectangle(LivePreview.CodeBgBrush, null, new Rect(0, top, w, h));
            if (_p.Live && m.RuleLines.Contains(ln) && !_p.IsCaretLine(ln))
            {
                double y = Math.Round(top + h / 2) + 0.5;
                dc.DrawLine(RulePen, new Point(0, y), new Point(w, y));
            }
            if (_p.IsCaretLine(ln))
            {
                double bandH = vl.TextLines.Count > 1 && m.Replacements.Any(r => r.Kind == ReplaceKind.Images && r.Line == ln)
                    ? vl.TextLines.Take(vl.TextLines.Count - 1).Sum(t => t.Height)
                    : h;
                dc.DrawRectangle(LivePreview.RaisedBrush, null, new Rect(0, top, w, bandH));
            }
        }
    }
}
