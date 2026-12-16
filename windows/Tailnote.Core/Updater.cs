using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Tailnote.Core;

/// <summary>A newer release: its version and the Windows zip to download.</summary>
public sealed record UpdateInfo(Version Version, string ZipUrl, long ZipSize);

/// <summary>
/// Updates the Windows app from GitHub releases: finds a newer release, downloads its
/// tailnote-windows-X.Y.Z.zip, and swaps the files beside the running exe. A running exe can be
/// renamed but not overwritten, so each replaced file is moved to *.old first and deleted on the
/// next start.
/// </summary>
public sealed class Updater : IDisposable
{
    public const string DefaultFeed = "https://api.github.com/repos/MarvynBailly/tailnote/releases/latest";
    public const string ReleasesPage = "https://github.com/MarvynBailly/tailnote/releases";
    public const string OldSuffix = ".old";

    private readonly HttpClient _http;
    private readonly string _feed;

    public Updater(Version current, string? feed = null)
    {
        Current = current;
        _feed = string.IsNullOrWhiteSpace(feed) ? DefaultFeed : feed;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Tailnote", current.ToString(3)));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public Version Current { get; }

    /// <summary>Builds from a checkout (version 0.0.0) never update themselves.</summary>
    public bool IsDevBuild => Current <= new Version(0, 0, 0);

    /// <summary>"v0.1.2" or "0.1.2" to 0.1.2; null when it isn't a plain release version.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(t, out var v) || v.Build < 0) return null;
        return new Version(v.Major, v.Minor, v.Build);
    }

    /// <summary>Reads a GitHub "release" object; null when it has no usable Windows zip.</summary>
    public static UpdateInfo? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
        var version = ParseTag(root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null);
        if (version == null || !root.TryGetProperty("assets", out var assets)) return null;
        var want = $"tailnote-windows-{version.ToString(3)}.zip";
        foreach (var a in assets.EnumerateArray())
        {
            if (!string.Equals(a.GetProperty("name").GetString(), want, StringComparison.OrdinalIgnoreCase)) continue;
            var url = a.GetProperty("browser_download_url").GetString();
            var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            if (url != null) return new UpdateInfo(version, url, size);
        }
        return null;
    }

    /// <summary>The latest release when it is newer than this build, else null.</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync(_feed, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var info = ParseRelease(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return info != null && info.Version > Current ? info : null;
    }

    /// <summary>
    /// Downloads and unpacks the release under <paramref name="workDir"/>; returns the folder that
    /// holds the new Tailnote.App.exe. A finished download is reused.
    /// </summary>
    public async Task<string> DownloadAsync(UpdateInfo info, string workDir, string exeName, CancellationToken ct = default)
    {
        var v = info.Version.ToString(3);
        var unpacked = Path.Combine(workDir, v);
        var ready = FindExeDir(unpacked, exeName);
        if (ready != null && File.Exists(Path.Combine(unpacked, ".complete"))) return ready;

        Directory.CreateDirectory(workDir);
        foreach (var stale in Directory.EnumerateFileSystemEntries(workDir))
        {
            try
            {
                if (Directory.Exists(stale)) Directory.Delete(stale, true); else File.Delete(stale);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var zip = Path.Combine(workDir, $"tailnote-windows-{v}.zip");
        var part = zip + ".part";
        using (var resp = await _http.GetAsync(info.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(part);
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }
        var got = new FileInfo(part).Length;
        if (info.ZipSize > 0 && got != info.ZipSize)
        {
            File.Delete(part);
            throw new IOException($"the download was {got} bytes, expected {info.ZipSize}");
        }
        File.Move(part, zip, true);

        ZipFile.ExtractToDirectory(zip, unpacked, true);
        File.Delete(zip);
        ready = FindExeDir(unpacked, exeName) ?? throw new IOException($"the release has no {exeName}");
        File.WriteAllText(Path.Combine(unpacked, ".complete"), v);
        return ready;
    }

    private static string? FindExeDir(string dir, string exeName)
    {
        if (!Directory.Exists(dir)) return null;
        var exe = Directory.EnumerateFiles(dir, exeName, SearchOption.AllDirectories).FirstOrDefault();
        return exe == null ? null : Path.GetDirectoryName(exe);
    }

    /// <summary>True when files can be created and renamed in <paramref name="dir"/>.</summary>
    public static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".tailnote-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Copies every file of <paramref name="fromDir"/> into <paramref name="installDir"/>. A file that
    /// exists there (the running exe included) is renamed to *.old first. On failure the renamed
    /// files are put back.
    /// </summary>
    public static void Install(string fromDir, string installDir)
    {
        var moved = new List<(string Target, string Old)>();
        var added = new List<string>();
        try
        {
            foreach (var src in Directory.EnumerateFiles(fromDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(fromDir, src);
                if (rel == ".complete") continue;
                var target = Path.Combine(installDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    var old = target + OldSuffix;
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(target, old);
                    moved.Add((target, old));
                }
                else added.Add(target);
                File.Copy(src, target);
            }
        }
        catch
        {
            foreach (var f in added) TryDelete(f);
            foreach (var (target, old) in moved)
            {
                TryDelete(target);
                try { File.Move(old, target); } catch (IOException) { }
            }
            throw;
        }
    }

    /// <summary>Deletes the *.old files a previous update left (they are free once that process exited).</summary>
    public static void CleanUpOldFiles(string installDir)
    {
        if (!Directory.Exists(installDir)) return;
        foreach (var f in Directory.EnumerateFiles(installDir, "*" + OldSuffix, SearchOption.AllDirectories))
            TryDelete(f);
    }

    /// <summary>Deletes downloads of versions this build already is (or is newer than).</summary>
    public static void CleanUpDownloads(string workDir, Version current)
    {
        if (!Directory.Exists(workDir)) return;
        foreach (var d in Directory.EnumerateDirectories(workDir))
        {
            var v = ParseTag(Path.GetFileName(d));
            if (v != null && v > current) continue;
            try { Directory.Delete(d, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Waits up to <paramref name="timeout"/> for the process that started this update to exit.</summary>
    public static void WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit(timeout);
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }

    private static void TryDelete(string f)
    {
        try { File.Delete(f); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => _http.Dispose();
}
