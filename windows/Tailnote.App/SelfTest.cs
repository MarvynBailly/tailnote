using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Threading;
using Tailnote.Core;

namespace Tailnote.App;

/// <summary>--selftest: drives the main window in-process against a sample vault and reports what failed.</summary>
internal static class SelfTest
{
    private static Task Idle() => Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    public static async Task<int> RunAsync(App app)
    {
        var failures = new List<string>();
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
            if (!ok) failures.Add(what);
        }

        var w = new MainWindow(app)
        {
            Left = -20000, Top = -20000, Width = 1200, Height = 800,
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false,
        };
        app.SetMain(w);
        w.Show();
        await Idle();
        var vault = app.Vault;

        // New note, typing, autosave (500 ms)
        w.NewNote("Inbox");
        await Idle();
        var path = w.CurrentNote!;
        Check(path == "Inbox/Untitled.md", "new note is Inbox/Untitled.md (got " + path + ")");
        Check(NoteFile.Parse(vault.ReadText(path)).Created != null, "new note has created: in front matter");
        w.Editor.TextArea.Focus();
        w.Editor.TextArea.PerformTextInput("Hello world");
        await Task.Delay(900);
        await Idle();
        Check(NoteFile.Parse(vault.ReadText(path)).Body == "Hello world", "autosave wrote the body");

        // Ctrl+B on a selection
        w.Editor.Select(6, 5);
        w.WrapSelection("**");
        w.Save();
        Check(NoteFile.Parse(vault.ReadText(path)).Body == "Hello **world**", "bold wraps the selection");

        // checkbox toggle
        w.Editor.Select(w.Editor.Document.TextLength, 0);
        w.Editor.TextArea.PerformTextInput("\n- [ ] task");
        w.ToggleCheckboxOnLine();
        w.Save();
        var tb = NoteFile.Parse(vault.ReadText(path)).Body;
        Check(tb.EndsWith("- [x] task"), "Ctrl+Shift+C checks the task: " + tb.Replace("\n", "\\n"));

        // rename via the title
        w.TitleBox.Text = "Greeting: hi?";
        w.CommitTitle();
        await Idle();
        Check(w.CurrentNote == "Inbox/Greeting- hi-.md", "title rename sanitizes (got " + w.CurrentNote + ")");
        Check(!vault.FileExists(path) && vault.FileExists("Inbox/Greeting- hi-.md"), "file was renamed on disk");
        Check(vault.State.Moves.Count == 0, "unsynced note rename records no POST /move");
        path = w.CurrentNote!;

        // color keeps body and unknown keys
        var before = NoteFile.Parse(vault.ReadText(path)).Body;
        w.SetColor(path, "teal");
        var nf = NoteFile.Parse(vault.ReadText(path));
        Check(nf.Color == "teal" && nf.Body == before, "set color keeps the body");

        // wiki link to a missing note creates it beside the linking note
        w.OpenLink("Brand new idea", wiki: true);
        await Idle();
        Check(w.CurrentNote == "Inbox/Brand new idea.md" && vault.FileExists("Inbox/Brand new idea.md"), "missing [[link]] creates the note in the same folder");

        // link to an existing note resolves by title
        w.OpenLink("release plan", wiki: true);
        Check(w.CurrentNote == "Projects/Launcher/Release plan.md", "[[release plan]] opens the existing note");

        // typing [[ offers note titles
        w.Editor.Select(w.Editor.Document.TextLength, 0);
        w.Editor.TextArea.PerformTextInput("\nsee [");
        w.Editor.TextArea.PerformTextInput("[");
        await Idle();
        Check(w.CompletionOpen, "[[ opens the note list");

        // palette text search
        var hits = w.CommandSource("/Hello").ToList();
        Check(hits.Any(h => h.Title == "Greeting- hi-" && h.Detail.Contains("Hello")), "palette / search finds the line");
        var cmds = w.CommandSource("").Select(c => c.Title).ToList();
        foreach (var c in new[] { "New note", "New folder", "Move note to…", "Rename", "Set color…", "Add tag…", "Toggle Live/Split",
                     "Show history", "Import Google Keep…", "Settings", "Sync now" })
            Check(cmds.Contains(c), "palette has command " + c);

        // the live model sees the sample note's parts
        w.OpenNote(Sample.MainNote);
        await Idle();
        var tv = w.Editor.TextArea.TextView;
        tv.EnsureVisualLines();
        Check(tv.VisualLinesValid && tv.VisualLines.Count > 5, "editor laid out visual lines");

        await CheckImagePasteAsync(w, vault, Check);

        // the sidebar offers a downloaded update
        Check(w.UpdateBar.Visibility != Visibility.Visible, "no update bar by default");
        w.ShowUpdate(new Version(9, 8, 7), canInstall: true);
        Check(w.UpdateBar.Visibility == Visibility.Visible && (string)w.UpdateButton.Content == "Restart to update to 9.8.7", "update bar offers the restart");

        w.Close();
        Console.WriteLine(failures.Count == 0 ? "all self-tests passed" : $"{failures.Count} self-test(s) failed");
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>Ctrl+V with only an image (a screenshot) or only an image file on the clipboard.</summary>
    private static async Task CheckImagePasteAsync(MainWindow w, Vault vault, Action<bool, string> check)
    {
        var saved = Clipboard.GetDataObject();
        try
        {
            var pixels = new byte[4 * 4 * 4];
            Array.Fill(pixels, (byte)0xC0);
            var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 16);

            w.NewNote("Inbox");
            await Idle();
            var note = w.CurrentNote!;
            Clipboard.SetImage(bmp);
            var area = w.Editor.TextArea;
            check(ApplicationCommands.Paste.CanExecute(null, area), "Paste is enabled with only an image on the clipboard");
            ApplicationCommands.Paste.Execute(null, area);
            w.Save();
            var body = NoteFile.Parse(vault.ReadText(note)).Body;
            var m = Regex.Match(body, @"!\[\]\(/(_attachments/[^)]+\.png)\)");
            check(m.Success && vault.FileExists(m.Groups[1].Value), "pasting a screenshot saves a PNG and links it: " + body);

            var file = Path.Combine(Path.GetTempPath(), "tailnote-selftest-paste.png");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(file)) enc.Save(fs);
            Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { file });
            check(ApplicationCommands.Paste.CanExecute(null, area), "Paste is enabled with an image file on the clipboard");
            ApplicationCommands.Paste.Execute(null, area);
            w.Save();
            body = NoteFile.Parse(vault.ReadText(note)).Body;
            check(Regex.Matches(body, @"!\[\]\(/_attachments/").Count == 2, "pasting a copied image file links it: " + body);
        }
        finally
        {
            if (saved != null) Clipboard.SetDataObject(saved, true);
        }
    }
}
