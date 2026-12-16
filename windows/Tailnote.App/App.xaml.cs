using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Tailnote.Core;
using WinForms = System.Windows.Forms;

namespace Tailnote.App;

public partial class App : Application
{
    public DataDirs Dirs { get; private set; } = null!;
    public AppSettings Settings { get; private set; } = null!;
    public Vault Vault { get; private set; } = null!;
    public NoteIndex Index { get; private set; } = null!;
    public SyncEngine Engine { get; private set; } = null!;
    public MainWindow? MainView { get; private set; }
    public bool Quitting { get; private set; }
    public bool ScreenshotMode { get; private set; }
    public string? HotkeyError { get; private set; }

    private bool _noSystem;
    private WinForms.NotifyIcon? _tray;
    private GlobalHotkey? _hotkey;
    private QuickCaptureWindow? _capture;
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _captureEvent;
    private readonly DispatcherTimer _settingsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _trayHintShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? Arg(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("unhandled: " + ex.Exception);
            ex.Handled = true;
            MainView?.ShowToast("Something went wrong: " + ex.Exception.Message);
        };

        var shot = Arg("--screenshot");
        var data = Arg("--data");
        if (args.Contains("--selftest"))
        {
            var dir = data ?? Path.Combine(Path.GetTempPath(), "tailnote-selftest");
            if (Directory.Exists(Path.Combine(dir, "vault"))) Directory.Delete(Path.Combine(dir, "vault"), true);
            Dirs = new DataDirs(dir);
            Log.File = Dirs.LogFile;
            _ = RunSelfTestAsync();
            return;
        }

        if (shot != null)
        {
            data ??= Path.Combine(Path.GetTempPath(), "tailnote-screenshot");
            Dirs = new DataDirs(data);
            Log.File = Dirs.LogFile;
            _ = RunScreenshotAsync(Path.GetFullPath(shot), Arg("--view") ?? "main");
            return;
        }

        Dirs = new DataDirs(data ?? DataDirs.DefaultRoot());
        Log.File = Dirs.LogFile;
        _noSystem = args.Contains("--no-system-integration");

