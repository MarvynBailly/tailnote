using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tailnote.Core;

/// <summary>
/// A note's text split into the front matter block (SPEC 2.2) and the body.
/// Unknown keys, their order and unparseable lines are kept; the body is never touched.
/// When nothing in the block was changed, <see cref="ToText"/> returns the original bytes.
/// </summary>
public sealed partial class NoteFile
{
    public static readonly string[] Colors = { "red", "orange", "yellow", "green", "teal", "blue", "purple", "pink", "gray" };

    private sealed class Line
    {
        public string? Key;       // null: a line we keep verbatim
        public string Raw = "";   // value text after "key: " (or the whole line when Key is null)
        public string Text => Key == null ? Raw : (Raw.Length == 0 ? Key + ":" : Key + ": " + Raw);
    }

    private readonly List<Line> _lines = new();
    private string? _originalHeader;  // exactly as read, including the closing "---" line ending
    private bool _modified;

    public string Body { get; set; } = "";
    public bool HasFrontMatter => _lines.Count > 0;

    [GeneratedRegex(@"^(?<k>[A-Za-z0-9_][A-Za-z0-9_.-]*):(?:[ \t]+(?<v>.*?))?[ \t]*$")]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"^[\p{L}\p{N}_/-]{1,40}$")]
    private static partial Regex TagRegex();

    public static bool IsValidTag(string tag) => TagRegex().IsMatch(tag);

    public static NoteFile Parse(string text)
    {
        var nf = new NoteFile();
        int first;
        if (text.StartsWith("---\n", StringComparison.Ordinal)) first = 4;
        else if (text.StartsWith("---\r\n", StringComparison.Ordinal)) first = 5;
        else { nf.Body = text; return nf; }

        int pos = first;
        var lines = new List<string>();
        while (pos <= text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            var line = text[pos..end];
            if (line.EndsWith('\r')) line = line[..^1];
            if (line == "---")
            {
                int after = nl < 0 ? text.Length : nl + 1;
                nf._originalHeader = text[..after];
                nf.Body = text[after..];
                foreach (var l in lines)
                {
                    var m = KeyLine().Match(l);
                    nf._lines.Add(m.Success
                        ? new Line { Key = m.Groups["k"].Value, Raw = m.Groups["v"].Value }
                        : new Line { Key = null, Raw = l });
                }
                return nf;
            }
            lines.Add(line);
            if (nl < 0) break;
            pos = nl + 1;
        }
        // No closing line: not front matter.
        nf.Body = text;
        return nf;
    }

    public string HeaderText()
    {
        if (!_modified && _originalHeader != null) return _originalHeader;
        if (!_lines.Any(l => l.Key != null || l.Raw.Trim().Length > 0)) return "";
        var sb = new StringBuilder("---\n");
        foreach (var l in _lines) sb.Append(l.Text).Append('\n');
        sb.Append("---\n");
        return sb.ToString();
    }

    public string ToText() => HeaderText() + Body;

    public byte[] ToBytes() => new UTF8Encoding(false).GetBytes(ToText());

    // ------------------------------------------------------------ generic access

    public IEnumerable<string> Keys => _lines.Where(l => l.Key != null).Select(l => l.Key!);

    public string? GetRaw(string key) => _lines.FirstOrDefault(l => l.Key == key)?.Raw;

    public string? GetScalar(string key)
    {
        var raw = GetRaw(key);
        return raw == null ? null : Unquote(raw.Trim());
    }

    public List<string> GetList(string key)
    {
        var raw = GetRaw(key)?.Trim();
        if (string.IsNullOrEmpty(raw)) return new List<string>();
        if (raw.StartsWith('[') && raw.EndsWith(']'))
            return raw[1..^1].Split(',').Select(s => Unquote(s.Trim())).Where(s => s.Length > 0).ToList();
        return new List<string> { Unquote(raw) };
    }

    /// <summary>Sets a key's raw value (in place if present, else appended). A null value removes the key.</summary>
    public void SetRaw(string key, string? raw)
    {
        var line = _lines.FirstOrDefault(l => l.Key == key);
        if (raw == null)
        {
            if (line != null) { _lines.RemoveAll(l => l.Key == key); _modified = true; }
            return;
        }
        if (line == null) { _lines.Add(new Line { Key = key, Raw = raw }); _modified = true; }
        else if (line.Raw != raw) { line.Raw = raw; _modified = true; }
    }

    private static string Unquote(string s) =>
        s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    // ------------------------------------------------------------ known keys

    public string? Color
    {
        get
        {
            var c = GetScalar("color")?.ToLowerInvariant();
            return c != null && Colors.Contains(c) ? c : null;
        }
        set => SetRaw("color", string.IsNullOrEmpty(value) ? null : value.ToLowerInvariant());
    }

    public List<string> Tags
    {
        get => GetList("tags").Where(IsValidTag).ToList();
        set
        {
            var distinct = new List<string>();
            foreach (var t in value)
                if (IsValidTag(t) && !distinct.Contains(t, StringComparer.OrdinalIgnoreCase)) distinct.Add(t);
            SetRaw("tags", distinct.Count == 0 ? null : "[" + string.Join(", ", distinct) + "]");
        }
    }

    public bool Pinned
    {
        get => string.Equals(GetScalar("pinned"), "true", StringComparison.OrdinalIgnoreCase);
        set => SetRaw("pinned", value ? "true" : null);
    }

    public DateTime? Created
    {
        get
        {
            var s = GetScalar("created");
            if (s != null && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var d))
                return d.UtcDateTime;
            return null;
        }
        set => SetRaw("created", value?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    public static string ColorHex(string? color) => color switch
    {
        "red" => "#F47067",
        "orange" => "#F69D50",
        "yellow" => "#E3B341",
        "green" => "#56D364",
        "teal" => "#39C5CF",
        "blue" => "#6CB6FF",
        "purple" => "#B083F0",
        "pink" => "#F778BA",
        "gray" => "#8A939D",
        _ => "#00000000",
    };
}
