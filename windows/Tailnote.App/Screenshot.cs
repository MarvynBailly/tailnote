using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tailnote.Core;

namespace Tailnote.App;

/// <summary>A small vault for screenshots and first looks.</summary>
internal static class Sample
{
    public const string MainNote = "Projects/Launcher/Ideas.md";
    public const string ImagePath = "_attachments/2026/12/k3j9x0aa2mzq.png";
    public static readonly string[] Recent = { MainNote, "Projects/Launcher/Release plan.md", "Home/Groceries.md", "Inbox/Call the dentist.md" };
    public static readonly string[] Expanded = { "Projects", "Projects/Launcher", "Home", "Inbox" };

    public const string IdeasBody = """
# Launcher ideas

Notes for the **next release** of the launcher, with *quick* links to [[Release plan]] and [[Roadmap 2027]].

## To do

- [x] Fuzzy search over installed apps
- [ ] Pin apps to the dock with a long press
- [ ] Sync themes through `tailnote`

## Details

- Keep cold start under **200 ms** on the Pixel
- Icon pack ideas: https://github.com/topics/icon-pack
- Ask about ~~widgets~~ the home-screen grid

![](/_attachments/2026/12/k3j9x0aa2mzq.png)

```kotlin
fun launch(app: App) {
    startActivity(app.intent)
}
```

> Ship small, ship often.
""";

    public static void Ensure(DataDirs dirs)
    {
        var root = dirs.Vault;
        if (Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories).Any()) return;
        void Note(string path, string text)
        {
            var abs = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
            File.WriteAllText(abs, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
        }
        Note(MainNote, "---\ncolor: blue\ntags: [launcher, release]\npinned: true\ncreated: 2026-12-10T09:12:00Z\n---\n" + IdeasBody.Replace("\r\n", "\n") + "\n");
        Note("Projects/Launcher/Release plan.md", "---\ncolor: green\ntags: [launcher]\n---\n# Release plan\n\n1. Freeze strings\n2. Beta to testers\n3. Publish on Obtainium\n");
        Note("Projects/Launcher/Ideas (conflict 2026-12-15 phone).md", "# Launcher ideas\n\nEdited on the phone while offline.\n");
        Note("Projects/Tailnote.md", "---\ntags: [tailnote]\n---\nSync over the tailnet. See [[Launcher ideas]].\n");
        Note("Projects/Website/Copy.md", "Landing page copy.\n");
        Note("Home/Groceries.md", "---\ncolor: yellow\npinned: true\ntags: [home]\n---\n- [x] milk\n- [ ] eggs\n- [ ] bread\n");
        Note("Home/Recipes/Pasta al limone.md", "---\ncolor: orange\n---\nLemon, butter, parmesan.\n");
        Note("Home/Car.md", "Tyres in March.\n");
        Note("Inbox/Call the dentist.md", "Tuesday morning.\n");
        Note("Inbox/Book idea.md", "---\ncolor: purple\n---\nA heist in a library.\n");
        Note("Journal/2026-12-15.md", "Quiet day. Finished the hub.\n");
        Note("Reading list.md", "---\ncolor: teal\ntags: [books]\n---\n- [ ] The Dispossessed\n");
        Note("Welcome.md", "Hello from Tailnote.\n");
        var img = Path.Combine(root, ImagePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(img)!);
        File.WriteAllBytes(img, MakeSampleImage());
    }

    /// <summary>A 640×260 picture (sky, hills, sun) drawn with WPF, as PNG.</summary>
    private static byte[] MakeSampleImage()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var sky = new LinearGradientBrush(Color.FromRgb(0x1E, 0x3A, 0x5F), Color.FromRgb(0x6C, 0xB6, 0xFF), 90);
            dc.DrawRectangle(sky, null, new Rect(0, 0, 640, 260));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xF6, 0x9D, 0x50)), null, new Point(470, 92), 38, 38);
            var hills = new StreamGeometry();
            using (var g = hills.Open())
            {
                g.BeginFigure(new Point(0, 260), true, true);
                g.LineTo(new Point(0, 180), true, false);
                g.BezierTo(new Point(120, 120), new Point(220, 210), new Point(330, 170), true, false);
                g.BezierTo(new Point(430, 130), new Point(530, 200), new Point(640, 160), true, false);
                g.LineTo(new Point(640, 260), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x2E, 0x6B, 0x45)), null, hills);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x50, 0x11, 0x14, 0x18)), null, new Rect(0, 222, 640, 38));
        }
        var rtb = new RenderTargetBitmap(640, 260, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}

/// <summary>--screenshot out.png [--view main|split|palette|capture|history|settings]: render and exit.</summary>
internal static class Screenshot
{
    public static MainWindow? LastMain { get; private set; }