        // One app per data folder: a second start shows the first one.
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Dirs.Root.ToLowerInvariant())))[..16];
        _mutex = new Mutex(true, "Tailnote-" + id, out bool first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Tailnote-show-" + id);
        _captureEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Tailnote-capture-" + id);
        if (!first)
        {
            (args.Contains("--capture") ? _captureEvent : _showEvent).Set();
            Shutdown();
            return;
        }
        new Thread(ListenForSecondInstance) { IsBackground = true, Name = "tailnote-ipc" }.Start();

        Settings = AppSettings.Load(Dirs.SettingsFile);
        if (!File.Exists(Dirs.SettingsFile)) Settings.Save(Dirs.SettingsFile);
        Vault = new Vault(Dirs);
        Index = new NoteIndex(Vault);
        Engine = new SyncEngine(Vault);
        Engine.BeforeApply = () => Dispatcher.InvokeAsync(() => MainView?.Save()).Task;
        _settingsTimer.Tick += (_, _) => { _settingsTimer.Stop(); SaveSettingsNow(); };

        ApplyClient();
        MainView = new MainWindow(this);
        if (!args.Contains("--background")) MainView.Show();
        CreateTray();
        if (!_noSystem)
        {
            RegisterHotkey();
            Autostart.Apply(Settings.StartWithWindows);
        }
        WatchVault();
        // Pull on resume and when the network comes back (SPEC 5).
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, ev) =>
        {
            if (ev.Mode == Microsoft.Win32.PowerModes.Resume) Engine.Wake();
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, _) => Engine.Wake();
        Engine.Start();
        if (args.Contains("--capture")) ShowCapture();
        // First run: there is no built-in hub, so ask for it.
        if (string.IsNullOrWhiteSpace(Settings.HubUrl) && !args.Contains("--background"))
            Dispatcher.BeginInvoke(new Action(ShowSettings), DispatcherPriority.ApplicationIdle);
        Log.Write($"started; data {Dirs.Root}; hub {Settings.HubUrl}; device {Settings.DeviceName}");
    }

    private void ListenForSecondInstance()
    {
        var handles = new WaitHandle[] { _showEvent!, _captureEvent! };
        while (true)
        {
            int i;
            try { i = WaitHandle.WaitAny(handles); }
            catch (ObjectDisposedException) { return; }
            Dispatcher.BeginInvoke(i == 0 ? ShowMain : ShowCapture);
        }
    }

    private FileSystemWatcher? _watcher;
    private readonly HashSet<string> _externalPaths = new(VaultPath.Comparer);
    private DispatcherTimer? _externalTimer;

    /// <summary>Edits made outside the app (another editor, Explorer) are refreshed and pushed like ours.</summary>
    private void WatchVault()
    {
        _externalTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _externalTimer.Tick += (_, _) =>
        {
            _externalTimer.Stop();
            List<string> paths;
            lock (_externalPaths) { paths = _externalPaths.ToList(); _externalPaths.Clear(); }
            if (paths.Count > 0) Vault.NotifyExternalChange(paths);
        };
        _watcher = new FileSystemWatcher(Dirs.Vault)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        void On(string? full)
        {
            if (full == null || full.EndsWith(Vault.TempSuffix, StringComparison.Ordinal)) return;
            string rel;
            try { rel = Vault.Rel(full); } catch (ArgumentException) { return; }
            lock (_externalPaths) _externalPaths.Add(rel);
            Dispatcher.BeginInvoke(() => { _externalTimer.Stop(); _externalTimer.Start(); });
        }
        _watcher.Changed += (_, e) => On(e.FullPath);
        _watcher.Created += (_, e) => On(e.FullPath);
        _watcher.Deleted += (_, e) => On(e.FullPath);
        _watcher.Renamed += (_, e) => { On(e.OldFullPath); On(e.FullPath); };
        _watcher.Error += (_, e) => Log.Write("watcher: " + e.GetException().Message);
        _watcher.EnableRaisingEvents = true;
    }

    private void ApplyClient()
    {
        if (string.IsNullOrWhiteSpace(Settings.HubUrl)) Engine.ClearClient();
        else Engine.SetClient(new HubClient(Settings.HubUrl, Settings.DeviceName, Settings.Token));
    }

    /// <summary>After the settings window saved.</summary>
    public void ApplySettings()
    {
        SaveSettingsNow();
        ApplyClient();
        if (!_noSystem)
        {
            RegisterHotkey();
            Autostart.Apply(Settings.StartWithWindows);
        }
    }

    private void RegisterHotkey()
    {
        _hotkey ??= new GlobalHotkey();
        _hotkey.Pressed -= ShowCapture;
        _hotkey.Pressed += ShowCapture;
        _hotkey.Register(Settings.Hotkey);
        HotkeyError = _hotkey.Error;
    }

    public void SaveSettingsSoon()
    {
        _settingsTimer.Stop();
        _settingsTimer.Start();
    }

    public void SaveSettingsNow()
    {
        if (Settings == null) return;
        try { Settings.Save(Dirs.SettingsFile); }
        catch (IOException ex) { Log.Write("settings: " + ex.Message); }
    }

    // ------------------------------------------------------------ windows

    public void ShowMain()
    {
        if (MainView == null) return;
        if (!MainView.IsVisible) MainView.Show();
        if (MainView.WindowState == WindowState.Minimized) MainView.WindowState = WindowState.Normal;
        MainView.Activate();
        Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(MainView).Handle);
    }

    public void ShowCapture()
    {
        _capture ??= new QuickCaptureWindow(this);
        if (_capture.IsVisible) { _capture.Activate(); return; }
        _capture.ShowCentered();
    }

    public void ShowSettings()
    {
        var w = new SettingsWindow(this);
        if (MainView is { IsVisible: true }) w.Owner = MainView;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
    }

    public void ShowTrayHintOnce()
    {
        if (_trayHintShown || _tray == null) return;
        _trayHintShown = true;
        _tray.ShowBalloonTip(3000, "Tailnote is still running",
            $"Sync and the {Settings.Hotkey} quick capture keep working. Quit from the tray icon.", WinForms.ToolTipIcon.None);
    }

    private void CreateTray()
    {
        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Tailnote.App;component/tailnote.ico"))!.Stream;
        var menu = new WinForms.ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(0x16, 0x19, 0x1E),
            ForeColor = System.Drawing.Color.FromArgb(0xE6, 0xE8, 0xEB),
            ShowImageMargin = false,
            Renderer = new WinForms.ToolStripProfessionalRenderer(new DarkColors()),
        };
        menu.Items.Add("Open Tailnote", null, (_, _) => ShowMain());
        menu.Items.Add("Quick capture", null, (_, _) => ShowCapture());
        menu.Items.Add("Sync now", null, (_, _) => Engine.Wake());
        menu.Items.Add("Settings", null, (_, _) => ShowSettings());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        _tray = new WinForms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream, new System.Drawing.Size(16, 16)),
            Text = "Tailnote",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseClick += (_, ev) => { if (ev.Button == WinForms.MouseButtons.Left) ShowMain(); };
        Engine.StatusChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (_tray != null) _tray.Text = ("Tailnote · " + Engine.StatusText()).Length > 63 ? "Tailnote" : "Tailnote · " + Engine.StatusText();
        });
    }

    private sealed class DarkColors : WinForms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color Pane = System.Drawing.Color.FromArgb(0x16, 0x19, 0x1E);
        private static readonly System.Drawing.Color Sel = System.Drawing.Color.FromArgb(0x23, 0x30, 0x3F);
        private static readonly System.Drawing.Color Line = System.Drawing.Color.FromArgb(0x2F, 0x36, 0x40);
        public override System.Drawing.Color ToolStripDropDownBackground => Pane;
        public override System.Drawing.Color MenuItemSelected => Sel;
        public override System.Drawing.Color MenuItemBorder => Sel;
        public override System.Drawing.Color MenuBorder => Line;
        public override System.Drawing.Color SeparatorDark => Line;
        public override System.Drawing.Color SeparatorLight => Pane;
        public override System.Drawing.Color ImageMarginGradientBegin => Pane;
        public override System.Drawing.Color ImageMarginGradientMiddle => Pane;
        public override System.Drawing.Color ImageMarginGradientEnd => Pane;
    }

    public void Quit()
    {
        Quitting = true;
        MainView?.Save();
        SaveSettingsNow();
        _ = FinishQuitAsync();
    }

    private async Task FinishQuitAsync()
    {
        try
        {
            // A last push of anything waiting, but never hang on a dead hub.
            await Task.WhenAny(Engine.StopAsync(), Task.Delay(1500));
        }
        catch (Exception) { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watcher?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _hotkey?.Dispose();
        try { Vault?.SaveState(); } catch (IOException) { }
        _mutex?.Dispose();
        base.OnExit(e);
    }

    // ------------------------------------------------------------ screenshots (hidden flag)

    private async Task RunScreenshotAsync(string outPng, string view)
    {
        ScreenshotMode = true;
        int code = 0;
        try
        {
            Sample.Ensure(Dirs);
            Settings = new AppSettings
            {
                HubUrl = "http://my-pc:8790",
                DeviceName = "desk-pc",
                LastNote = Sample.MainNote,
                RecentNotes = Sample.Recent.ToList(),
                ExpandedFolders = Sample.Expanded.ToList(),
                SplitView = view == "split",
            };
            Settings.Save(Dirs.SettingsFile);
            Vault = new Vault(Dirs);
            Index = new NoteIndex(Vault);
            Engine = new SyncEngine(Vault);
            Engine.SetClient(new HubClient(Settings.HubUrl, Settings.DeviceName, null));
            await Screenshot.CaptureAsync(this, view, outPng);
            MainView = Screenshot.LastMain;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Log.Write("screenshot failed: " + ex);
            code = 1;
        }
        Shutdown(code);
    }

    internal void SetMain(MainWindow w) => MainView = w;

    private async Task RunSelfTestAsync()
    {
        ScreenshotMode = true;
        int code;
        try
        {
            Sample.Ensure(Dirs);
            Settings = new AppSettings { HubUrl = "http://127.0.0.1:9", DeviceName = "selftest" };
            Vault = new Vault(Dirs);
            Index = new NoteIndex(Vault);
            Engine = new SyncEngine(Vault);
            Engine.SetClient(new HubClient(Settings.HubUrl, Settings.DeviceName, null));
            code = await SelfTest.RunAsync(this);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL crashed: " + ex);
            code = 2;
        }
        Shutdown(code);
    }
}
