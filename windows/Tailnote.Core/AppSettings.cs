using System.Text.Json;

namespace Tailnote.Core;

/// <summary>Where Tailnote keeps its data. Default %LOCALAPPDATA%\Tailnote; overridable with --data or TAILNOTE_DATA.</summary>
public sealed class DataDirs
{
    public string Root { get; }
    public string Vault => Path.Combine(Root, "vault");
    public string StateFile => Path.Combine(Root, "state.json");
    public string BasesDir => Path.Combine(Root, "bases");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string LogFile => Path.Combine(Root, "tailnote.log");

    public DataDirs(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Vault);
        Directory.CreateDirectory(BasesDir);
    }

    public static string DefaultRoot()
    {
        var env = Environment.GetEnvironmentVariable("TAILNOTE_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tailnote");
    }

    public static bool IsOverridden(string[] args) =>
        args.Contains("--data") || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TAILNOTE_DATA"));
}

public sealed class AppSettings
{
    /// <summary>No built-in hub: the user enters theirs (for example http://my-pc:8790) on first run.</summary>
    public string HubUrl { get; set; } = "";
    public string DeviceName { get; set; } = Environment.MachineName.ToLowerInvariant();
    public string Token { get; set; } = "";
    public string Hotkey { get; set; } = "Ctrl+Alt+N";
    public bool StartWithWindows { get; set; } = true;
    public string CaptureFolder { get; set; } = "Inbox";
    public bool SplitView { get; set; }
    public string? LastNote { get; set; }
    public List<string> RecentNotes { get; set; } = new();
    public List<string> ExpandedFolders { get; set; } = new();
    public double TreeWidth { get; set; } = 280;

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static AppSettings Load(string file)
    {
        try
        {
            if (File.Exists(file))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Opts) ?? new AppSettings();
        }
        catch (Exception) { /* fall back to defaults */ }
        return new AppSettings();
    }

    public void Save(string file)
    {
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, file, true);
    }
}
