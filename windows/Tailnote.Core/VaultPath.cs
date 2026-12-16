using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tailnote.Core;

/// <summary>Path rules from SPEC 2.1: vault-relative, '/'-separated, NFC, Windows-safe segments.</summary>
public static partial class VaultPath
{
    public const int MaxSegment = 120;
    /// <summary>Longest base name we generate, leaving room for " 99", conflict suffixes and ".md".</summary>
    public const int MaxGeneratedName = 110;
    private const string Forbidden = "\\/:*?\"<>|";

    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public static bool IsForbiddenChar(char c) => Forbidden.IndexOf(c) >= 0 || c < 32 || c == 127;

    public static string Nfc(string s) => s.IsNormalized(NormalizationForm.FormC) ? s : s.Normalize(NormalizationForm.FormC);

    public static bool IsValidSegment(string seg)
    {
        if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..") return false;
        if (seg.Length > MaxSegment) return false;
        if (seg.EndsWith(' ') || seg.EndsWith('.')) return false;
        foreach (var c in seg) if (IsForbiddenChar(c)) return false;
        return true;
    }

    public static bool IsValid(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        path = Nfc(path);
        if (path.StartsWith('/') || path.EndsWith('/')) return false;
        var parts = path.Split('/');
        if (parts[0] == ".git") return false;
        return parts.All(IsValidSegment);
    }

    /// <summary>Turns a note title into a file name (without ".md") per SPEC 2.1.</summary>
    public static string SanitizeName(string? title)
    {
        title ??= "";
        var sb = new StringBuilder(title.Length);
        foreach (var c in title) sb.Append(IsForbiddenChar(c) ? '-' : c);
        var name = Nfc(sb.ToString()).TrimStart();
        name = name.TrimEnd(' ', '.');
        if (name.Length > MaxGeneratedName) name = name[..MaxGeneratedName].TrimEnd(' ', '.');
        if (name.Length == 0) return "Untitled";
        // A name starting with '.' or '_' would make the note hidden (SPEC 2); keep it visible.
        if (name[0] == '.' || name[0] == '_') name = "-" + name[1..];
        return name;
    }

    /// <summary>Returns "folder/name.ext", adding " 2", " 3", … to the name while <paramref name="exists"/> says it is taken.</summary>
    public static string Unique(string folder, string name, string ext, Func<string, bool> exists)
    {
        string Make(string n) => Combine(folder, n + ext);
        var candidate = Make(name);
        for (int i = 2; exists(candidate); i++) candidate = Make(name + " " + i.ToString(CultureInfo.InvariantCulture));
        return candidate;
    }

    public static string Combine(string folder, string name) => string.IsNullOrEmpty(folder) ? name : folder + "/" + name;

    public static string Parent(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? "" : path[..i];
    }

    public static string FileName(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? path : path[(i + 1)..];
    }

    /// <summary>The note title: file name without ".md".</summary>
    public static string Title(string path)
    {
        var n = FileName(path);
        return n.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? n[..^3] : n;
    }

    public static bool IsNote(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>A path is hidden when any segment starts with '.' or '_' (SPEC 2).</summary>
    public static bool IsHidden(string path) => path.Split('/').Any(s => s.StartsWith('.') || s.StartsWith('_'));

    public static bool IsUnder(string path, string folder) =>
        folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    public static bool EqualsPath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------ conflicts (SPEC 2.5)

    /// <summary>"&lt;Title&gt; (conflict YYYY-MM-DD &lt;device&gt;).md" beside the note.</summary>
    public static string ConflictPath(string path, DateTime utcNow, string device, Func<string, bool> exists)
    {
        var folder = Parent(path);
        var fileName = FileName(path);
        var dot = fileName.LastIndexOf('.');
        var stem = IsNote(path) ? fileName[..^3] : (dot > 0 ? fileName[..dot] : fileName);
        var ext = IsNote(path) ? ".md" : (dot > 0 ? fileName[dot..] : "");
        var dev = SanitizeDevice(device);
        var suffix = $" (conflict {utcNow:yyyy-MM-dd} {dev})";
        var maxStem = MaxSegment - suffix.Length - ext.Length - 3;
        if (stem.Length > maxStem) stem = stem[..Math.Max(1, maxStem)].TrimEnd(' ', '.');
        return Unique(folder, stem + suffix, ext, exists);
    }

    public static string SanitizeDevice(string device)
    {
        var sb = new StringBuilder();
        foreach (var c in device.Trim()) sb.Append(IsForbiddenChar(c) || c == '(' || c == ')' ? '-' : c);
        var s = sb.ToString().Trim();
        if (s.Length > 40) s = s[..40];
        return s.Length == 0 ? "device" : s;
    }

    [GeneratedRegex(@"^(?<title>.+) \(conflict (?<date>\d{4}-\d{2}-\d{2}) (?<device>[^()]+)\)(?: \d+)?$")]
    private static partial Regex ConflictTitleRegex();

    /// <summary>For a conflict copy title, the original note title; otherwise null.</summary>
    public static string? ConflictOriginalTitle(string title)
    {
        var m = ConflictTitleRegex().Match(title);
        return m.Success ? m.Groups["title"].Value : null;
    }

    public static bool IsConflictCopy(string path) => IsNote(path) && ConflictOriginalTitle(Title(path)) != null;

    // ------------------------------------------------------------ attachments (SPEC 2.3)

    private const string IdAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    public static string NewAttachmentPath(DateTime utcNow, string ext)
    {
        ext = ext.TrimStart('.').ToLowerInvariant();
        if (ext == "jpeg") ext = "jpg";
        Span<char> id = stackalloc char[12];
        for (int i = 0; i < id.Length; i++)
            id[i] = IdAlphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(IdAlphabet.Length)];
        return $"_attachments/{utcNow:yyyy}/{utcNow:MM}/{new string(id)}.{ext}";
    }

    /// <summary>Resolves an image/link target from a note: "/x" is vault-root relative, else relative to the note's folder.
    /// Returns null for URLs and paths that leave the vault.</summary>
    public static string? ResolveRelative(string notePath, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        target = target.Trim();
        if (target.StartsWith('<') && target.EndsWith('>')) target = target[1..^1];
        if (Regex.IsMatch(target, "^[a-zA-Z][a-zA-Z0-9+.-]*:")) return null; // http:, file:, data:, C:
        try { target = Uri.UnescapeDataString(target); } catch (UriFormatException) { }
        var hash = target.IndexOf('#');
        if (hash >= 0) target = target[..hash];
        List<string> parts;
        if (target.StartsWith('/')) parts = new List<string>();
        else
        {
            var parent = Parent(notePath);
            parts = parent.Length == 0 ? new List<string>() : parent.Split('/').ToList();
        }
        foreach (var seg in target.Split('/', '\\'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(seg);
        }
        return parts.Count == 0 ? null : Nfc(string.Join('/', parts));
    }
}
