using System.Text.RegularExpressions;

namespace Tailnote.Core;

public readonly record struct WikiLink(int Start, int Length, string Target, string? Alias)
{
    public string Display => Alias ?? Target;
    /// <summary>Offset of the shown text inside the link (after "[[" and "target|").</summary>
    public int DisplayStart => Alias == null ? Start + 2 : Start + 2 + Target.Length + 1;
    public int DisplayLength => Display.Length;
}

/// <summary>[[links]] between notes (SPEC 2.4).</summary>
public static partial class Links
{
    [GeneratedRegex(@"\[\[(?<t>[^\[\]\|\n\r]+?)(?:\|(?<a>[^\[\]\n\r]*))?\]\]")]
    private static partial Regex WikiRegex();

    public static IEnumerable<WikiLink> FindWikiLinks(string text)
    {
        foreach (Match m in WikiRegex().Matches(text))
        {
            var t = m.Groups["t"].Value;
            var a = m.Groups["a"].Success ? m.Groups["a"].Value : null;
            if (t.Trim().Length == 0) continue;
            yield return new WikiLink(m.Index, m.Length, t, string.IsNullOrEmpty(a) ? null : a);
        }
    }

    /// <summary>
    /// Finds the note a link points to. <paramref name="notes"/> are vault paths of the notes (".md").
    /// Title links compare file names case-insensitively; when several match, prefer the linking
    /// note's folder, then the shortest path, then alphabetical. Path links ("A/B/Title") match exactly
    /// (case-insensitively). Returns null when the note is missing.
    /// </summary>
    public static string? Resolve(IEnumerable<string> notes, string fromNotePath, string target)
    {
        target = VaultPath.Nfc(target.Trim());
        if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) target = target[..^3];
        var hash = target.IndexOf('#');
        if (hash > 0) target = target[..hash].TrimEnd();
        if (target.Length == 0) return null;
        var visible = notes.Where(p => VaultPath.IsNote(p) && !VaultPath.IsHidden(p));
        if (target.Contains('/'))
        {
            var want = target.TrimStart('/') + ".md";
            return visible.FirstOrDefault(p => VaultPath.EqualsPath(p, want));
        }
        var folder = VaultPath.Parent(fromNotePath);
        return visible
            .Where(p => string.Equals(VaultPath.Title(p), target, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => VaultPath.EqualsPath(VaultPath.Parent(p), folder) ? 0 : 1)
            .ThenBy(p => p.Length)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>Where opening a link to a missing note creates it: in the linking note's folder
    /// (a path link creates that path from the vault root).</summary>
    public static string NewNotePathFor(string fromNotePath, string target)
    {
        target = target.Trim();
        if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) target = target[..^3];
        if (target.Contains('/'))
        {
            var segs = target.Trim('/').Split('/').Select(VaultPath.SanitizeName);
            return string.Join('/', segs) + ".md";
        }
        return VaultPath.Combine(VaultPath.Parent(fromNotePath), VaultPath.SanitizeName(target) + ".md");
    }
}
