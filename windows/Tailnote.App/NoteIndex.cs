using System.IO;
using System.Windows;
using System.Windows.Media;
using Tailnote.Core;

namespace Tailnote.App;

public sealed class NoteMeta
{
    public string Path { get; init; } = "";
    public string Title => VaultPath.Title(Path);
    public string? Color { get; init; }
    public bool Pinned { get; init; }
    public List<string> Tags { get; init; } = new();
    public DateTime Mtime { get; init; }
}

/// <summary>Titles, colors, pins and tags of all visible notes (read from the front matter).</summary>
public sealed class NoteIndex
{
    private readonly Vault _vault;
    private Dictionary<string, NoteMeta> _cache = new(VaultPath.Comparer);

    public NoteIndex(Vault vault) => _vault = vault;

    public IReadOnlyCollection<NoteMeta> Notes => _cache.Values;
    public List<string> Files { get; private set; } = new();
    public List<string> Folders { get; private set; } = new();

    public void Refresh()
    {
        var files = _vault.EnumerateFiles();
        var next = new Dictionary<string, NoteMeta>(VaultPath.Comparer);
        foreach (var f in files)
        {
            if (!VaultPath.IsNote(f) || VaultPath.IsHidden(f)) continue;
            DateTime mt;
            try { mt = File.GetLastWriteTimeUtc(_vault.Abs(f)); }
            catch (IOException) { continue; }
            if (_cache.TryGetValue(f, out var old) && old.Mtime == mt && old.Path == f) { next[f] = old; continue; }
            NoteFile nf;
            try { nf = _vault.ReadNote(f); }
            catch (IOException) { continue; }
            next[f] = new NoteMeta { Path = f, Color = nf.Color, Pinned = nf.Pinned, Tags = nf.Tags, Mtime = mt };
        }
        _cache = next;
        Files = files.Where(f => !VaultPath.IsHidden(f)).ToList();
        Folders = _vault.EnumerateFolders().Where(f => !VaultPath.IsHidden(f)).ToList();
    }

    public NoteMeta? Get(string path) => _cache.TryGetValue(path, out var m) ? m : null;

    public string? Resolve(string fromNote, string target) => Links.Resolve(_cache.Keys, fromNote, target);

    public bool Exists(string fromNote, string target) => Resolve(fromNote, target) != null;

    public IEnumerable<string> AllTags() =>
        _cache.Values.SelectMany(n => n.Tags).GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).OrderBy(t => t, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> ConflictCopiesOf(string notePath)
    {
        var folder = VaultPath.Parent(notePath);
        var title = VaultPath.Title(notePath);
        return _cache.Keys.Where(p => VaultPath.EqualsPath(VaultPath.Parent(p), folder)
                                      && string.Equals(VaultPath.ConflictOriginalTitle(VaultPath.Title(p)), title, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class TreeRow
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public int Depth { get; init; }
    public bool IsFolder { get; init; }
    public bool IsExpanded { get; init; }
    public bool IsNote { get; init; }
    public bool Pinned { get; init; }
    public bool IsConflict { get; init; }
    public string? Color { get; init; }

    public string Label => IsFolder ? (IsExpanded ? "▾ " : "▸ ") + Name + "/" : Name;
    public Thickness Indent => new(12 + Depth * 16, 0, 10, 0);
    public Visibility DotVisibility => Color != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PinVisibility => Pinned ? Visibility.Visible : Visibility.Collapsed;
    public Brush DotBrush => Color != null ? (Brush)new BrushConverter().ConvertFromString(NoteFile.ColorHex(Color))! : Brushes.Transparent;
    /// <summary>Null = inherit (normal / inverted when selected).</summary>
    public Brush? LabelBrush => IsConflict ? WarnBrush : (!IsNote && !IsFolder ? MutedBrush : null);

    private static readonly Brush WarnBrush = Editor.LivePreview.Frozen("#E3B341");
    private static readonly Brush MutedBrush = Editor.LivePreview.Frozen("#A3ACB6");

    /// <summary>Flattens the vault into rows: pinned notes first, then folders, then notes (case-insensitive).</summary>
    public static List<TreeRow> Build(NoteIndex index, ISet<string> expanded)
    {
        var rows = new List<TreeRow>();
        var files = index.Files;
        var folders = index.Folders;
        var childFolders = folders.GroupBy(VaultPath.Parent, VaultPath.Comparer).ToDictionary(g => g.Key, g => g.ToList(), VaultPath.Comparer);
        var childFiles = files.GroupBy(VaultPath.Parent, VaultPath.Comparer).ToDictionary(g => g.Key, g => g.ToList(), VaultPath.Comparer);

        void Walk(string folder, int depth)
        {
            var notes = childFiles.TryGetValue(folder, out var fs) ? fs : new List<string>();
            var subs = childFolders.TryGetValue(folder, out var ds) ? ds : new List<string>();
            var metas = notes.Select(f => (Path: f, Meta: index.Get(f))).ToList();
            foreach (var (p, m) in metas.Where(x => x.Meta?.Pinned == true).OrderBy(x => VaultPath.FileName(x.Path), StringComparer.OrdinalIgnoreCase))
                rows.Add(FileRow(p, m, depth));
            foreach (var d in subs.OrderBy(VaultPath.FileName, StringComparer.OrdinalIgnoreCase))
            {
                bool open = expanded.Contains(d);
                rows.Add(new TreeRow { Path = d, Name = VaultPath.FileName(d), Depth = depth, IsFolder = true, IsExpanded = open });
                if (open) Walk(d, depth + 1);
            }
            foreach (var (p, m) in metas.Where(x => x.Meta?.Pinned != true).OrderBy(x => VaultPath.FileName(x.Path), StringComparer.OrdinalIgnoreCase))
                rows.Add(FileRow(p, m, depth));
        }

        Walk("", 0);
        return rows;
    }

    private static TreeRow FileRow(string path, NoteMeta? m, int depth) => new()
    {
        Path = path,
        Name = VaultPath.FileName(path),
        Depth = depth,
        IsNote = VaultPath.IsNote(path),
        Pinned = m?.Pinned == true,
        Color = m?.Color,
        IsConflict = VaultPath.IsConflictCopy(path),
    };
}
