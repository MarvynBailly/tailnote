using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Tailnote.Core;

namespace Tailnote.App;

/// <summary>Small always-on-top capture window (global hotkey). First line = title; Ctrl+Enter saves; Esc closes.</summary>
public partial class QuickCaptureWindow : Window
{
    private readonly App _app;
    private string _folder;

    public QuickCaptureWindow(App app)
    {
        _app = app;
        InitializeComponent();
        _folder = string.IsNullOrWhiteSpace(app.Settings.CaptureFolder) ? "Inbox" : app.Settings.CaptureFolder;
        FolderText.Text = _folder;
        Header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (!_saving && Body.Text.Length == 0 && IsVisible && !_menuOpen) Hide(); };
    }

    private bool _saving;
    private bool _menuOpen;

    public void ShowCentered()
    {
        Body.Text = "";
        _folder = string.IsNullOrWhiteSpace(_app.Settings.CaptureFolder) ? "Inbox" : _app.Settings.CaptureFolder;
        FolderText.Text = _folder;
        // Center on the screen that has the mouse.
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var src = PresentationSource.FromVisual(this);
        double scale = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        Left = screen.Left * scale + (screen.Width * scale - Width) / 2;
        Top = screen.Top * scale + (screen.Height * scale - Height) / 3;
        Show();
        Activate();
        Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        Body.Focus();
        Keyboard.Focus(Body);
    }

    public void SetSample(string text, string folder)
    {
        Body.Text = text;
        _folder = folder;
        FolderText.Text = folder;
        Body.CaretIndex = text.Length;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Hide(); }
        else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { e.Handled = true; SaveNote(); }
    }

    private void Body_TextChanged(object sender, TextChangedEventArgs e) =>
        Placeholder.Visibility = Body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    private void Save_Click(object sender, RoutedEventArgs e) => SaveNote();

    private void SaveNote()
    {
        var text = Body.Text.Replace("\r\n", "\n");
        if (text.Trim().Length == 0) { Hide(); return; }
        var lines = text.Split('\n').ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
        var title = lines[0].Trim().TrimStart('#').Trim();
        var body = string.Join("\n", lines.Skip(1)).Trim('\n');
        if (body.Length > 0) body += "\n";
        _saving = true;
        try
        {
            var path = _app.Vault.CreateNote(_folder, title, body);
            _app.Index.Refresh();
            _app.MainView?.ShowToast($"Saved to {VaultPath.Parent(path)}/{VaultPath.FileName(path)}");
            Body.Text = "";
            Hide();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save: " + ex.Message, "Tailnote");
        }
        finally { _saving = false; }
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FolderButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, MaxHeight = 320 };
        var folders = new List<string> { "Inbox" };
        _app.Index.Refresh();
        folders.AddRange(_app.Index.Folders.Where(f => !f.Equals("Inbox", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(40));
        foreach (var f in folders)
        {
            var mi = new MenuItem { Header = f + "/", FontFamily = (System.Windows.Media.FontFamily)FindResource("Mono") };
            var folder = f;
            mi.Click += (_, _) => { _folder = folder; FolderText.Text = folder; Body.Focus(); };
            menu.Items.Add(mi);
        }
        var root = new MenuItem { Header = "/ (vault root)", FontFamily = (System.Windows.Media.FontFamily)FindResource("Mono") };
        root.Click += (_, _) => { _folder = ""; FolderText.Text = "/"; Body.Focus(); };
        menu.Items.Add(root);
        _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        menu.IsOpen = true;
    }
}
