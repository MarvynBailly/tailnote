using System.Windows;
using System.Windows.Input;
using Tailnote.Core;

namespace Tailnote.App;

public partial class SettingsWindow : Window
{
    public static readonly KeyValuePair<string, string>[] ShortcutList =
    {
        new("Ctrl+K", "Command palette"),
        new("Ctrl+P", "Jump to note"),
        new("Ctrl+N", "New note in the current folder"),
        new("Ctrl+Shift+N", "New folder"),
        new("Ctrl+E", "Toggle Live / Split"),
        new("Ctrl+B", "Bold"),
        new("Ctrl+I", "Italic"),
        new("Ctrl+Shift+C", "Toggle the checkbox on the line"),
        new("Ctrl+F", "Find in note"),
        new("Ctrl+Shift+F", "Search all notes (palette in / mode)"),
        new("Ctrl+H", "Version history"),
        new("F2", "Rename"),
        new("Ctrl+W", "Close note"),
        new("Ctrl+Tab", "Recent notes"),
        new("Alt+Left / Alt+Right", "Back / forward"),
        new("Ctrl+click", "Open a link or [[note]]"),
        new("Ctrl+V", "Paste an image into the note"),
        new("[[", "Link to a note"),
    };

    private readonly App _app;

    public SettingsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Native.UseDarkChrome(this);
        var s = app.Settings;
        HubUrl.Text = s.HubUrl;
        DeviceName.Text = s.DeviceName;
        Token.Password = s.Token;
        Hotkey.Text = s.Hotkey;
        CaptureFolder.Text = s.CaptureFolder;
        StartWithWindows.IsChecked = s.StartWithWindows;
        DataDir.Text = "Data: " + app.Dirs.Root;
        VersionText.Text = "Version " + app.AppVersion.ToString(3);
        var list = ShortcutList.ToList();
        list.Insert(0, new(s.Hotkey, "Quick capture, from anywhere"));
        Shortcuts.ItemsSource = list;
        if (app.HotkeyError != null) HotkeyHelp.Text = app.HotkeyError;
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        VersionText.Text = "Checking…";
        var said = await _app.CheckForUpdateAsync(manual: true);
        VersionText.Text = "Version " + _app.AppVersion.ToString(3) + (said != null ? " · " + said : "");
        button.IsEnabled = true;
    }

    private void Hotkey_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;
        if (key == Key.Tab) { e.Handled = false; return; }
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None) { HotkeyHelp.Text = "Add Ctrl, Alt, Shift or Win."; return; }
        Hotkey.Text = GlobalHotkey.Format(mods, key);
        HotkeyHelp.Text = "Press Save to use " + Hotkey.Text + ".";
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        TestButton.IsEnabled = false;
        TestResult.Foreground = (System.Windows.Media.Brush)FindResource("TextMuted");
        TestResult.Text = "Connecting…";
        try
        {
            using var c = new HubClient(HubUrl.Text, DeviceName.Text.Trim(), Token.Password, TimeSpan.FromSeconds(8));
            var info = await c.InfoAsync(); // with a token configured on the hub, a wrong one gets 401
            TestResult.Foreground = (System.Windows.Media.Brush)FindResource("Ok");
            TestResult.Text = $"Connected: {info.Name} {info.Version}, protocol {info.Protocol}, seq {info.Seq}{(info.Auth ? ", token accepted" : "")}";
        }
        catch (HubException ex) when (ex.Status == 401)
        {
            TestResult.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
            TestResult.Text = "The hub wants a token (or this one is wrong).";
        }
        catch (Exception ex) when (ex is HubUnreachableException or HubException or UriFormatException or ArgumentException)
        {
            TestResult.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
            TestResult.Text = "Can't reach the hub: " + ex.Message;
        }
        finally { TestButton.IsEnabled = true; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings;
        var device = DeviceName.Text.Trim();
        s.HubUrl = HubUrl.Text.Trim();
        s.DeviceName = device.Length > 0 ? device : Environment.MachineName.ToLowerInvariant();
        s.Token = Token.Password.Trim();
        s.Hotkey = Hotkey.Text.Trim();
        s.CaptureFolder = CaptureFolder.Text.Trim().Trim('/');
        s.StartWithWindows = StartWithWindows.IsChecked == true;
        _app.ApplySettings();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
