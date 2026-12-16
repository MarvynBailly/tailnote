using System.Text;
using Tailnote.Core;

namespace Tailnote.Core.Tests;

[Collection("hub")]
public class SyncTests : IDisposable
{
    private readonly HubFixture _hub;
    private readonly List<TestClient> _clients = new();
    private readonly string _p = "T" + Guid.NewGuid().ToString("N")[..8]; // each test works in its own folder

    public SyncTests(HubFixture hub) => _hub = hub;

    private TestClient Client(string device)
    {
        var c = new TestClient(_hub.Url, device);
        _clients.Add(c);
        return c;
    }

    public void Dispose()
    {
        foreach (var c in _clients) c.Dispose();
    }

    private static byte[] U(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public async Task TwoClientsConverge()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var n1 = a.Vault.CreateNote(_p, "First note", "Hello from A\n", color: "blue", tags: new[] { "x" });
        var n2 = a.Vault.CreateNote(_p + "/Sub/Deeper", "Nested", "deep\n");
        a.Vault.CreateFolder(_p, "Empty section");
        await a.SyncAsync();
        Assert.Equal(0, a.Engine.CountPending());

        await b.SyncAsync();
        Assert.Equal(a.Snapshot(_p), b.Snapshot(_p));
        Assert.True(b.Vault.FileExists(_p + "/Empty section/.keep"));

        b.Vault.WriteText(n1, b.Vault.ReadText(n1).Replace("Hello from A", "Edited on B"));
        var n3 = b.Vault.CreateNote(_p, "From B", "b text\n");
        await b.SyncAsync();
        await a.SyncAsync();
        Assert.Contains("Edited on B", a.Vault.ReadText(n1));
        Assert.True(a.Vault.FileExists(n3));
        Assert.True(a.Vault.FileExists(n2));
        Assert.Equal(a.Snapshot(_p), b.Snapshot(_p));
        Assert.Equal(0, a.Engine.CountPending());
        Assert.Equal(0, b.Engine.CountPending());
    }

    [Fact]
    public async Task OfflineEditsQueueAndPushLater()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var note = a.Vault.CreateNote(_p, "Shared", "v1\n");
        await a.SyncAsync();
        await b.SyncAsync();

        a.Offline = true;
        a.Vault.WriteText(note, "v2 written offline\n");
        var created = a.Vault.CreateNote(_p, "Made offline", "new\n");
        await Assert.ThrowsAsync<HubUnreachableException>(() => a.SyncAsync());
        Assert.Equal(2, a.Engine.CountPending());
        Assert.True(a.Engine.Status is SyncStatus.Offline or SyncStatus.Unreachable);
        Assert.Contains("2 changes waiting", a.Engine.StatusText());

        // Still usable offline: more edits pile up.
        a.Vault.WriteText(note, "v3 still offline\n");
        await b.SyncAsync();
        Assert.Equal("v1\n", NoteFile.Parse(b.Vault.ReadText(note)).Body);

