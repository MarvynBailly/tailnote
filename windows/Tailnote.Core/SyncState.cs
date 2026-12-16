using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tailnote.Core;

/// <summary>Per-path sync record: the hash of the version last synced with the hub (SPEC 5 "base").</summary>
public sealed class SyncEntry
{
    public string? Base { get; set; }
}

/// <summary>A rename or move done locally that still has to be sent as POST /move.</summary>
public sealed class PendingMove
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public bool IsFolder { get; set; }
}

/// <summary>Cached hash of a local file, valid while size and mtime are unchanged.</summary>
public sealed class HashCacheEntry
{
    public long Size { get; set; }
    public long Mtime { get; set; }
    public string Hash { get; set; } = "";
}

/// <summary>Everything the client remembers between runs (state.json).</summary>
public sealed class SyncState
{
    public long Seq { get; set; }
    public string? HubUrl { get; set; }

    [JsonIgnore]
    public Dictionary<string, SyncEntry> Entries { get; private set; } = new(VaultPath.Comparer);

    [JsonPropertyName("entries")]
    public Dictionary<string, SyncEntry> EntriesJson
    {
        get => Entries;
        set => Entries = new Dictionary<string, SyncEntry>(value, VaultPath.Comparer);
    }

    public List<PendingMove> Moves { get; set; } = new();

    [JsonIgnore]
    public Dictionary<string, HashCacheEntry> HashCache { get; private set; } = new(VaultPath.Comparer);

    [JsonPropertyName("hashCache")]
    public Dictionary<string, HashCacheEntry> HashCacheJson
    {
        get => HashCache;
        set => HashCache = new Dictionary<string, HashCacheEntry>(value, VaultPath.Comparer);
    }

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    public static SyncState Load(string file)
    {
        try
        {
            if (File.Exists(file))
                return JsonSerializer.Deserialize<SyncState>(File.ReadAllText(file), Opts) ?? new SyncState();
        }
        catch (Exception e)
        {
            Log.Write("state.json unreadable, starting fresh: " + e.Message);
        }
        return new SyncState();
    }

    public void Save(string file)
    {
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, file, true);
    }
}

public static class Log
{
    private static readonly object Gate = new();
    public static string? File { get; set; }

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}";
        System.Diagnostics.Debug.WriteLine(line);
        if (File == null) return;
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(File);
                if (fi.Exists && fi.Length > 2_000_000) fi.Delete();
                System.IO.File.AppendAllText(File, line + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
