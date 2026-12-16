using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Search;
using Tailnote.App.Editor;
using Tailnote.Core;

namespace Tailnote.App;

public sealed class HistoryItem
{
    public string Rev { get; init; } = "";
    public string When { get; init; } = "";
    public string Who { get; init; } = "";
    public string Badge { get; init; } = "";
    public bool Deleted { get; init; }
}

public partial class MainWindow : Window
{
    private readonly App _app;
    private Vault Vault => _app.Vault;
    private NoteIndex Index => _app.Index;
    private AppSettings Settings => _app.Settings;

    private string? _current;
    private NoteFile? _note;
    private bool _loading;
    private bool _dirty;
    private bool _split;
    private readonly LivePreview _live;
    private readonly FlowRenderer _renderer;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _treeTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly List<string> _back = new();
    private readonly List<string> _forward = new();
    private readonly HashSet<string> _expanded;
    private List<TreeRow> _rows = new();
    private CompletionWindow? _completion;
    private SearchPanel? _search;
    private string? _historyPath;
    private byte[]? _historyData;
    private ScrollViewer? _renderedScroll;

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Tailnote.App;component/tailnote.ico"));
        Native.UseDarkChrome(this);

        _expanded = new HashSet<string>(Settings.ExpandedFolders, VaultPath.Comparer);
        TreeCol.Width = new GridLength(Math.Clamp(Settings.TreeWidth, 190, 520));

