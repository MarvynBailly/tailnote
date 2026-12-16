using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Tailnote.Core;

namespace Tailnote.App;

internal static partial class Native
{
    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Dark title bar (and caption color on Windows 11) so the chrome matches bg.app.</summary>
    public static void UseDarkChrome(Window w)
    {
        void Apply()
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int on = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int caption = 0x00181411; // COLORREF of #111418 (0x00BBGGRR)
            _ = DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR
            int border = 0x00312A25; // #252A31
            _ = DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
        }
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply();
        else w.SourceInitialized += (_, _) => Apply();
    }
}

/// <summary>A global hotkey through RegisterHotKey on a message-only window.</summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int Id = 0x7A11;
    private readonly HwndSource _source;
    private bool _registered;
    public event Action? Pressed;
    public string? Error { get; private set; }

    public GlobalHotkey()
    {
        var p = new HwndSourceParameters("TailnoteHotkey") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }; // HWND_MESSAGE
        _source = new HwndSource(p);
        _source.AddHook(Hook);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == Id)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public bool Register(string gesture)
    {
        Unregister();
        if (!TryParse(gesture, out var mods, out var key))
        {
            Error = $"\"{gesture}\" is not a key combination";
            return false;
        }
        uint m = 0x4000; // MOD_NOREPEAT
        if (mods.HasFlag(ModifierKeys.Alt)) m |= 0x1;
        if (mods.HasFlag(ModifierKeys.Control)) m |= 0x2;
        if (mods.HasFlag(ModifierKeys.Shift)) m |= 0x4;
        if (mods.HasFlag(ModifierKeys.Windows)) m |= 0x8;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        _registered = Native.RegisterHotKey(_source.Handle, Id, m, vk);
        Error = _registered ? null : $"{gesture} is already used by another app";
        if (!_registered) Log.Write("hotkey: " + Error);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered) Native.UnregisterHotKey(_source.Handle, Id);
        _registered = false;
    }

    public static bool TryParse(string text, out ModifierKeys mods, out Key key)
    {
        mods = ModifierKeys.None;
        key = Key.None;
        foreach (var raw in (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "win": case "windows": mods |= ModifierKeys.Windows; break;
                default:
                    if (!Enum.TryParse(raw, true, out key))
                    {
                        if (raw.Length == 1 && char.IsDigit(raw[0])) key = Key.D0 + (raw[0] - '0');
                        else return false;
                    }
                    break;
            }
        }
        return key != Key.None && mods != ModifierKeys.None;
    }

    public static string Format(ModifierKeys mods, Key key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        var k = key >= Key.D0 && key <= Key.D9 ? ((int)(key - Key.D0)).ToString() : key.ToString();
        parts.Add(k);
        return string.Join("+", parts);
    }

    public void Dispose()
    {
        Unregister();
        _source.Dispose();
    }
}

/// <summary>Start with Windows through HKCU\...\Run.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Tailnote";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                var exe = Environment.ProcessPath ?? "";
                key.SetValue(Name, $"\"{exe}\" --background");
            }
            else if (key.GetValue(Name) != null) key.DeleteValue(Name);
        }
        catch (Exception e)
        {
            Log.Write("autostart: " + e.Message);
        }
    }
}
