using System.Text;

namespace Tailnote.Core;

/// <summary>
/// The local copy of the vault plus its sync state. All file changes made by the app go through
/// here (under <see cref="Gate"/>) so the sync engine never races an editor save.
/// </summary>
public sealed class Vault
{
    public const string TempSuffix = ".tailnote-tmp";
    private static readonly UTF8Encoding Utf8 = new(false);

    public DataDirs Dirs { get; }
    public string Root => Dirs.Vault;
    public SyncState State { get; }
    public object Gate { get; } = new();

    /// <summary>Raised (on any thread) after the app or the sync engine changed files. Paths may be empty = "refresh all".</summary>
    public event Action<IReadOnlyCollection<string>>? Changed;
    /// <summary>Raised after a local change that should be pushed.</summary>
    public event Action? LocalEdit;

    public Vault(DataDirs dirs)
    {
        Dirs = dirs;
        State = SyncState.Load(dirs.StateFile);
        Log.File ??= dirs.LogFile;
    }

    public void SaveState()
    {
        lock (Gate) State.Save(Dirs.StateFile);
    }

    internal void RaiseChanged(IReadOnlyCollection<string> paths) => Changed?.Invoke(paths);

    /// <summary>Files changed outside the app (another editor, Explorer): refresh and push.</summary>
    public void NotifyExternalChange(IReadOnlyCollection<string> paths)
    {
        Changed?.Invoke(paths);
        LocalEdit?.Invoke();
    }
    private void Edited(params string[] paths)
    {
        Changed?.Invoke(paths);
        LocalEdit?.Invoke();
    }

    // ------------------------------------------------------------ low level