        var sans = (FontFamily)FindResource("Sans");
        var mono = (FontFamily)FindResource("Mono");
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.HighlightCurrentLine = false;
        Editor.Options.EnableRectangularSelection = true;
        Editor.Options.AllowScrollBelowDocument = true;
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 2;
        Editor.Options.InheritWordWrapIndentation = true;
        Editor.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x6C, 0xB6, 0xFF));
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.SelectionCornerRadius = 2;
        Editor.TextArea.Caret.CaretBrush = (Brush)FindResource("Accent");
        Editor.TextArea.FocusVisualStyle = null;
        Editor.TextArea.TextView.Margin = new Thickness(0);

        _live = new LivePreview(Editor, sans, mono)
        {
            ResolveImage = ResolveImageFile,
            WikiExists = t => _current == null || Index.Exists(_current, t),
        };
        _renderer = new FlowRenderer
        {
            Sans = sans,
            Mono = mono,
            ResolveImage = ResolveImageFile,
            WikiExists = t => _current == null || Index.Exists(_current, t),
            OpenLink = OpenLink,
        };

        _search = SearchPanel.Install(Editor);
        _search.MarkerBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xE3, 0xB3, 0x41));

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Save(); };
        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _renderTimer.Tick += (_, _) => { _renderTimer.Stop(); RenderSplit(); };
        _treeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _treeTimer.Tick += (_, _) => { _treeTimer.Stop(); RefreshTree(); RefreshNoteChrome(); };
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };

        Editor.TextChanged += Editor_TextChanged;
        Editor.TextArea.TextEntered += TextArea_TextEntered;
        Editor.TextArea.PreviewMouseLeftButtonDown += TextArea_PreviewMouseLeftButtonDown;
        Editor.TextArea.PreviewKeyDown += TextArea_PreviewKeyDown;
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => SyncRenderedScroll();
        CommandManager.AddPreviewExecutedHandler(Editor.TextArea, TextArea_PreviewExecuted);
        CommandManager.AddPreviewCanExecuteHandler(Editor.TextArea, TextArea_PreviewCanExecute);
        Editor.LostKeyboardFocus += (_, _) => Save();

        Vault.Changed += paths => Dispatcher.BeginInvoke(() => OnVaultChanged(paths));
        _app.Engine.StatusChanged += () => Dispatcher.BeginInvoke(UpdateSyncStatus);
        _app.Engine.ConflictCreated += (note, copy) => Dispatcher.BeginInvoke(() =>
            ShowToast($"Conflict: your text of {VaultPath.Title(note)} was kept as \"{VaultPath.Title(copy)}\"."));

        PreviewKeyDown += Window_PreviewKeyDown;
        Deactivated += (_, _) => Save();
        Closing += Window_Closing;

        Index.Refresh();
        RefreshTree();
        SetSplit(Settings.SplitView, save: false);
        UpdateSyncStatus();
        var start = Settings.LastNote;
        if (start != null && Vault.FileExists(start)) OpenNote(start, addHistory: false);
        else ShowEmpty();
    }

    // ================================================================ notes

    public string? CurrentNote => _current;
    internal bool CompletionOpen => _completion != null;

    private string CurrentFolder()
    {
        if (Tree.SelectedItem is TreeRow { IsFolder: true } r && Tree.IsKeyboardFocusWithin) return r.Path;
        return _current != null ? VaultPath.Parent(_current) : (Tree.SelectedItem is TreeRow { IsFolder: true } f ? f.Path : "");
    }

    public void OpenNote(string path, bool addHistory = true, int? line = null)
    {
        if (!VaultPath.IsNote(path))
        {
            OpenWithSystem(path);
            return;
        }
        Save();
        if (!Vault.FileExists(path)) { ShowToast("That note no longer exists."); return; }
        if (addHistory && _current != null && !VaultPath.EqualsPath(_current, path))
        {
            _back.Add(_current);
            _forward.Clear();
        }
        string text;
        try { text = Vault.ReadText(path); }
        catch (IOException e) { ShowToast("Could not open the note: " + e.Message); return; }
        if (_current != null && !VaultPath.EqualsPath(_current, path)) _app.Engine.Wake(); // push on leaving a note

        _current = path;
        _note = NoteFile.Parse(text);
        _loading = true;
        Editor.Document = new TextDocument(_note.Body);
        Editor.Document.UndoStack.ClearAll();
        _loading = false;
        _dirty = false;
        _live.Rebuild();
        if (line is int l && l >= 1 && l <= Editor.Document.LineCount)
        {
            Editor.TextArea.Caret.Line = l;
            Editor.TextArea.Caret.Column = 1;
            Dispatcher.BeginInvoke(() => Editor.ScrollToLine(l), DispatcherPriority.Loaded);
        }
        else Editor.TextArea.Caret.Offset = 0;

        EditorPanel.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        RefreshNoteChrome();
        RenderSplit();
        RevealInTree(path);

        Settings.LastNote = path;
        Settings.RecentNotes.RemoveAll(p => VaultPath.EqualsPath(p, path));
        Settings.RecentNotes.Insert(0, path);
        if (Settings.RecentNotes.Count > 30) Settings.RecentNotes.RemoveRange(30, Settings.RecentNotes.Count - 30);
        _app.SaveSettingsSoon();
        if (HistoryPanel.Visibility == Visibility.Visible) _ = LoadHistoryAsync();
        Dispatcher.BeginInvoke(() => Editor.TextArea.Focus(), DispatcherPriority.Input);
    }

    public void CloseNote()
    {
        Save();
        _current = null;
        _note = null;
        ShowEmpty();
        Settings.LastNote = null;
        Tree.SelectedItem = null;
    }

    private void ShowEmpty()
    {
        _current = null;
        _note = null;
        _loading = true;
        Editor.Document = new TextDocument();
        _loading = false;
        EditorPanel.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
        ColorStrip.Background = Brushes.Transparent;
        HideHistory();
    }

    /// <summary>Writes the editor text to disk (autosave, 500 ms after the last keystroke).</summary>
    public void Save()
    {
        _saveTimer.Stop();
        if (!_dirty || _current == null || _note == null) return;
        try
        {
            _note.Body = Editor.Document.Text;
            Vault.WriteText(_current, _note.ToText());
            _dirty = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowToast("Could not save: " + e.Message);
        }
    }

    private void Editor_TextChanged(object? sender, EventArgs e)
    {
        if (_loading || _current == null) return;
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
        if (_split) { _renderTimer.Stop(); _renderTimer.Start(); }
    }

    private void OnVaultChanged(IReadOnlyCollection<string> paths)
    {
        _treeTimer.Stop();
        _treeTimer.Start();
        if (_current == null) return;
        if (paths.Count > 0 && !paths.Any(p => VaultPath.EqualsPath(p, _current))) return;
        if (!Vault.FileExists(_current))
        {
            // Deleted or moved elsewhere (by sync or outside the app).
            ShowEmpty();
            return;
        }
        string disk;
        try { disk = Vault.ReadText(_current); }
        catch (IOException) { return; }
        if (_note != null && disk == _note.HeaderText() + (_dirty ? _note.Body : Editor.Document.Text)) return;
        if (_dirty) return; // the next save wins; a real clash is caught by sync as a conflict
        var caret = Editor.TextArea.Caret.Offset;
        var scroll = Editor.VerticalOffset;
        _note = NoteFile.Parse(disk);
        _loading = true;
        Editor.Document.Text = _note.Body;
        _loading = false;
        Editor.TextArea.Caret.Offset = Math.Min(caret, Editor.Document.TextLength);
        Editor.ScrollToVerticalOffset(scroll);
        RefreshNoteChrome();
        RenderSplit();
    }

    /// <summary>Path bar, title, chips, color strip and conflict banner for the open note.</summary>
    private void RefreshNoteChrome()
    {
        if (_current == null || _note == null) return;
        var parts = _current[..^3].Split('/');
        PathBar.Inlines.Clear();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i < parts.Length - 1)
            {
                PathBar.Inlines.Add(new System.Windows.Documents.Run(parts[i]));
                PathBar.Inlines.Add(new System.Windows.Documents.Run(" / ") { Foreground = (Brush)FindResource("TextSyntax") });
            }
            else
                PathBar.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(parts[i]))
                { Foreground = (Brush)FindResource("Text") });
        }
        if (!TitleBox.IsKeyboardFocused) TitleBox.Text = VaultPath.Title(_current);
        var color = _note.Color;
        ColorStrip.Background = color != null ? BrushFromHex(NoteFile.ColorHex(color)) : Brushes.Transparent;
        BuildChips();
        UpdateConflictBanner();
    }

    private void BuildChips()
    {
        ChipsPanel.Children.Clear();
        if (_note == null) return;
        if (_note.Pinned)
            ChipsPanel.Children.Add(Chip("pinned", null, () => TogglePin(_current!), muted: true, icon: "IconPin"));
        foreach (var tag in _note.Tags)
        {
            var t = tag;
            ChipsPanel.Children.Add(Chip("#" + t, () => RemoveTag(t), () => ShowTag(t)));
        }
        var add = Chip("+ tag", null, AddTagPrompt, muted: true, dashed: true);
        ChipsPanel.Children.Add(add);
    }

    private FrameworkElement Chip(string text, Action? remove, Action click, bool muted = false, bool dashed = false, string? icon = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon != null)
            sp.Children.Add(new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource(icon),
                Stroke = (Brush)FindResource("TextMuted"),
                StrokeThickness = 2,
                Width = 24, Height = 24,
                LayoutTransform = new ScaleTransform(0.5, 0.5),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
            });
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)FindResource("Mono"),
            FontSize = 12,
            Foreground = (Brush)FindResource(muted ? "TextMuted" : "Text"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (remove != null)
        {
            var x = new Button
            {
                Style = (Style)FindResource("GhostButton"),
                MinHeight = 0, Padding = new Thickness(0), Width = 16, Height = 16,
                Margin = new Thickness(5, 0, -4, 0),
                ToolTip = "Remove tag",
                Content = new System.Windows.Shapes.Path
                {
                    Data = (Geometry)FindResource("IconClose"),
                    Stroke = (Brush)FindResource("TextMuted"),
                    StrokeThickness = 2.4,
                    Width = 24, Height = 24,
                    LayoutTransform = new ScaleTransform(0.42, 0.42),
                },
            };
            x.Click += (_, e) => { e.Handled = true; remove(); };
            sp.Children.Add(x);
        }
        var border = new Border
        {
            Child = sp,
            Background = dashed ? Brushes.Transparent : (Brush)FindResource("BgRaised"),
            BorderBrush = (Brush)FindResource("BorderControl"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 2, 10, 2),
            Height = 24,
            Margin = new Thickness(0, 0, 6, 4),
            Cursor = Cursors.Hand,
        };
        border.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return border;
    }

    private void UpdateConflictBanner()
    {
        if (_current == null) { ConflictBanner.Visibility = Visibility.Collapsed; return; }
        var original = VaultPath.ConflictOriginalTitle(VaultPath.Title(_current));
        if (original != null)
        {
            var orig = VaultPath.Combine(VaultPath.Parent(_current), original + ".md");
            ConflictText.Text = $"Conflict copy of \"{original}\": this device's text from a clash during sync. Compare, keep what you need, then delete this copy.";
            ConflictOpenButton.Content = "Open original";
            ConflictOpenButton.Tag = orig;
            ConflictOpenButton.Visibility = Vault.FileExists(orig) ? Visibility.Visible : Visibility.Collapsed;
            ConflictDeleteButton.Visibility = Visibility.Visible;
            ConflictBanner.Visibility = Visibility.Visible;
            return;
        }
        var copies = Index.ConflictCopiesOf(_current).ToList();
        if (copies.Count > 0)
        {
            ConflictText.Text = copies.Count == 1
                ? $"This note has a conflict copy: \"{VaultPath.Title(copies[0])}\". The banner goes away when the copy is deleted."
                : $"This note has {copies.Count} conflict copies. The banner goes away when they are deleted.";
            ConflictOpenButton.Content = "Open copy";
            ConflictOpenButton.Tag = copies[0];
            ConflictOpenButton.Visibility = Visibility.Visible;
            ConflictDeleteButton.Visibility = Visibility.Collapsed;
            ConflictBanner.Visibility = Visibility.Visible;
            return;
        }
        ConflictBanner.Visibility = Visibility.Collapsed;
    }

    private void ConflictOpen_Click(object sender, RoutedEventArgs e)
    {
        if (ConflictOpenButton.Tag is string p) OpenNote(p);
    }

    private void ConflictDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_current != null) DeleteNote(_current, confirm: false);
    }

    // ================================================================ metadata

    /// <summary>Changes a note's front matter (the open note goes through the editor buffer).</summary>
    private void EditMeta(string path, Action<NoteFile> change)
    {
        try
        {
            if (_current != null && VaultPath.EqualsPath(path, _current) && _note != null)
            {
                _note.Body = Editor.Document.Text;
                change(_note);
                Vault.WriteText(_current, _note.ToText());
                _dirty = false;
                RefreshNoteChrome();
            }
            else
            {
                var nf = Vault.ReadNote(path);
                change(nf);
                Vault.WriteNote(path, nf);
            }
            Index.Refresh();
            RefreshTree();
        }
        catch (IOException e) { ShowToast("Could not change the note: " + e.Message); }
    }

    internal void SetColor(string path, string? color) => EditMeta(path, n => n.Color = color);

    private void TogglePin(string path) => EditMeta(path, n => n.Pinned = !n.Pinned);

    private void RemoveTag(string tag) =>
        EditMeta(_current!, n => n.Tags = n.Tags.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToList());

    private void AddTag(string path, string tag)
    {
        tag = tag.Trim().TrimStart('#').Replace(' ', '-');
        if (!NoteFile.IsValidTag(tag)) { ShowToast("A tag is 1–40 letters, digits, - _ or /."); return; }
        EditMeta(path, n => n.Tags = n.Tags.Append(tag).ToList());
    }

    private void AddTagPrompt()
    {
        if (_current == null) return;
        var path = _current;
        Palette.OpenInput("add tag", "tag name, e.g. work/launcher", "", t => AddTag(path, t),
            q => Index.AllTags().Select(t => new PaletteItem { Title = "#" + t, Score = Fuzzy.Score(q.TrimStart('#'), t) })
                .Where(i => i.Score >= 0).OrderByDescending(i => i.Score).Take(12));
    }

    private void ShowTag(string tag)
    {
        var notes = Index.Notes.Where(n => n.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)).OrderBy(n => n.Title, StringComparer.OrdinalIgnoreCase);
        Palette.Open(PaletteMode.Picker, "#" + tag, "filter notes with this tag",
            q => notes.Select(n => NoteItem(n, q)).Where(i => i.Score >= 0).OrderByDescending(i => i.Score));
    }

    // ================================================================ title / rename / move / delete

    private void TitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; CommitTitle(); Editor.TextArea.Focus(); }
        else if (e.Key == Key.Escape) { e.Handled = true; TitleBox.Text = _current != null ? VaultPath.Title(_current) : ""; Editor.TextArea.Focus(); }
    }

    private void TitleBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitTitle();

    internal void CommitTitle()
    {
        if (_current == null) return;
        var wanted = TitleBox.Text;
        if (wanted == VaultPath.Title(_current)) return;
        RenameNote(_current, wanted);
    }

    private void RenameNote(string path, string title)
    {
        try
        {
            if (_current != null && VaultPath.EqualsPath(path, _current)) Save();
            var np = Vault.RenameNote(path, title);
            ReplacePath(path, np);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Could not rename: " + e.Message); }
    }

    private void ReplacePath(string oldPath, string newPath)
    {
        void Fix(List<string> l)
        {
            for (int i = 0; i < l.Count; i++)
            {
                if (VaultPath.EqualsPath(l[i], oldPath)) l[i] = newPath;
                else if (VaultPath.IsUnder(l[i], oldPath)) l[i] = newPath + l[i][oldPath.Length..];
            }
        }
        Fix(_back); Fix(_forward); Fix(Settings.RecentNotes);
        if (_current != null && (VaultPath.EqualsPath(_current, oldPath) || VaultPath.IsUnder(_current, oldPath)))
            _current = VaultPath.EqualsPath(_current, oldPath) ? newPath : newPath + _current[oldPath.Length..];
        if (_expanded.Remove(oldPath)) _expanded.Add(newPath);
        Index.Refresh();
        RefreshTree();
        if (_current != null) { RefreshNoteChrome(); RevealInTree(_current); }
    }

    private void StartRename(TreeRow? row = null)
    {
        if (row == null && _current != null && !Tree.IsKeyboardFocusWithin)
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
            return;
        }
        row ??= Tree.SelectedItem as TreeRow;
        if (row == null) return;
        var r = row;
        if (r.IsFolder)
            Palette.OpenInput("rename folder", "new name", r.Name, name =>
            {
                try { ReplacePath(r.Path, Vault.RenameFolder(r.Path, name)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Could not rename: " + e.Message); }
            });
        else if (r.IsNote)
            Palette.OpenInput("rename note", "new title", VaultPath.Title(r.Path), t => RenameNote(r.Path, t));
    }

    private void MovePrompt(string path)
    {
        var name = VaultPath.FileName(path);
        Palette.Open(PaletteMode.Picker, "move " + name, "folder to move into", q => FolderItems(q, path, dest =>
        {
            try
            {
                if (_current != null && VaultPath.EqualsPath(path, _current)) Save();
                var np = Vault.MoveInto(path, dest);
                if (dest.Length > 0) _expanded.Add(dest);
                ReplacePath(path, np);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowToast("Could not move: " + e.Message);
            }
        }));
    }

    private IEnumerable<PaletteItem> FolderItems(string q, string? exclude, Action<string> pick)
    {
        var folders = new List<string> { "" };
        folders.AddRange(Index.Folders.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        foreach (var f in folders)
        {
            if (exclude != null && (VaultPath.EqualsPath(f, exclude) || VaultPath.IsUnder(f, exclude))) continue;
            var label = f.Length == 0 ? "/ (vault root)" : f + "/";
            var s = Fuzzy.Score(q, label);
            if (s < 0) continue;
            var dest = f;
            yield return new PaletteItem { Title = label, Glyph = "▸", Score = s, Run = () => pick(dest) };
        }
    }

    private void DeleteNote(string path, bool confirm = true)
    {
        void Do()
        {
            try
            {
                if (_current != null && VaultPath.EqualsPath(path, _current)) { _dirty = false; _saveTimer.Stop(); }
                Vault.DeleteNote(path);
                if (_current != null && VaultPath.EqualsPath(path, _current))
                {
                    var orig = VaultPath.ConflictOriginalTitle(VaultPath.Title(path));
                    var origPath = orig != null ? VaultPath.Combine(VaultPath.Parent(path), orig + ".md") : null;
                    if (origPath != null && Vault.FileExists(origPath)) { _current = null; OpenNote(origPath, addHistory: false); }
                    else ShowEmpty();
                }
                Index.Refresh();
                RefreshTree();
                ShowToast($"Deleted {VaultPath.FileName(path)}. Older versions stay in the hub's history.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Could not delete: " + e.Message); }
        }
        if (!confirm) { Do(); return; }
        Confirm($"delete {VaultPath.FileName(path)}?", "Delete note", Do);
    }

    private void DeleteFolder(string path)
    {
        int n = Index.Files.Count(f => VaultPath.IsUnder(f, path));
        Confirm($"delete {path}/ and its {n} file(s)?", "Delete folder", () =>
        {
            try
            {
                if (_current != null && VaultPath.IsUnder(_current, path)) { _dirty = false; ShowEmpty(); }
                Vault.DeleteFolder(path);
                Index.Refresh();
                RefreshTree();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Could not delete: " + e.Message); }
        });
    }

    private void Confirm(string question, string action, Action yes)
    {
        Palette.Open(PaletteMode.Picker, question, "", _ => new[]
        {
            new PaletteItem { Title = action, Glyph = "!", Run = yes },
            new PaletteItem { Title = "Cancel", Glyph = " " },
        });
    }

    // ================================================================ create

    public void NewNote(string? folder = null, string title = "Untitled", string body = "")
    {
        folder ??= CurrentFolder();
        try
        {
            var p = Vault.CreateNote(folder, title, body);
            if (folder.Length > 0) _expanded.Add(folder);
            Index.Refresh();
            RefreshTree();
            OpenNote(p);
            Dispatcher.BeginInvoke(() => { TitleBox.Focus(); TitleBox.SelectAll(); }, DispatcherPriority.Input);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Could not create the note: " + e.Message); }
    }

    public void NewFolderPrompt(string? parent = null)
    {
        parent ??= CurrentFolder();
        var where = parent.Length == 0 ? "vault root" : parent + "/";
        Palette.OpenInput("new folder in " + where, "folder name", "", name =>
        {
            try
            {
                var p = Vault.CreateFolder(parent, name);
                if (parent.Length > 0) _expanded.Add(parent);
                Index.Refresh();
                RefreshTree();
                SelectRow(p);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Could not create the folder: " + e.Message); }
        });
    }

    // ================================================================ tree

    private void RefreshTree()
    {
        var sel = (Tree.SelectedItem as TreeRow)?.Path ?? _current;
        _rows = TreeRow.Build(Index, _expanded);
        Tree.ItemsSource = _rows;
        if (sel != null) SelectRow(sel, scroll: false);
    }

    private void SelectRow(string path, bool scroll = true)
    {
        var row = _rows.FirstOrDefault(r => VaultPath.EqualsPath(r.Path, path));
        Tree.SelectedItem = row;
        if (row != null && scroll) Tree.ScrollIntoView(row);
    }

    private void RevealInTree(string path)
    {
        bool changed = false;
        for (var f = VaultPath.Parent(path); f.Length > 0; f = VaultPath.Parent(f))
            changed |= _expanded.Add(f);
        if (changed || !_rows.Any(r => VaultPath.EqualsPath(r.Path, path)))
        {
            Index.Refresh();
            _rows = TreeRow.Build(Index, _expanded);
            Tree.ItemsSource = _rows;
            SaveExpanded();
        }
        SelectRow(path);
    }

    private void ToggleFolder(TreeRow row)
    {
        if (!_expanded.Remove(row.Path)) _expanded.Add(row.Path);
        RefreshTree();
        SelectRow(row.Path, scroll: false);
        SaveExpanded();
    }

    private void SaveExpanded()
    {
        Settings.ExpandedFolders = _expanded.ToList();
        _app.SaveSettingsSoon();
    }

    private TreeRow? RowAt(DependencyObject? d)
    {
        while (d != null && d is not ListBoxItem) d = VisualTreeHelper.GetParent(d);
        return (d as ListBoxItem)?.DataContext as TreeRow;
    }

    private Point _dragStart;
    private TreeRow? _dragRow;
    private TreeRow? _dropRow;

    private void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(Tree);
        _dragRow = RowAt(e.OriginalSource as DependencyObject);
    }

    private void Tree_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var row = RowAt(e.OriginalSource as DependencyObject);
        if (row == null || _dragRow != row) return;
        if (row.IsFolder) ToggleFolder(row);
        else OpenNote(row.Path);
    }

    private void Tree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragRow == null) return;
        var d = e.GetPosition(Tree) - _dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = _dragRow;
        _dragRow = null;
        DragDrop.DoDragDrop(Tree, new DataObject("tailnote/path", row.Path), DragDropEffects.Move);
        ClearDropHighlight();
    }

    private void Tree_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("tailnote/path")) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        var row = RowAt(e.OriginalSource as DependencyObject);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        if (row == _dropRow) return;
        ClearDropHighlight();
        _dropRow = row;
        if (row != null && Tree.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem li)
        {
            li.BorderBrush = (Brush)FindResource("Accent");
            li.BorderThickness = new Thickness(0, 0, 0, 0);
            li.Background = (Brush)FindResource("BgSelected");
        }
    }

    private void Tree_DragLeave(object sender, DragEventArgs e) => ClearDropHighlight();

    private void ClearDropHighlight()
    {
        if (_dropRow != null && Tree.ItemContainerGenerator.ContainerFromItem(_dropRow) is ListBoxItem li)
            li.ClearValue(BackgroundProperty);
        _dropRow = null;
    }

    private void Tree_Drop(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        if (e.Data.GetData("tailnote/path") is not string path) return;
        var row = RowAt(e.OriginalSource as DependencyObject);
        var dest = row == null ? "" : row.IsFolder ? row.Path : VaultPath.Parent(row.Path);
        if (VaultPath.EqualsPath(VaultPath.Parent(path), dest)) return;
        try
        {
            if (_current != null && VaultPath.EqualsPath(path, _current)) Save();
            var np = Vault.MoveInto(path, dest);
            if (dest.Length > 0) _expanded.Add(dest);
            ReplacePath(path, np);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowToast("Could not move: " + ex.Message);
        }
    }

    private void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = RowAt(e.OriginalSource as DependencyObject);
        if (row != null) Tree.SelectedItem = row;
    }

    private void Tree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = RowAt(e.OriginalSource as DependencyObject);
        var menu = Tree.ContextMenu!;
        menu.Items.Clear();
        var folder = row == null ? "" : row.IsFolder ? row.Path : VaultPath.Parent(row.Path);
        menu.Items.Add(Item("New note here", "Ctrl+N", () => NewNote(folder)));
        menu.Items.Add(Item("New folder here", "Ctrl+Shift+N", () => NewFolderPrompt(folder)));
        if (row != null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rename", "F2", () => StartRename(row)));
            menu.Items.Add(Item("Move to…", "", () => MovePrompt(row.Path)));
            if (row.IsNote)
            {
                menu.Items.Add(ColorMenu(row.Path));
                menu.Items.Add(Item(row.Pinned ? "Unpin" : "Pin", "", () => TogglePin(row.Path)));
            }
            menu.Items.Add(Item("Delete", "", () => { if (row.IsFolder) DeleteFolder(row.Path); else DeleteNote(row.Path); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Copy path", "", () => Clipboard.SetText(row.Path)));
            if (!row.IsFolder && !row.IsNote) menu.Items.Add(Item("Open with the system", "", () => OpenWithSystem(row.Path)));
        }
    }

    private static MenuItem Item(string header, string gesture, Action run)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture };
        mi.Click += (_, _) => run();
        return mi;
    }

    private MenuItem ColorMenu(string path)
    {
        var root = new MenuItem { Header = "Color" };
        var none = Item("None", "", () => SetColor(path, null));
        root.Items.Add(none);
        foreach (var c in NoteFile.Colors)
        {
            var col = c;
            var mi = Item(char.ToUpperInvariant(c[0]) + c[1..], "", () => SetColor(path, col));
            mi.Icon = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = BrushFromHex(NoteFile.ColorHex(c)) };
            root.Items.Add(mi);
        }
        return root;
    }

    private void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (Tree.SelectedItem is not TreeRow row) return;
        switch (e.Key)
        {
            case Key.Enter:
                if (row.IsFolder) ToggleFolder(row); else OpenNote(row.Path);
                e.Handled = true;
                break;
            case Key.Right when row.IsFolder && !row.IsExpanded:
            case Key.Left when row.IsFolder && row.IsExpanded:
                ToggleFolder(row);
                e.Handled = true;
                break;
            case Key.Delete:
                if (row.IsFolder) DeleteFolder(row.Path); else DeleteNote(row.Path);
                e.Handled = true;
                break;
        }
    }

    private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        Settings.TreeWidth = TreeCol.ActualWidth;
        _app.SaveSettingsSoon();
    }

    // ================================================================ editor behaviour

    private string? ResolveImageFile(string url)
    {
        if (_current == null) return null;
        var rel = VaultPath.ResolveRelative(_current, url);
        return rel == null ? null : Vault.Abs(rel);
    }

    internal void OpenLink(string target, bool wiki)
    {
        if (_current == null) return;
        if (wiki)
        {
            var p = Index.Resolve(_current, target);
            if (p != null) { OpenNote(p); return; }
            // Missing: create it in the linking note's folder (SPEC 2.4).
            var np = Links.NewNotePathFor(_current, target);
            var folder = VaultPath.Parent(np);
            Save();
            var created = Vault.CreateNote(folder, VaultPath.Title(np));
            Index.Refresh();
            RefreshTree();
            _live.Rebuild();
            OpenNote(created);
            return;
        }
        if (Regex.IsMatch(target, "^(https?|mailto):", RegexOptions.IgnoreCase))
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception e) { ShowToast("Could not open the link: " + e.Message); }
            return;
        }
        var rel = VaultPath.ResolveRelative(_current, target);
        if (rel == null) return;
        if (!VaultPath.IsNote(rel) && Vault.FileExists(rel + ".md")) rel += ".md";
        if (Vault.FileExists(rel)) OpenNote(rel);
    }

    private void OpenWithSystem(string path)
    {
        try { Process.Start(new ProcessStartInfo(Vault.Abs(path)) { UseShellExecute = true }); }
        catch (Exception e) { ShowToast("Could not open: " + e.Message); }
    }

    private void TextArea_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        var tv = Editor.TextArea.TextView;
        var pos = tv.GetPositionFloor(e.GetPosition(tv) + tv.ScrollOffset);
        if (pos == null) return;
        var offset = Editor.Document.GetOffset(pos.Value.Location);
        var link = _live.Model.LinkAt(offset);
        if (link == null) return;
        e.Handled = true;
        OpenLink(link.Target, link.IsWiki);
    }

    private void TextArea_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Enter in a list continues it (and ends it on an empty item).
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || _completion != null) return;
        var doc = Editor.Document;
        var line = doc.GetLineByOffset(Editor.CaretOffset);
        var text = doc.GetText(line);
        var m = Regex.Match(text, @"^(\s*)([-*+]|\d+[.)])( \[[ xX]\])? ");
        if (!m.Success || Editor.CaretOffset < line.Offset + m.Length) return;
        if (text.Length == m.Length)
        {
            doc.Replace(line.Offset, line.Length, "");
            e.Handled = true;
            return;
        }
        var marker = m.Groups[2].Value;
        var num = Regex.Match(marker, @"^(\d+)([.)])$");
        if (num.Success) marker = (int.Parse(num.Groups[1].Value) + 1) + num.Groups[2].Value;
        var next = "\n" + m.Groups[1].Value + marker + (m.Groups[3].Success ? " [ ]" : "") + " ";
        Editor.TextArea.Selection.ReplaceSelectionWithText(next);
        e.Handled = true;
    }

    /// <summary>
    /// AvalonEdit enables Paste only when the clipboard holds text, so a screenshot or a copied
    /// image file would make Ctrl+V do nothing. Enable it for those; TextArea_PreviewExecuted pastes them.
    /// </summary>
    private void TextArea_PreviewCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || _current == null || Editor.IsReadOnly) return;
        try
        {
            if (Clipboard.ContainsText()) return;
            if (Clipboard.ContainsImage() || ClipboardImageFiles().Count > 0)
            {
                e.CanExecute = true;
                e.Handled = true;
            }
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private static List<string> ClipboardImageFiles()
    {
        var files = new List<string>();
        if (!Clipboard.ContainsFileDropList()) return files;
        foreach (string? f in Clipboard.GetFileDropList())
        {
            if (f == null) continue;
            var ext = Path.GetExtension(f).TrimStart('.').ToLowerInvariant();
            if (ext is "png" or "jpg" or "jpeg" or "gif" or "webp") files.Add(f);
        }
        return files;
    }

    private void TextArea_PreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || _current == null) return;
        try
        {
            if (Clipboard.ContainsText()) return;
            var links = new List<string>();
            var files = ClipboardImageFiles();
            if (files.Count > 0)
            {
                foreach (var f in files)
                    links.Add(Vault.SaveAttachment(File.ReadAllBytes(f), Path.GetExtension(f).TrimStart('.').ToLowerInvariant()));
            }
            else if (Clipboard.ContainsImage())
            {
                byte[]? png = null;
                if (Clipboard.GetData("PNG") is MemoryStream ms) png = ms.ToArray();
                if (png == null)
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(img));
                        using var outMs = new MemoryStream();
                        enc.Save(outMs);
                        png = outMs.ToArray();
                    }
                }
                if (png != null) links.Add(Vault.SaveAttachment(png, "png"));
            }
            if (links.Count == 0) return;
            e.Handled = true;
            var text = string.Join("\n", links.Select(l => $"![](/{l})"));
            Editor.TextArea.Selection.ReplaceSelectionWithText(text);
        }
        catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.ExternalException)
        {
            ShowToast("Could not paste the image: " + ex.Message);
        }
    }

    private void TextArea_TextEntered(object sender, TextCompositionEventArgs e)
    {
        if (e.Text != "[" || _current == null) return;
        int off = Editor.CaretOffset;
        if (off < 2 || Editor.Document.GetCharAt(off - 2) != '[') return;
        OpenLinkCompletion(off);
    }

    private void OpenLinkCompletion(int startOffset)
    {
        _completion?.Close();
        var w = new CompletionWindow(Editor.TextArea)
        {
            StartOffset = startOffset,
            Background = (Brush)FindResource("BgPane"),
            BorderBrush = (Brush)FindResource("Text"),
            BorderThickness = new Thickness(1.5),
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Width = 340,
            CloseWhenCaretAtBeginning = true,
        };
        w.CompletionList.ListBox.Background = (Brush)FindResource("BgPane");
        w.CompletionList.ListBox.Foreground = (Brush)FindResource("Text");
        w.CompletionList.ListBox.BorderThickness = new Thickness(0);
        w.CompletionList.ListBox.ItemContainerStyle = (Style)FindResource("InvertedRow");
        w.CompletionList.ListBox.FontFamily = (FontFamily)FindResource("Mono");
        w.CompletionList.ListBox.FontSize = 12.5;
        var data = w.CompletionList.CompletionData;
        var here = VaultPath.Parent(_current!);
        foreach (var n in Index.Notes.OrderBy(n => VaultPath.EqualsPath(VaultPath.Parent(n.Path), here) ? 0 : 1)
                     .ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase))
            data.Add(new LinkCompletion(n.Title, VaultPath.Parent(n.Path)));
        if (data.Count == 0) return;
        _completion = w;
        w.Closed += (_, _) => _completion = null;
        w.Show();
    }

    private sealed class LinkCompletion : ICompletionData
    {
        public LinkCompletion(string title, string folder)
        {
            Text = title;
            Content = new TextBlock
            {
                Inlines =
                {
                    new System.Windows.Documents.Run(title),
                    new System.Windows.Documents.Run(folder.Length > 0 ? "  " + folder + "/" : "") { Foreground = LivePreview.MutedBrush, FontSize = 11.5 },
                },
                Padding = new Thickness(8, 4, 8, 4),
            };
        }

        public ImageSource? Image => null;
        public string Text { get; }
        public object Content { get; }
        public object Description => "";
        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var doc = textArea.Document;
            int end = completionSegment.EndOffset;
            // swallow "]]" typed or auto-present after the caret
            if (end + 2 <= doc.TextLength && doc.GetText(end, 2) == "]]") end += 2;
            doc.Replace(completionSegment.Offset, end - completionSegment.Offset, Text + "]]");
        }
    }

    // ---- formatting shortcuts

    internal void WrapSelection(string mark)
    {
        var ta = Editor.TextArea;
        var doc = Editor.Document;
        if (ta.Selection.IsEmpty)
        {
            int off = Editor.CaretOffset;
            // inside an existing pair right at the caret: step out
            if (off + mark.Length <= doc.TextLength && doc.GetText(off, mark.Length) == mark &&
                off >= mark.Length && doc.GetText(off - mark.Length, mark.Length) == mark)
            {
                doc.Remove(off - mark.Length, mark.Length * 2);
                return;
            }
            doc.Insert(off, mark + mark);
            Editor.CaretOffset = off + mark.Length;
            return;
        }
        int s = Editor.SelectionStart, len = Editor.SelectionLength;
        string sel = doc.GetText(s, len);
        if (sel.Length >= 2 * mark.Length && sel.StartsWith(mark) && sel.EndsWith(mark))
        {
            doc.Replace(s, len, sel[mark.Length..^mark.Length]);
            Editor.Select(s, len - 2 * mark.Length);
        }
        else if (s >= mark.Length && s + len + mark.Length <= doc.TextLength &&
                 doc.GetText(s - mark.Length, mark.Length) == mark && doc.GetText(s + len, mark.Length) == mark)
        {
            using (doc.RunUpdate())
            {
                doc.Remove(s + len, mark.Length);
                doc.Remove(s - mark.Length, mark.Length);
            }
            Editor.Select(s - mark.Length, len);
        }
        else
        {
            doc.Replace(s, len, mark + sel + mark);
            Editor.Select(s + mark.Length, len);
        }
    }

    internal void ToggleCheckboxOnLine()
    {
        var doc = Editor.Document;
        var line = doc.GetLineByOffset(Editor.CaretOffset);
        var text = doc.GetText(line);
        var m = Regex.Match(text, @"^(\s*)([-*+]) \[( |x|X)\] ");
        if (m.Success)
        {
            int at = line.Offset + m.Groups[3].Index;
            doc.Replace(at, 1, m.Groups[3].Value == " " ? "x" : " ");
            return;
        }
        var li = Regex.Match(text, @"^(\s*)([-*+]) ");
        if (li.Success) doc.Insert(line.Offset + li.Length, "[ ] ");
        else
        {
            var indent = Regex.Match(text, @"^\s*").Length;
            doc.Insert(line.Offset + indent, "- [ ] ");
        }
    }

    // ================================================================ Live / Split

    private void ModeToggle_Click(object sender, RoutedEventArgs e) => SetSplit(SplitToggle.IsChecked == true);

    public void ToggleSplit() => SetSplit(!_split);

    public void SetSplit(bool split, bool save = true)
    {
        _split = split;
        LiveToggle.IsChecked = !split;
        SplitToggle.IsChecked = split;
        _live.Live = !split;
        Editor.Padding = split ? new Thickness(44, 6, 24, 0) : new Thickness(44, 6, 40, 0);
        SplitGapCol.Width = split ? new GridLength(1) : new GridLength(0);
        RenderCol.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Rendered.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        if (split) RenderSplit();
        if (save)
        {
            Settings.SplitView = split;
            _app.SaveSettingsSoon();
        }
    }

    private void RenderSplit()
    {
        if (!_split) return;
        _renderer.MaxImageWidth = Math.Max(120, Rendered.ActualWidth - 70);
        Rendered.Document = _renderer.Render(Editor.Document.Text);
        Dispatcher.BeginInvoke(SyncRenderedScroll, DispatcherPriority.Loaded);
    }

    private void Rendered_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 20) { _renderTimer.Stop(); _renderTimer.Start(); }
    }

    private void SyncRenderedScroll()
    {
        if (!_split) return;
        _renderedScroll ??= FindChild<ScrollViewer>(Rendered);
        if (_renderedScroll == null) return;
        var tv = Editor.TextArea.TextView;
        double max = tv.DocumentHeight - tv.ActualHeight;
        double ratio = max <= 0 ? 0 : Math.Clamp(tv.VerticalOffset / max, 0, 1);
        _renderedScroll.ScrollToVerticalOffset(ratio * _renderedScroll.ScrollableHeight);
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            var r = FindChild<T>(c);
            if (r != null) return r;
        }
        return null;
    }

    // ================================================================ history

    private void HistoryButton_Click(object sender, RoutedEventArgs e) => ToggleHistory();

    private void HistoryClose_Click(object sender, RoutedEventArgs e) => HideHistory();

    public void ToggleHistory()
    {
        if (HistoryPanel.Visibility == Visibility.Visible) HideHistory();
        else ShowHistory();
    }

    public void ShowHistory()
    {
        if (_current == null) return;
        HistoryPanel.Visibility = Visibility.Visible;
        HistoryCol.Width = new GridLength(340);
        _ = LoadHistoryAsync();
    }

    private void HideHistory()
    {
        HistoryPanel.Visibility = Visibility.Collapsed;
        HistoryCol.Width = new GridLength(0);
        HistoryList.ItemsSource = null;
        HistoryPreview.Document = null;
    }

    /// <summary>For screenshots: show the panel with given versions instead of asking the hub.</summary>
    public void ShowHistoryWith(List<HistoryItem> items, string previewText)
    {
        HistoryPanel.Visibility = Visibility.Visible;
        HistoryCol.Width = new GridLength(340);
        HistoryMessage.Visibility = Visibility.Collapsed;
        HistoryList.ItemsSource = items;
        HistoryCount.Text = items.Count + " versions";
        HistoryList.SelectionChanged -= HistoryList_SelectionChanged;
        HistoryList.SelectedIndex = 1;
        HistoryList.SelectionChanged += HistoryList_SelectionChanged;
        _historyData = System.Text.Encoding.UTF8.GetBytes(previewText);
        HistoryPreview.Document = _renderer.Render(NoteFile.Parse(previewText).Body);
        PreviewLabel.Text = items[1].When + " · read-only";
        RestoreButton.IsEnabled = true;
    }

    private async Task LoadHistoryAsync()
    {
        var path = _current;
        if (path == null) return;
        _historyPath = path;
        HistoryList.ItemsSource = null;
        HistoryPreview.Document = null;
        RestoreButton.IsEnabled = false;
        PreviewLabel.Text = "";
        HistoryCount.Text = "";
        HistoryMessage.Text = "Loading versions from the hub…";
        HistoryMessage.Visibility = Visibility.Visible;
        var client = _app.Engine.CurrentClient;
        try
        {
            if (client == null) throw new HubUnreachableException("no hub configured");
            var hubPath = Vault.HubPathOf(path);
            var versions = await client.HistoryAsync(hubPath, 100);
            if (_historyPath != path) return;
            var items = versions.Select((v, i) => new HistoryItem
            {
                Rev = v.Rev,
                When = DateTime.TryParse(v.Time, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
                    ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : v.Time,
                Who = v.Device,
                Badge = v.Deleted ? "deleted" : i == 0 ? "latest" : "",
                Deleted = v.Deleted,
            }).ToList();
            HistoryList.ItemsSource = items;
            HistoryCount.Text = items.Count == 1 ? "1 version" : items.Count + " versions";
            if (items.Count == 0)
            {
                HistoryMessage.Text = "No versions yet. The hub saves a version about 20 seconds after a change reaches it.";
                return;
            }
            HistoryMessage.Visibility = Visibility.Collapsed;
        }
        catch (Exception e) when (e is HubUnreachableException or HubException or OperationCanceledException)
        {
            if (_historyPath != path) return;
            HistoryMessage.Text = e is HubException { Status: 401 }
                ? "The hub refused the token. Check Settings."
                : "History needs the hub, and it can't be reached right now (offline).";
        }
    }

    private async void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is not HistoryItem item || _historyPath == null) return;
        RestoreButton.IsEnabled = false;
        if (item.Deleted)
        {
            HistoryPreview.Document = null;
            PreviewLabel.Text = "deleted in this version";
            return;
        }
        PreviewLabel.Text = "loading…";
        try
        {
            var client = _app.Engine.CurrentClient ?? throw new HubUnreachableException("no hub");
            var got = await client.GetFileAsync(Vault.HubPathOf(_historyPath), item.Rev);
            if (HistoryList.SelectedItem != item) return;
            if (got == null) { PreviewLabel.Text = "this version can't be read"; return; }
            _historyData = got.Value.Data;
            var text = System.Text.Encoding.UTF8.GetString(_historyData);
            _renderer.MaxImageWidth = 290;
            HistoryPreview.Document = _renderer.Render(NoteFile.Parse(text).Body);
            PreviewLabel.Text = item.When + " · read-only";
            RestoreButton.IsEnabled = true;
        }
        catch (Exception ex) when (ex is HubUnreachableException or HubException)
        {
            PreviewLabel.Text = "the hub can't be reached";
        }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_historyData == null || _current == null || _historyPath == null || !VaultPath.EqualsPath(_historyPath, _current)) return;
        var text = System.Text.Encoding.UTF8.GetString(_historyData);
        _dirty = false;
        _saveTimer.Stop();
        Vault.WriteText(_current, text); // a normal edit: pushed with If-Match like any other
        _note = NoteFile.Parse(text);
        _loading = true;
        Editor.Document.Text = _note.Body;
        _loading = false;
        _live.Rebuild();
        RefreshNoteChrome();
        RenderSplit();
        Index.Refresh();
        RefreshTree();
        ShowToast("Restored the version from " + (HistoryList.SelectedItem as HistoryItem)?.When + ".");
    }

    // ================================================================ palette

    public void OpenCommands(string initial = "") =>
        Palette.Open(PaletteMode.Commands, "commands", "type a command, a note, #tag or /text", CommandSource, initial);

    public void OpenJump(string initial = "") =>
        Palette.Open(PaletteMode.Notes, "jump to note", "note title or path · #tag · /text", NoteSource, initial);

    private void OpenRecent()
    {
        var recent = Settings.RecentNotes.Where(Vault.FileExists).Take(15).ToList();
        if (recent.Count == 0) { OpenJump(); return; }
        Palette.Open(PaletteMode.Recent, "recent notes", "", q => recent.Select(p => NoteItem(Index.Get(p) ?? new NoteMeta { Path = p }, q))
            .Where(i => i.Score >= 0), "", selectIndex: recent.Count > 1 && _current != null && VaultPath.EqualsPath(recent[0], _current) ? 1 : 0);
    }

    private PaletteItem NoteItem(NoteMeta n, string q)
    {
        var folder = VaultPath.Parent(n.Path);
        double s = q.Length == 0 ? 0 : Math.Max(Fuzzy.Score(q, n.Title) + 2, Fuzzy.Score(q, n.Path));
        return new PaletteItem
        {
            Title = n.Title,
            Detail = folder.Length > 0 ? folder + "/" : "",
            Color = n.Color,
            Glyph = n.Color == null ? "·" : "",
            Score = s,
            Run = () => OpenNote(n.Path),
        };
    }

    private IEnumerable<PaletteItem> NoteSource(string q)
    {
        if (q.StartsWith('/')) return TextSearch(q[1..]);
        if (q.StartsWith('#')) return TagItems(q[1..]);
        if (q.Length == 0)
        {
            var recent = Settings.RecentNotes.Select(Index.Get).OfType<NoteMeta>().ToList();
            var rest = Index.Notes.Except(recent).OrderBy(n => n.Title, StringComparer.OrdinalIgnoreCase);
            return recent.Concat(rest).Select(n => NoteItem(n, ""));
        }
        return Index.Notes.Select(n => NoteItem(n, q)).Where(i => i.Score >= 0)
            .Concat(TagItems(q).Select(t => { t.Score -= 4; return t; }))
            .OrderByDescending(i => i.Score);
    }

    internal IEnumerable<PaletteItem> CommandSource(string q)
    {
        if (q.StartsWith('/')) return TextSearch(q[1..]);
        if (q.StartsWith('#')) return TagItems(q[1..]);
        var cmds = Commands();
        if (q.Length == 0) return cmds;
        foreach (var c in cmds) c.Score = Fuzzy.Score(q, c.Title) + 3;
        return cmds.Where(c => c.Score >= 3)
            .Concat(Index.Notes.Select(n => NoteItem(n, q)).Where(i => i.Score >= 0))
            .Concat(TagItems(q).Select(t => { t.Score -= 4; return t; }))
            .OrderByDescending(i => i.Score);
    }

    private IEnumerable<PaletteItem> TagItems(string q)
    {
        foreach (var t in Index.AllTags())
        {
            var s = Fuzzy.Score(q, t);
            if (s < 0) continue;
            int n = Index.Notes.Count(x => x.Tags.Contains(t, StringComparer.OrdinalIgnoreCase));
            var tag = t;
            yield return new PaletteItem { Title = "#" + t, Detail = n == 1 ? "1 note" : n + " notes", Glyph = "#", Score = s, Run = () => ShowTag(tag) };
        }
    }

    private IEnumerable<PaletteItem> TextSearch(string q)
    {
        q = q.Trim();
        if (q.Length < 2) yield break;
        int count = 0;
        foreach (var (path, raw) in Vault.AllNoteTexts())
        {
            var body = NoteFile.Parse(raw).Body;
            var lines = body.Split('\n');
            var title = VaultPath.Title(path);
            bool titleHit = title.Contains(q, StringComparison.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                var line = i + 1;
                var p = path;
                yield return new PaletteItem
                {
                    Title = title,
                    Detail = lines[i].Trim().TrimEnd('\r'),
                    Glyph = "/",
                    Color = Index.Get(path)?.Color,
                    Run = () => OpenNote(p, line: line),
                };
                if (++count >= 80) yield break;
            }
            if (titleHit && !lines.Any(l => l.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                var p = path;
                yield return new PaletteItem { Title = title, Detail = "(title)", Glyph = "/", Run = () => OpenNote(p) };
            }
        }
    }

    private List<PaletteItem> Commands()
    {
        var list = new List<PaletteItem>
        {
            Cmd("New note", "Ctrl+N", () => NewNote()),
            Cmd("New folder", "Ctrl+Shift+N", () => NewFolderPrompt()),
        };
        if (_current != null)
        {
            var cur = _current;
            list.Add(Cmd("Move note to…", "", () => MovePrompt(cur)));
            list.Add(Cmd("Rename", "F2", () => StartRename()));
            list.Add(Cmd("Set color…", "", () => ColorPrompt(cur)));
            list.Add(Cmd("Add tag…", "", AddTagPrompt));
            list.Add(Cmd(_note?.Pinned == true ? "Unpin" : "Pin", "", () => TogglePin(cur)));
        }
        list.Add(Cmd("Toggle Live/Split", "Ctrl+E", ToggleSplit));
        if (_current != null) list.Add(Cmd("Show history", "Ctrl+H", ShowHistory));
        list.Add(Cmd("Search all notes", "Ctrl+Shift+F", () => OpenCommands("/")));
        list.Add(Cmd("Quick capture", _app.Settings.Hotkey, _app.ShowCapture));
        list.Add(Cmd("Import Google Keep…", "", () => _ = ImportKeepAsync()));
        list.Add(Cmd("Settings", "", _app.ShowSettings));
        list.Add(Cmd("Sync now", "", () => { _app.Engine.Wake(); ShowToast("Syncing…"); }));
        list.Add(Cmd("Check for updates", "", () => _ = _app.CheckForUpdateAsync(manual: true)));
        if (_current != null)
        {
            var cur = _current;
            list.Add(Cmd("Copy as Markdown", "", () => Clipboard.SetText(Editor.Document.Text)));
            list.Add(Cmd("Delete note", "", () => DeleteNote(cur)));
            list.Add(Cmd("Close note", "Ctrl+W", CloseNote));
        }
        return list;
    }

    private static PaletteItem Cmd(string title, string shortcut, Action run) =>
        new() { Title = title, Shortcut = shortcut, Glyph = ">", Run = run };

    private void ColorPrompt(string path)
    {
        Palette.Open(PaletteMode.Picker, "color", "pick a color", q =>
        {
            var items = new List<PaletteItem> { new() { Title = "none", Glyph = "○", Run = () => SetColor(path, null) } };
            items.AddRange(NoteFile.Colors.Select(c => new PaletteItem { Title = c, Color = c, Run = () => SetColor(path, c) }));
            return items.Where(i => Fuzzy.Score(q, i.Title) >= 0);
        });
    }

    // ================================================================ top bar, buttons

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var cur = _current;
        var menu = new ContextMenu { PlacementTarget = MoreButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(ColorMenu(cur));
        menu.Items.Add(Item("Tags…", "", AddTagPrompt));
        menu.Items.Add(Item(_note?.Pinned == true ? "Unpin" : "Pin", "", () => TogglePin(cur)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Rename", "F2", () => StartRename()));
        menu.Items.Add(Item("Move…", "", () => MovePrompt(cur)));
        menu.Items.Add(Item("Delete", "", () => DeleteNote(cur)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy as Markdown", "", () => Clipboard.SetText(Editor.Document.Text)));
        menu.IsOpen = true;
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenCommands();
    private void NewNoteButton_Click(object sender, RoutedEventArgs e) => NewNote();
    private void NewFolderButton_Click(object sender, RoutedEventArgs e) => NewFolderPrompt();
    private void SyncNow_Click(object sender, RoutedEventArgs e) { _app.Engine.Wake(); }

    /// <summary>Shows the bar that offers a downloaded update (or the download page when it can't install here).</summary>
    public void ShowUpdate(Version version, bool canInstall)
    {
        var v = version.ToString(3);
        UpdateButton.Content = canInstall ? $"Restart to update to {v}" : $"Tailnote {v} is out · Download";
        UpdateButton.ToolTip = canInstall
            ? "Installs the new version and reopens Tailnote. Notes and settings are kept."
            : "Tailnote can't replace its own files in this folder, so this opens the download page.";
        UpdateBar.Visibility = Visibility.Visible;
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e) => _app.InstallUpdate();
    private void Settings_Click(object sender, RoutedEventArgs e) => _app.ShowSettings();

    public async Task ImportKeepAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import Google Keep (Takeout .zip)",
            Filter = "Google Takeout zip (*.zip)|*.zip",
        };
        if (dlg.ShowDialog(this) != true) return;
        var client = _app.Engine.CurrentClient;
        if (client == null) { ShowToast("Set the hub URL in Settings first."); return; }
        ShowToast("Uploading to the hub…", sticky: true);
        try
        {
            await using var fs = File.OpenRead(dlg.FileName);
            var r = await client.ImportGoogleKeepAsync(fs);
            ShowToast($"Imported {r.Imported} notes into {r.Folder}/ · skipped {r.Skipped}.");
            _app.Engine.Wake();
        }
        catch (HubException ex)
        {
            ShowToast(ex.Code switch
            {
                "no_keep_notes" => "That zip has no Takeout/Keep notes.",
                "bad_zip" => "That file is not a zip.",
                _ => "The hub refused the import: " + ex.Message,
            });
        }
        catch (HubUnreachableException)
        {
            ShowToast("Import needs the hub, and it can't be reached right now.");
        }
    }

    // ================================================================ status, toast

    private void UpdateSyncStatus()
    {
        var eng = _app.Engine;
        var host = eng.HubHost;
        SyncText.Text = eng.StatusText() + (host.Length > 0 ? " · " + host : "");
        SyncDot.Fill = (Brush)FindResource(eng.Status switch
        {
            SyncStatus.Synced when eng.Pending == 0 => "Ok",
            SyncStatus.Synced or SyncStatus.Syncing => "Accent",
            SyncStatus.Idle => "TextSyntax",
            _ => "Warn",
        });
        SyncBlock.ToolTip = eng.LastError != null ? "Last error: " + eng.LastError : "Hub: " + (eng.CurrentClient?.BaseUrl ?? "not set");
    }

    /// <summary>Screenshot mode: a fixed status line.</summary>
    public void SetStatusForScreenshot(string text, string brushKey)
    {
        SyncText.Text = text;
        SyncDot.Fill = (Brush)FindResource(brushKey);
    }

    public void ShowToast(string text, bool sticky = false)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        if (!sticky) _toastTimer.Start();
    }

    private static Brush BrushFromHex(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    // ================================================================ keys

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift), alt = mods.HasFlag(ModifierKeys.Alt);

        if (Palette.IsOpen)
        {
            if (ctrl && !shift && key == Key.K) { e.Handled = true; Palette.Close(); }
            else if (ctrl && !shift && key == Key.P) { e.Handled = true; OpenJump(); }
            else if (ctrl && key == Key.Tab && Palette.Mode == PaletteMode.Recent) { e.Handled = true; Palette.MoveSelection(shift ? -1 : 1); }
            return;
        }

        bool inEditor = Editor.TextArea.IsKeyboardFocusWithin;
        void Done() => e.Handled = true;
        switch (key)
        {
            case Key.K when ctrl && !shift: Done(); OpenCommands(); break;
            case Key.P when ctrl && !shift: Done(); OpenJump(); break;
            case Key.N when ctrl && shift && !alt: Done(); NewFolderPrompt(); break;
            case Key.N when ctrl && !shift && !alt: Done(); NewNote(); break;
            case Key.E when ctrl && !shift: Done(); ToggleSplit(); break;
            case Key.B when ctrl && !shift && inEditor: Done(); WrapSelection("**"); break;
            case Key.I when ctrl && !shift && inEditor: Done(); WrapSelection("*"); break;
            case Key.C when ctrl && shift && _current != null: Done(); ToggleCheckboxOnLine(); break;
            case Key.F when ctrl && shift: Done(); OpenCommands("/"); break;
            case Key.F when ctrl && !shift && _current != null && !inEditor:
                Done();
                Editor.TextArea.Focus();
                _search?.Open();
                break;
            case Key.H when ctrl && !shift: Done(); ToggleHistory(); break;
            case Key.F2: Done(); StartRename(); break;
            case Key.W when ctrl && !shift: Done(); CloseNote(); break;
            case Key.Tab when ctrl: Done(); OpenRecent(); break;
            case Key.Left when alt && !ctrl: Done(); GoBack(); break;
            case Key.Right when alt && !ctrl: Done(); GoForward(); break;
            case Key.Escape when HistoryPanel.Visibility == Visibility.Visible && !inEditor: Done(); HideHistory(); break;
        }
    }

    private void GoBack()
    {
        while (_back.Count > 0)
        {
            var p = _back[^1];
            _back.RemoveAt(_back.Count - 1);
            if (!Vault.FileExists(p)) continue;
            if (_current != null) _forward.Add(_current);
            OpenNote(p, addHistory: false);
            return;
        }
    }

    private void GoForward()
    {
        while (_forward.Count > 0)
        {
            var p = _forward[^1];
            _forward.RemoveAt(_forward.Count - 1);
            if (!Vault.FileExists(p)) continue;
            if (_current != null) _back.Add(_current);
            OpenNote(p, addHistory: false);
            return;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.XButton1) GoBack();
        else if (e.ChangedButton == MouseButton.XButton2) GoForward();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        Save();
        Settings.ExpandedFolders = _expanded.ToList();
        _app.SaveSettingsNow();
        if (!_app.Quitting && !_app.ScreenshotMode)
        {
            // Keep running in the tray so the hotkey and sync keep working.
            e.Cancel = true;
            Hide();
            _app.ShowTrayHintOnce();
        }
    }

    // ================================================================ screenshot helpers

    public void PlaceCaret(int line, int column)
    {
        Editor.TextArea.Caret.Line = line;
        Editor.TextArea.Caret.Column = column;
        Editor.TextArea.Focus();
    }

    public void ShowPalette(string query) => OpenCommands(query);
}