    private static Task Idle() => Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    public static async Task CaptureAsync(App app, string view, string outPng)
    {
        if (view == "capture")
        {
            var cap = new QuickCaptureWindow(app)
            {
                Left = -20000, Top = -20000, ShowActivated = false, Topmost = false,
            };
            cap.Show();
            cap.SetSample("Buy a birthday present for Ana\n\nSomething with plants. Ask Leo about the shop on Rua do Norte.", "Inbox");
            await Idle();
            await Task.Delay(300);
            await Idle();
            Save(Compose(cap.Content as FrameworkElement, 40), outPng);
            cap.Close();
            return;
        }

        var w = new MainWindow(app)
        {
            Left = -20000, Top = -20000, Width = 1280, Height = 800,
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false,
        };
        LastMain = w;
        app.SetMain(w);
        w.Show();
        w.SetStatusForScreenshot("Synced · my-pc", "Ok");
        w.OpenNote(Sample.MainNote, addHistory: false);
        await Idle();
        w.PlaceCaret(8, 12); // "- [ ] Pin apps…": marks show on the caret line
        switch (view)
        {
            case "split":
                w.SetSplit(true, save: false);
                break;
            case "completion":
                {
                    w.Editor.Select(w.Editor.Document.GetLineByNumber(3).EndOffset, 0);
                    w.Editor.TextArea.Focus();
                    w.Editor.TextArea.PerformTextInput(" See [");
                    w.Editor.TextArea.PerformTextInput("[");
                    w.Editor.TextArea.PerformTextInput("re");
                    await Idle();
                    await Task.Delay(300);
                    var cw = Application.Current.Windows.OfType<ICSharpCode.AvalonEdit.CodeCompletion.CompletionWindow>().FirstOrDefault();
                    if (cw == null) throw new InvalidOperationException("no completion window");
                    cw.UpdateLayout();
                    var el = (FrameworkElement)cw.Content;
                    var rtb = new RenderTargetBitmap((int)Math.Ceiling(cw.ActualWidth) + 1, (int)Math.Ceiling(cw.ActualHeight) + 1, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(cw);
                    Save(rtb, outPng);
                    w.Close();
                    return;
                }
            case "bottom":
                w.PlaceCaret(21, 5); // inside the code block
                w.Editor.ScrollToVerticalOffset(330);
                break;
            case "palette":
                w.ShowPalette("");
                break;
            case "history":
                var items = new List<HistoryItem>
                {
                    new() { Rev = "a1", When = "2026-12-15 22:31", Who = "desk-pc", Badge = "latest" },
                    new() { Rev = "b2", When = "2026-12-15 18:04", Who = "phone" },
                    new() { Rev = "c3", When = "2026-12-14 09:47", Who = "desk-pc" },
                    new() { Rev = "d4", When = "2026-12-12 21:15", Who = "phone" },
                    new() { Rev = "e5", When = "2026-12-10 09:12", Who = "desk-pc" },
                };
                var older = "---\ncolor: blue\n---\n# Launcher ideas\n\nNotes for the **next release**.\n\n## To do\n\n- [x] Fuzzy search over installed apps\n- [ ] Pin apps to the dock\n";
                w.ShowHistoryWith(items, older);
                break;
            case "settings":
                var sw = new SettingsWindow(app) { Left = -20000, Top = -20000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                sw.Show();
                await Idle();
                await Task.Delay(200);
                await Idle();
                Save(Render((FrameworkElement)sw.Content), outPng);
                sw.Close();
                w.Close();
                return;
        }
        await Idle();
        await Task.Delay(400);
        await Idle();
        var root = (FrameworkElement)w.Content;
        Save(Render(root), outPng);
        w.Close();
    }

    private static BitmapSource Render(FrameworkElement el)
    {
        int wpx = (int)Math.Ceiling(el.ActualWidth), hpx = (int)Math.Ceiling(el.ActualHeight);
        var rtb = new RenderTargetBitmap(Math.Max(1, wpx), Math.Max(1, hpx), 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x11, 0x14, 0x18)), null, new Rect(0, 0, wpx, hpx));
            dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, wpx, hpx));
        }
        rtb.Render(dv);
        return rtb;
    }

    /// <summary>The capture window on a dark backdrop, as it looks floating over the desktop.</summary>
    private static BitmapSource Compose(FrameworkElement? el, int pad)
    {
        el ??= new FrameworkElement();
        int wpx = (int)Math.Ceiling(el.ActualWidth) + pad * 2, hpx = (int)Math.Ceiling(el.ActualHeight) + pad * 2;
        var rtb = new RenderTargetBitmap(wpx, hpx, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x37)), null, new Rect(0, 0, wpx, hpx));
            dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None }, null, new Rect(pad, pad, el.ActualWidth, el.ActualHeight));
        }
        rtb.Render(dv);
        return rtb;
    }

    private static void Save(BitmapSource bmp, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