    public string Abs(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public string Rel(string abs)
    {
        var rel = Path.GetRelativePath(Root, abs).Replace(Path.DirectorySeparatorChar, '/');
        return VaultPath.Nfc(rel);
    }

    public bool FileExists(string rel) => File.Exists(Abs(rel));
    public bool FolderExists(string rel) => rel.Length == 0 || Directory.Exists(Abs(rel));
    public bool Exists(string rel) => FileExists(rel) || (rel.Length > 0 && Directory.Exists(Abs(rel)));

    /// <summary>All files in the vault (hidden ones included), as vault paths. Skips temp files and names the hub would refuse.</summary>
    public List<string> EnumerateFiles()
    {
        var list = new List<string>();
        if (!Directory.Exists(Root)) return list;
        foreach (var f in Directory.EnumerateFiles(Root, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            if (f.EndsWith(TempSuffix, StringComparison.Ordinal)) continue;
            var rel = Rel(f);
            if (!VaultPath.IsValid(rel)) continue;
            list.Add(rel);
        }
        return list;
    }

    /// <summary>All folders (visible and hidden), as vault paths.</summary>
    public List<string> EnumerateFolders()
    {
        var list = new List<string>();
        if (!Directory.Exists(Root)) return list;
        foreach (var d in Directory.EnumerateDirectories(Root, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            var rel = Rel(d);
            if (VaultPath.IsValid(rel)) list.Add(rel);
        }
        return list;
    }

    public byte[] ReadBytes(string rel) => File.ReadAllBytes(Abs(rel));

    public string ReadText(string rel) => Utf8.GetString(File.ReadAllBytes(Abs(rel))).TrimStart('﻿');

    /// <summary>Writes through a temp file so a crash never leaves half a note.</summary>
    public void WriteBytesRaw(string rel, byte[] data)
    {
        var abs = Abs(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        var tmp = abs + TempSuffix;
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, abs, true);
    }

    public void DeleteRaw(string rel)
    {
        var abs = Abs(rel);
        if (File.Exists(abs)) File.Delete(abs);
        PruneEmptyFolders(Path.GetDirectoryName(abs)!);
    }

    public void PruneEmptyFolders(string absDir)
    {
        var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar);
        var d = Path.GetFullPath(absDir).TrimEnd(Path.DirectorySeparatorChar);
        while (d.Length > root.Length && d.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(d) || Directory.EnumerateFileSystemEntries(d).Any()) return;
                Directory.Delete(d);
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            d = Path.GetDirectoryName(d)!;
        }
    }

    public void MoveFileRaw(string from, string to)
    {
        var a = Abs(from);
        var b = Abs(to);
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        File.Move(a, b);
        PruneEmptyFolders(Path.GetDirectoryName(a)!);
    }

    /// <summary>Hash of the local file (cached by size and mtime), or null if it does not exist.</summary>
    public string? LocalHash(string rel)
    {
        var abs = Abs(rel);
        var fi = new FileInfo(abs);
        if (!fi.Exists) return null;
        var mt = fi.LastWriteTimeUtc.Ticks;
        lock (Gate)
        {
            if (State.HashCache.TryGetValue(rel, out var c) && c.Size == fi.Length && c.Mtime == mt) return c.Hash;
        }
        string h;
        try { h = Hashing.Sha256File(abs); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        lock (Gate) State.HashCache[rel] = new HashCacheEntry { Size = fi.Length, Mtime = mt, Hash = h };
        return h;
    }

    public SyncEntry? Entry(string rel) => State.Entries.TryGetValue(rel, out var e) ? e : null;

    /// <summary>Paths of all visible notes.</summary>
    public List<string> AllNotes() =>
        EnumerateFiles().Where(p => VaultPath.IsNote(p) && !VaultPath.IsHidden(p)).ToList();

    // ------------------------------------------------------------ base copies (SPEC 5)

    public string BasePath(string hash) => Path.Combine(Dirs.BasesDir, hash);

    public void StoreBaseCopy(string hash, byte[] data)
    {
        var p = BasePath(hash);
        if (File.Exists(p)) return;
        try
        {
            File.WriteAllBytes(p + ".tmp", data);
            File.Move(p + ".tmp", p, true);
        }
        catch (IOException) { }
    }

    public byte[]? ReadBaseCopy(string hash)
    {
        var p = BasePath(hash);
        try { return File.Exists(p) ? File.ReadAllBytes(p) : null; }
        catch (IOException) { return null; }
    }

    public void CollectBaseCopies()
    {
        HashSet<string> keep;
        lock (Gate) keep = State.Entries.Values.Where(e => e.Base != null).Select(e => e.Base!).ToHashSet();
        foreach (var f in Directory.EnumerateFiles(Dirs.BasesDir))
        {
            var name = Path.GetFileName(f);
            if (!keep.Contains(name))
                try { File.Delete(f); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------------ notes

    public NoteFile ReadNote(string rel) => NoteFile.Parse(ReadText(rel));

    public void WriteNote(string rel, NoteFile note) => WriteText(rel, note.ToText());

    public void WriteText(string rel, string text)
    {
        lock (Gate) WriteBytesRaw(rel, Utf8.GetBytes(text));
        Edited(rel);
    }

    public void WriteFile(string rel, byte[] data)
    {
        lock (Gate) WriteBytesRaw(rel, data);
        Edited(rel);
    }

    public string UniqueNotePath(string folder, string title)
    {
        var name = VaultPath.SanitizeName(title);
        return VaultPath.Unique(folder, name, ".md", p => Exists(p) || Entry(p)?.Base != null);
    }

    public string CreateNote(string folder, string title, string body = "", string? color = null, IEnumerable<string>? tags = null)
    {
        string path;
        lock (Gate)
        {
            if (folder.Length > 0) Directory.CreateDirectory(Abs(folder));
            path = UniqueNotePath(folder, title);
            var nf = NoteFile.Parse("");
            nf.Color = color;
            if (tags != null) nf.Tags = tags.ToList();
            nf.Created = DateTime.UtcNow;
            nf.Body = body;
            WriteBytesRaw(path, Utf8.GetBytes(nf.ToText()));
        }
        Edited(path);
        return path;
    }

    /// <summary>Creates a section. Clients write ".keep" only for an empty folder (SPEC 2).</summary>
    public string CreateFolder(string parent, string name)
    {
        string path;
        lock (Gate)
        {
            var n = VaultPath.SanitizeName(name);
            path = VaultPath.Unique(parent, n, "", Exists);
            Directory.CreateDirectory(Abs(path));
            WriteBytesRaw(path + "/.keep", Array.Empty<byte>());
        }
        Edited(path);
        return path;
    }

    public string SaveAttachment(byte[] data, string ext)
    {
        string path;
        lock (Gate)
        {
            do path = VaultPath.NewAttachmentPath(DateTime.UtcNow, ext);
            while (Exists(path));
            WriteBytesRaw(path, data);
        }
        Edited(path);
        return path;
    }

    /// <summary>Renames a note (title = file name). Returns the new path.</summary>
    public string RenameNote(string path, string newTitle)
    {
        var folder = VaultPath.Parent(path);
        var name = VaultPath.SanitizeName(newTitle);
        if (string.Equals(VaultPath.Title(path), name, StringComparison.Ordinal)) return path;
        lock (Gate)
        {
            string target;
            if (string.Equals(VaultPath.Title(path), name, StringComparison.OrdinalIgnoreCase))
                target = VaultPath.Combine(folder, name + ".md"); // only the case changes
            else
                target = UniqueNotePath(folder, name);
            MoveFileLocked(path, target);
            return target;
        }
    }

    /// <summary>Moves a file or folder into <paramref name="destFolder"/>. Returns the new path.</summary>
    public string MoveInto(string path, string destFolder)
    {
        if (VaultPath.EqualsPath(VaultPath.Parent(path), destFolder)) return path;
        lock (Gate)
        {
            var isFolder = Directory.Exists(Abs(path));
            if (isFolder && (VaultPath.EqualsPath(path, destFolder) || VaultPath.IsUnder(destFolder, path)))
                throw new InvalidOperationException("A folder cannot be moved into itself.");
            var name = VaultPath.FileName(path);
            string target;
            if (isFolder)
            {
                target = VaultPath.Unique(destFolder, name, "", Exists);
                MoveFolderLocked(path, target);
            }
            else
            {
                var dot = name.LastIndexOf('.');
                var stem = dot > 0 ? name[..dot] : name;
                var ext = dot > 0 ? name[dot..] : "";
                target = VaultPath.Unique(destFolder, stem, ext, p => Exists(p) || Entry(p)?.Base != null);
                MoveFileLocked(path, target);
            }
            return target;
        }
    }

    public string RenameFolder(string path, string newName)
    {
        var name = VaultPath.SanitizeName(newName);
        var parent = VaultPath.Parent(path);
        if (string.Equals(VaultPath.FileName(path), name, StringComparison.Ordinal)) return path;
        lock (Gate)
        {
            string target = string.Equals(VaultPath.FileName(path), name, StringComparison.OrdinalIgnoreCase)
                ? VaultPath.Combine(parent, name)
                : VaultPath.Unique(parent, name, "", Exists);
            MoveFolderLocked(path, target);
            return target;
        }
    }

    private void MoveFileLocked(string from, string to)
    {
        MoveFileRaw(from, to);
        if (State.HashCache.Remove(from, out var hc)) State.HashCache[to] = hc;
        RecordMove(from, to, false);
        SaveState();
        Edited(from, to);
    }

    private void MoveFolderLocked(string from, string to)
    {
        var a = Abs(from);
        var b = Abs(to);
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            var tmp = a + ".tailnote-move";
            Directory.Move(a, tmp);
            Directory.Move(tmp, b);
        }
        else Directory.Move(a, b);
        PruneEmptyFolders(Path.GetDirectoryName(a)!);
        foreach (var k in State.HashCache.Keys.Where(k => VaultPath.IsUnder(k, from)).ToList())
        {
            State.HashCache.Remove(k, out var hc);
            State.HashCache[to + k[from.Length..]] = hc!;
        }
        RecordMove(from, to, true);
        SaveState();
        Edited(from, to);
    }

    /// <summary>Remembers a rename/move so the push sends POST /move instead of delete + create.</summary>
    private void RecordMove(string from, string to, bool isFolder)
    {
        if (!isFolder)
        {
            // Chain A→B, B→C into A→C.
            var prev = State.Moves.LastOrDefault(m => !m.IsFolder && VaultPath.EqualsPath(m.To, from));
            if (prev != null)
            {
                if (string.Equals(prev.From, to, StringComparison.Ordinal)) State.Moves.Remove(prev);
                else prev.To = to;
                return;
            }
            if (Entry(HubPathOf(from))?.Base == null) return; // never synced: it is simply a new file at the new path
            State.Moves.Add(new PendingMove { From = from, To = to });
            return;
        }
        var hubFrom = HubPathOf(from);
        var synced = State.Entries.Any(kv => kv.Value.Base != null && VaultPath.IsUnder(kv.Key, hubFrom));
        var pendingInside = State.Moves.Any(m => VaultPath.IsUnder(m.To, from));
        if (!synced && !pendingInside) return;
        State.Moves.Add(new PendingMove { From = from, To = to, IsFolder = true });
    }

    /// <summary>The path the hub knows for a local path, undoing pending moves newest first.</summary>
    public string HubPathOf(string local)
    {
        var p = local;
        for (int i = State.Moves.Count - 1; i >= 0; i--)
        {
            var m = State.Moves[i];
            if (VaultPath.EqualsPath(p, m.To) || (m.IsFolder && VaultPath.IsUnder(p, m.To)))
                p = m.From + p[m.To.Length..];
        }
        return p;
    }

    public void DeleteNote(string path)
    {
        lock (Gate)
        {
            DeleteRaw(path);
            State.HashCache.Remove(path);
        }
        Edited(path);
    }

    public void DeleteFolder(string path)
    {
        lock (Gate)
        {
            var abs = Abs(path);
            if (Directory.Exists(abs)) Directory.Delete(abs, true);
            PruneEmptyFolders(Path.GetDirectoryName(abs)!);
            foreach (var k in State.HashCache.Keys.Where(k => VaultPath.IsUnder(k, path)).ToList()) State.HashCache.Remove(k);
        }
        Edited(path);
    }

    /// <summary>Text of all visible notes, for search.</summary>
    public IEnumerable<(string Path, string Text)> AllNoteTexts()
    {
        foreach (var p in AllNotes())
        {
            string t;
            try { t = ReadText(p); }
            catch (IOException) { continue; }
            yield return (p, t);
        }
    }
}