        a.Offline = false;
        await a.SyncAsync();
        Assert.Equal(0, a.Engine.CountPending());
        await b.SyncAsync();
        Assert.Equal("v3 still offline\n", b.Vault.ReadText(note));
        Assert.True(b.Vault.FileExists(created));
    }

    [Fact]
    public async Task ConcurrentEditMakesConflictCopy()
    {
        var a = Client("desk-pc");
        var b = Client("laptop");
        var note = a.Vault.CreateNote(_p, "Plan", "base\n");
        await a.SyncAsync();
        await b.SyncAsync();

        a.Vault.WriteText(note, "A's version\n");
        b.Vault.WriteText(note, "B's version\n");
        await a.SyncAsync();
        await b.SyncAsync(); // B's PUT gets 412 -> pulls the path -> conflict copy

        var copy = $"{_p}/Plan (conflict {DateTime.Now:yyyy-MM-dd} laptop).md";
        Assert.Equal("A's version\n", b.Vault.ReadText(note));
        Assert.True(b.Vault.FileExists(copy), "conflict copy missing; files: " + string.Join(", ", b.Snapshot(_p).Keys));
        Assert.Equal("B's version\n", b.Vault.ReadText(copy));

        await a.SyncAsync();
        Assert.Equal("B's version\n", a.Vault.ReadText(copy));
        Assert.Equal(a.Snapshot(_p), b.Snapshot(_p));
        Assert.Equal(2, a.Snapshot(_p).Count);
    }

    [Fact]
    public async Task ConflictFoundWhilePulling()
    {
        var a = Client("desk-pc");
        var b = Client("phone");
        var note = a.Vault.CreateNote(_p, "Groceries", "milk\n");
        await a.SyncAsync();
        await b.SyncAsync();

        a.Vault.WriteText(note, "milk\neggs\n");
        await a.SyncAsync();
        b.Vault.WriteText(note, "milk\nbread\n");
        Assert.True(await b.Engine.PullAsync()); // pull first: local dirty + remote changed
        var copy = $"{_p}/Groceries (conflict {DateTime.Now:yyyy-MM-dd} phone).md";
        Assert.Equal("milk\neggs\n", b.Vault.ReadText(note));
        Assert.Equal("milk\nbread\n", b.Vault.ReadText(copy));
        await b.SyncAsync();
        await a.SyncAsync();
        Assert.True(a.Vault.FileExists(copy));
    }

    [Fact]
    public async Task FolderMoveAndRename()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var one = a.Vault.CreateNote(_p + "/Old", "One", "1\n");
        var two = a.Vault.CreateNote(_p + "/Old/Sub", "Two", "2\n");
        await a.SyncAsync();
        await b.SyncAsync();
        var seqBefore = (await a.Hub.InfoAsync()).Seq;

        var renamedNote = a.Vault.RenameNote(one, "Uno");
        Assert.Equal(_p + "/Old/Uno.md", renamedNote);
        var folder = a.Vault.RenameFolder(_p + "/Old", "New");
        Assert.Equal(_p + "/New", folder);
        var moved = a.Vault.MoveInto(_p + "/New/Sub/Two.md", _p);
        Assert.Equal(_p + "/Two.md", moved);
        Assert.Equal(3, a.Vault.State.Moves.Count);
        await a.SyncAsync();
        Assert.Empty(a.Vault.State.Moves);
        Assert.Equal(0, a.Engine.CountPending());

        // The hub saw moves (delete + put with the same hash), not new uploads.
        var ch = await a.Hub.ChangesAsync(seqBefore);
        var live = ch.Changes.Where(c => !c.Deleted).Select(c => c.Path).ToHashSet();
        Assert.Contains(_p + "/New/Uno.md", live);
        Assert.Contains(_p + "/Two.md", live);
        Assert.Null(await a.Hub.GetFileAsync(one));
        Assert.Null(await a.Hub.GetFileAsync(two));

        await b.SyncAsync();
        Assert.Equal(a.Snapshot(_p), b.Snapshot(_p));
        Assert.True(b.Vault.FileExists(_p + "/New/Uno.md"));
        Assert.False(b.Vault.FolderExists(_p + "/Old"));

        // Folder moved into another folder, with an edit inside it before syncing.
        b.Vault.CreateFolder(_p, "Archive");
        b.Vault.WriteText(_p + "/New/Uno.md", "1 edited\n");
        var dest = b.Vault.MoveInto(_p + "/New", _p + "/Archive");
        Assert.Equal(_p + "/Archive/New", dest);
        await b.SyncAsync();
        await a.SyncAsync();
        Assert.Equal("1 edited\n", a.Vault.ReadText(_p + "/Archive/New/Uno.md"));
        Assert.Equal(a.Snapshot(_p), b.Snapshot(_p));
    }

    [Fact]
    public async Task Delete()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var keep = a.Vault.CreateNote(_p, "Keep", "k\n");
        var gone = a.Vault.CreateNote(_p, "Gone", "g\n");
        a.Vault.CreateNote(_p + "/Folder", "Inside", "i\n");
        await a.SyncAsync();
        await b.SyncAsync();

        a.Vault.DeleteNote(gone);
        a.Vault.DeleteFolder(_p + "/Folder");
        await a.SyncAsync();
        Assert.Null(await a.Hub.GetFileAsync(gone));
        await b.SyncAsync();
        Assert.False(b.Vault.FileExists(gone));
        Assert.False(b.Vault.FolderExists(_p + "/Folder"));
        Assert.True(b.Vault.FileExists(keep));
        Assert.Equal(a.Snapshot(_p), b.Snapshot(_p));
    }

    [Fact]
    public async Task DeletedOnHubButEditedHereKeepsTheEditAsConflictCopy()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var note = a.Vault.CreateNote(_p, "Fragile", "x\n");
        await a.SyncAsync();
        await b.SyncAsync();
        a.Vault.DeleteNote(note);
        await a.SyncAsync();
        b.Vault.WriteText(note, "edited before hearing of the delete\n");
        await b.SyncAsync();
        Assert.False(b.Vault.FileExists(note));
        var copy = $"{_p}/Fragile (conflict {DateTime.Now:yyyy-MM-dd} pc-b).md";
        Assert.Equal("edited before hearing of the delete\n", b.Vault.ReadText(copy));
        Assert.NotNull(await b.Hub.GetFileAsync(copy));
    }

    [Fact]
    public async Task ImageAttachmentUpload()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var att = a.Vault.SaveAttachment(png, "png");
        Assert.Matches(@"^_attachments/\d{4}/\d{2}/[a-z0-9]{12}\.png$", att);
        var note = a.Vault.CreateNote(_p, "With image", $"Look:\n\n![](/{att})\n");
        await a.SyncAsync();

        var got = await a.Hub.GetFileAsync(att);
        Assert.NotNull(got);
        Assert.Equal(png, got.Value.Data);

        await b.SyncAsync();
        Assert.Equal(png, b.Vault.ReadBytes(att));
        Assert.Contains($"![](/{att})", b.Vault.ReadText(note));
        Assert.Equal(att, VaultPath.ResolveRelative(note, "/" + att));
    }

    [Fact]
    public async Task RemoteMoveIsAppliedLocally()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var note = a.Vault.CreateNote(_p, "Wanderer", "w\n");
        await a.SyncAsync();
        await b.SyncAsync();
        a.Vault.MoveInto(note, _p + "/Elsewhere");
        await a.SyncAsync();
        await b.SyncAsync();
        Assert.False(b.Vault.FileExists(note));
        Assert.True(b.Vault.FileExists(_p + "/Elsewhere/Wanderer.md"));
        Assert.Equal(0, b.Engine.CountPending());
    }

    [Fact]
    public async Task SameNewFileOnBothSidesIsNotAConflict()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        a.Vault.WriteText(_p + "/Same.md", "identical\n");
        b.Vault.WriteText(_p + "/Same.md", "identical\n");
        await a.SyncAsync();
        await b.SyncAsync();
        Assert.Single(b.Snapshot(_p));
        Assert.Equal(0, b.Engine.CountPending());
    }

    [Fact]
    public async Task HistoryListsVersionsAndRestoreIsANormalEdit()
    {
        var a = Client("desk-pc");
        var note = a.Vault.CreateNote(_p, "Versions", "v1\n");
        await a.SyncAsync();
        var v1 = a.Vault.ReadBytes(note);
        await Task.Delay(TimeSpan.FromSeconds(21)); // the hub commits 20 s after the last change
        var versions = await a.Hub.HistoryAsync(note);
        Assert.NotEmpty(versions);
        Assert.Contains("desk-pc", versions[0].Device); // one commit names every writer of that window
        var rev = versions[0].Rev;

        a.Vault.WriteText(note, "v2\n");
        await a.SyncAsync();
        var old = await a.Hub.GetFileAsync(note, rev);
        Assert.NotNull(old);
        Assert.Equal(v1, old.Value.Data);

        // Restore = PUT the old bytes as an ordinary edit (If-Match the current base).
        a.Vault.WriteFile(note, old.Value.Data);
        await a.SyncAsync();
        var now = await a.Hub.GetFileAsync(note);
        Assert.Equal(v1, now!.Value.Data);
        Assert.Equal(0, a.Engine.CountPending());
    }

    [Fact]
    public async Task GoogleKeepImportArrivesInTheVault()
    {
        var a = Client("desk-pc");
        var title = "Keep " + _p;
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            var e = zip.CreateEntry("Takeout/Keep/x.json");
            using var w = new StreamWriter(e.Open());
            w.Write("{\"title\": \"" + title + "\", \"color\": \"TEAL\", \"listContent\": [{\"text\": \"milk\", \"isChecked\": true}]}");
        }
        ms.Position = 0;
        var r = await a.Hub.ImportGoogleKeepAsync(ms);
        Assert.Equal(1, r.Imported);
        Assert.Equal("Google Keep", r.Folder);
        await a.SyncAsync();
        var path = "Google Keep/" + title + ".md";
        Assert.True(a.Vault.FileExists(path));
        var nf = NoteFile.Parse(a.Vault.ReadText(path));
        Assert.Equal("teal", nf.Color);
        Assert.Contains("- [x] milk", nf.Body);
    }

    [Fact]
    public async Task UnknownFrontMatterSurvivesAMetadataEditAndSync()
    {
        var a = Client("pc-a");
        var b = Client("pc-b");
        var path = _p + "/Meta.md";
        var original = "---\naliases: [x]\ncolor: red\nweird: {a: 1}\n---\nBody   with  spacing\r\n\n";
        a.Vault.WriteText(path, original);
        await a.SyncAsync();
        await b.SyncAsync();
        var nf = b.Vault.ReadNote(path);
        nf.Color = "blue";
        nf.Tags = new List<string> { "t" };
        b.Vault.WriteNote(path, nf);
        await b.SyncAsync();
        await a.SyncAsync();
        Assert.Equal("---\naliases: [x]\ncolor: blue\nweird: {a: 1}\ntags: [t]\n---\nBody   with  spacing\r\n\n", a.Vault.ReadText(path));
    }
}
