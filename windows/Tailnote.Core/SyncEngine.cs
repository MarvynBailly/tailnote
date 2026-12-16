using System.Net.NetworkInformation;

namespace Tailnote.Core;

public enum SyncStatus { Idle, Synced, Syncing, Offline, Unreachable }

/// <summary>
/// The client algorithm of SPEC 5: pull (changes since seq, apply or detect conflicts) and push
/// (moves, then PUT/DELETE with preconditions; 412 = pull that path, then push again).
/// </summary>
public sealed class SyncEngine : IDisposable
{
    private readonly Vault _vault;
    private readonly SemaphoreSlim _pass = new(1, 1);
    private HubClient? _client;
    private CancellationTokenSource _wake = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loop;
    private Timer? _debounce;

    public SyncEngine(Vault vault)
    {
        _vault = vault;
        _vault.LocalEdit += NotifyLocalChange;
    }

    public SyncStatus Status { get; private set; } = SyncStatus.Idle;
    public int Pending { get; private set; }
    public string? LastError { get; private set; }
    public string HubHost => _client?.HostName ?? "";
    public string Device => _client?.Device ?? "device";
    public HubClient? CurrentClient => _client;

    /// <summary>Called before remote changes are written, so the editor can flush unsaved text.</summary>
    public Func<Task>? BeforeApply { get; set; }
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;
    public TimeSpan PushDelay { get; set; } = TimeSpan.FromSeconds(2);
    public int LongPollSeconds { get; set; } = 25;

    public event Action? StatusChanged;
    /// <summary>A conflict copy was made: (note path, conflict copy path).</summary>
    public event Action<string, string>? ConflictCreated;

    /// <summary>No hub URL set: stop syncing until one is (the app keeps working offline).</summary>
    public void ClearClient()
    {
        var old = _client;
        _client = null;
        if (old != null)
            _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => old.Dispose(), TaskScheduler.Default);
        SetStatus(SyncStatus.Idle);
    }

    public void SetClient(HubClient client)
    {
        var old = _client;
        _client = client;
        lock (_vault.Gate)
        {
            if (_vault.State.HubUrl != null && !string.Equals(_vault.State.HubUrl, client.BaseUrl, StringComparison.OrdinalIgnoreCase))
            {
                // A different hub: what we synced before means nothing there.
                Log.Write($"hub changed from {_vault.State.HubUrl} to {client.BaseUrl}; resetting sync state");
                _vault.State.Seq = 0;
                _vault.State.Entries.Clear();
                _vault.State.Moves.Clear();
            }
            _vault.State.HubUrl = client.BaseUrl;
            _vault.SaveState();
        }
        if (old != null && !ReferenceEquals(old, client))
            _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => old.Dispose(), TaskScheduler.Default);
        Wake();
    }

    private void SetStatus(SyncStatus s, string? error = null)
    {
        Status = s;
        LastError = error;
        StatusChanged?.Invoke();
    }

    // ------------------------------------------------------------ loop

    public void Start()
    {
        if (_loop != null) return;
        _loopCts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_loopCts.Token));
    }

    public async Task StopAsync()
    {
        _loopCts?.Cancel();
        Wake();
        if (_loop != null)
        {
            try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        _loop = null;
    }

    /// <summary>Wakes the loop now (Sync now, settings changed, after debounce).</summary>
    public void Wake()
    {
        var old = Interlocked.Exchange(ref _wake, new CancellationTokenSource());
        try { old.Cancel(); } catch (ObjectDisposedException) { }
        old.Dispose();
    }

    /// <summary>Push 2 s after the last edit (SPEC 5).</summary>
    public void NotifyLocalChange()
    {
        UpdatePending();
        _debounce?.Dispose();
        _debounce = new Timer(_ => Wake(), null, PushDelay, Timeout.InfiniteTimeSpan);
    }

    private async Task LoopAsync(CancellationToken stop)
    {
        var backoff = TimeSpan.FromSeconds(2);
        while (!stop.IsCancellationRequested)
        {
            var wake = _wake.Token;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, wake);
            try
            {
                if (_client == null) { await Task.Delay(Timeout.Infinite, linked.Token).ConfigureAwait(false); continue; }
                await _pass.WaitAsync(linked.Token).ConfigureAwait(false);
                try
                {
                    UpdatePending();
                    if (Pending > 0 || Status is not SyncStatus.Synced) SetStatus(SyncStatus.Syncing);
                    await PushCoreAsync(linked.Token).ConfigureAwait(false);
                    if (await PullCoreAsync(0, linked.Token).ConfigureAwait(false))
                        await PushCoreAsync(linked.Token).ConfigureAwait(false);
                    UpdatePending();
                    SetStatus(SyncStatus.Synced);
                    backoff = TimeSpan.FromSeconds(2);
                    // Long poll: returns when something changes on the hub, or when woken.
                    if (await PullCoreAsync(LongPollSeconds, linked.Token, quietUntilChange: true).ConfigureAwait(false))
                        await PushCoreAsync(linked.Token).ConfigureAwait(false);
                    UpdatePending();
                    SetStatus(SyncStatus.Synced);
                }
                finally { _pass.Release(); }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                // woken: go round again
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                ReportFailure(e);
                try { await Task.Delay(backoff, linked.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
            }
        }
    }

    private void ReportFailure(Exception e)
    {
        UpdatePending();
        switch (e)
        {
            case HubUnreachableException:
                SetStatus(NetworkInterface.GetIsNetworkAvailable() ? SyncStatus.Unreachable : SyncStatus.Offline, e.Message);
                break;
            case HubException he when he.Status == 401:
                SetStatus(SyncStatus.Unreachable, "the hub refused the token");
                break;
            default:
                Log.Write("sync failed: " + e);
                SetStatus(SyncStatus.Unreachable, e.Message);
                break;
        }
    }

    public string StatusText()
    {
        var n = Pending;
        var waiting = n == 1 ? "1 change waiting" : $"{n} changes waiting";
        if (_client == null) return n > 0 ? "No hub set · " + waiting : "No hub set · open Settings";
        return Status switch
        {
            SyncStatus.Synced => n > 0 ? "Syncing…" : "Synced",
            SyncStatus.Syncing => "Syncing…",
            SyncStatus.Offline => "Offline · " + waiting,
            SyncStatus.Unreachable => n > 0 ? "Hub unreachable · " + waiting : "Hub unreachable",
            _ => n > 0 ? waiting : "Not synced yet",
        };
    }

    // ------------------------------------------------------------ one pass (tests, Sync now without the loop)

    public async Task SyncOnceAsync(CancellationToken ct = default)
    {
        await _pass.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await PushCoreAsync(ct).ConfigureAwait(false);
            if (await PullCoreAsync(0, ct).ConfigureAwait(false))
                await PushCoreAsync(ct).ConfigureAwait(false);
            UpdatePending();
            SetStatus(SyncStatus.Synced);
        }
        catch (Exception e) when (e is HubUnreachableException or HubException)
        {
            ReportFailure(e);
            throw;
        }
        finally { _pass.Release(); }
    }

    public async Task<bool> PullAsync(CancellationToken ct = default)
    {
        await _pass.WaitAsync(ct).ConfigureAwait(false);
        try { return await PullCoreAsync(0, ct).ConfigureAwait(false); }
        finally { _pass.Release(); }
    }

    public async Task PushAsync(CancellationToken ct = default)
    {
        await _pass.WaitAsync(ct).ConfigureAwait(false);
        try { await PushCoreAsync(ct).ConfigureAwait(false); }
        finally { _pass.Release(); }
    }

    // ------------------------------------------------------------ pending count

    public int UpdatePending()
    {
        int n;
        try { n = CountPending(); }
        catch (IOException) { n = Pending; }
        if (n != Pending) { Pending = n; StatusChanged?.Invoke(); }
        return n;
    }

    /// <summary>Paths that differ from what was last synced (the "dirty" set), plus pending moves.</summary>
    public int CountPending()
    {
        var files = _vault.EnumerateFiles();
        var covered = new HashSet<string>(VaultPath.Comparer);
        int n;
        lock (_vault.Gate) n = _vault.State.Moves.Count;
        foreach (var f in files)
        {
            var hp = _vault.HubPathOf(f);
            covered.Add(hp);
            if (_vault.LocalHash(f) != _vault.Entry(hp)?.Base) n++;
        }
        lock (_vault.Gate)
            n += _vault.State.Entries.Count(kv => kv.Value.Base != null && !covered.Contains(kv.Key));
        return n;
    }

    // ------------------------------------------------------------ pull

    private sealed class Batch
    {
        public readonly Dictionary<string, string> Stash = new(); // hash -> stashed file
        public readonly HashSet<string> Touched = new(VaultPath.Comparer);
    }

    private string StashDir => Path.Combine(_vault.Dirs.Root, "stash");

    private HubClient Client => _client ?? throw new HubUnreachableException("no hub configured");

    /// <summary>GET /changes and apply them. Returns true when anything was applied.</summary>
    private async Task<bool> PullCoreAsync(int wait, CancellationToken ct, bool quietUntilChange = false)
    {
        long since;
        lock (_vault.Gate) since = _vault.State.Seq;
        var changes = await Client.ChangesAsync(since, wait, ct).ConfigureAwait(false);
        if (changes.Changes.Count == 0)
        {
            lock (_vault.Gate)
            {
                if (_vault.State.Seq != changes.Seq) { _vault.State.Seq = changes.Seq; _vault.SaveState(); }
            }
            return false;
        }
        if (quietUntilChange) SetStatus(SyncStatus.Syncing);
        if (BeforeApply != null) await BeforeApply().ConfigureAwait(false);
        var batch = new Batch();
        try
        {
            foreach (var c in changes.Changes)
            {
                ct.ThrowIfCancellationRequested();
                await ApplyRemoteAsync(VaultPath.Nfc(c.Path), c.Deleted, c.Hash, null, batch, ct).ConfigureAwait(false);
            }
            lock (_vault.Gate)
            {
                _vault.State.Seq = changes.Seq;
                _vault.SaveState();
            }
        }
        finally
        {
            ClearStash(batch);
            if (batch.Touched.Count > 0) _vault.RaiseChanged(batch.Touched.ToList());
        }
        _vault.CollectBaseCopies();
        return true;
    }

    /// <summary>Re-reads one path from the hub and applies it with the conflict rule (after a 412).</summary>
    private async Task PullPathAsync(string path, CancellationToken ct)
    {
        var got = await Client.GetFileAsync(path, null, ct).ConfigureAwait(false);
        var batch = new Batch();
        try
        {
            if (got == null) await ApplyRemoteAsync(path, true, null, null, batch, ct).ConfigureAwait(false);
            else await ApplyRemoteAsync(path, false, got.Value.Hash, got.Value.Data, batch, ct).ConfigureAwait(false);
            _vault.SaveState();
        }
        finally
        {
            ClearStash(batch);
            if (batch.Touched.Count > 0) _vault.RaiseChanged(batch.Touched.ToList());
        }
    }

    private void ClearStash(Batch batch)
    {
        foreach (var f in batch.Stash.Values)
            try { File.Delete(f); } catch (IOException) { }
    }

    private async Task ApplyRemoteAsync(string path, bool deleted, string? hash, byte[]? data, Batch batch, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            lock (_vault.Gate)
            {
                var local = _vault.LocalHash(path);
                var entry = _vault.Entry(path);
                var baseHash = entry?.Base;

                if (!deleted && local == hash)
                {
                    SetBase(path, hash!, data);
                    return;
                }
                if (deleted && local == null)
                {
                    _vault.State.Entries.Remove(path);
                    return;
                }
                bool dirty = local == null ? baseHash != null : local != baseHash;
                if (dirty && !deleted && hash == baseHash) return; // our edit is newer; it will be pushed

                if (!deleted && data == null)
                {
                    data = TakeFromStash(batch, hash!) ?? VerifiedBaseCopy(hash!);
                }
                if (deleted || data != null)
                {
                    if (dirty && local != null)
                    {
                        // Conflict (SPEC 2.5): keep our text beside the note as a new file.
                        var copy = VaultPath.ConflictPath(path, Now(), Device,
                            p => _vault.Exists(p) || _vault.Entry(p)?.Base != null);
                        _vault.MoveFileRaw(path, copy);
                        _vault.State.HashCache.Remove(path, out var hc);
                        if (hc != null) _vault.State.HashCache[copy] = hc;
                        batch.Touched.Add(copy);
                        Log.Write($"conflict on {path}: local text saved as {copy}");
                        ConflictCreated?.Invoke(path, copy);
                    }
                    else if (dirty)
                    {
                        // Deleted or moved away here, changed on the hub: the hub's edit wins, nothing is lost.
                        _vault.State.Moves.RemoveAll(m => !m.IsFolder && VaultPath.EqualsPath(m.From, path));
                    }

                    if (deleted)
                    {
                        if (_vault.FileExists(path))
                        {
                            Stash(batch, path, local!);
                        }
                        _vault.State.Entries.Remove(path);
                        _vault.State.HashCache.Remove(path);
                    }
                    else
                    {
                        _vault.WriteBytesRaw(path, data!);
                        SetBase(path, hash!, data);
                    }
                    batch.Touched.Add(path);
                    return;
                }
            }
            // Need the bytes: download outside the lock, then decide again.
            var got = await Client.GetFileAsync(path, null, ct).ConfigureAwait(false);
            if (got == null) { deleted = true; hash = null; data = null; }
            else { hash = got.Value.Hash; data = got.Value.Data; }
        }
        throw new IOException($"could not apply the hub's change to {path}");
    }

    private void SetBase(string path, string hash, byte[]? data)
    {
        if (!_vault.State.Entries.TryGetValue(path, out var e))
            _vault.State.Entries[path] = e = new SyncEntry();
        e.Base = hash;
        if (VaultPath.IsNote(path))
        {
            data ??= TryRead(path);
            if (data != null && Hashing.Sha256(data) == hash) _vault.StoreBaseCopy(hash, data);
        }
    }

    private byte[]? TryRead(string path)
    {
        try { return _vault.ReadBytes(path); }
        catch (IOException) { return null; }
    }

    private byte[]? VerifiedBaseCopy(string hash)
    {
        var d = _vault.ReadBaseCopy(hash);
        return d != null && Hashing.Sha256(d) == hash ? d : null;
    }

    private void Stash(Batch batch, string path, string hash)
    {
        // Keep the bytes for this batch: a move shows as delete + put with the same hash (SPEC 4 /move).
        Directory.CreateDirectory(StashDir);
        var target = Path.Combine(StashDir, hash);
        try
        {
            if (batch.Stash.ContainsKey(hash) || File.Exists(target))
            {
                _vault.DeleteRaw(path);
                return;
            }
            var abs = _vault.Abs(path);
            File.Move(abs, target);
            _vault.PruneEmptyFolders(Path.GetDirectoryName(abs)!);
            batch.Stash[hash] = target;
        }
        catch (IOException)
        {
            _vault.DeleteRaw(path);
        }
    }

    private static byte[]? TakeFromStash(Batch batch, string hash)
    {
        if (!batch.Stash.TryGetValue(hash, out var f)) return null;
        try
        {
            var d = File.ReadAllBytes(f);
            return Hashing.Sha256(d) == hash ? d : null;
        }
        catch (IOException) { return null; }
    }

    // ------------------------------------------------------------ push

    private async Task PushCoreAsync(CancellationToken ct)
    {
        await PushMovesAsync(ct).ConfigureAwait(false);
        for (int round = 0; round < 4; round++)
        {
            if (!await PushFilesAsync(ct).ConfigureAwait(false)) break;
        }
    }

    private async Task PushMovesAsync(CancellationToken ct)
    {
        while (true)
        {
            PendingMove? m;
            string? ifMatch = null;
            lock (_vault.Gate)
            {
                m = _vault.State.Moves.FirstOrDefault();
                if (m == null) return;
                if (!m.IsFolder)
                {
                    ifMatch = _vault.Entry(m.From)?.Base;
                    if (ifMatch == null) { _vault.State.Moves.RemoveAt(0); _vault.SaveState(); continue; }
                }
            }
            try
            {
                await Client.MoveAsync(m.From, m.To, ifMatch, ct).ConfigureAwait(false);
                lock (_vault.Gate)
                {
                    RekeyEntries(m.From, m.To, m.IsFolder);
                    _vault.State.Moves.Remove(m);
                    _vault.SaveState();
                }
            }
            catch (HubException e) when (e.Status is 400 or 404 or 409 or 412)
            {
                // Fall back to delete + create, which the file push below does with preconditions.
                Log.Write($"move {m.From} -> {m.To} refused ({e.Code}); sending as delete + create");
                lock (_vault.Gate)
                {
                    _vault.State.Moves.Remove(m);
                    _vault.SaveState();
                }
            }
        }
    }

    private void RekeyEntries(string from, string to, bool isFolder)
    {
        var entries = _vault.State.Entries;
        if (!isFolder)
        {
            if (entries.Remove(from, out var e)) entries[to] = e;
            return;
        }
        foreach (var k in entries.Keys.Where(k => VaultPath.IsUnder(k, from)).ToList())
        {
            entries.Remove(k, out var e);
            entries[to + k[from.Length..]] = e!;
        }
    }

    /// <summary>One push round. Returns true when something has to be pushed again (after a conflict).</summary>
    private async Task<bool> PushFilesAsync(CancellationToken ct)
    {
        bool again = false;
        var files = _vault.EnumerateFiles();
        var present = new HashSet<string>(files, VaultPath.Comparer);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            string? baseHash;
            lock (_vault.Gate)
            {
                if (_vault.State.Moves.Count > 0) return true; // a move was made meanwhile; send it first
                baseHash = _vault.Entry(f)?.Base;
            }
            var local = _vault.LocalHash(f);
            if (local == null || local == baseHash) continue;
            byte[] data;
            try { data = _vault.ReadBytes(f); }
            catch (IOException) { continue; }
            try
            {
                var (hash, _) = await Client.PutFileAsync(f, data, baseHash, ct).ConfigureAwait(false);
                lock (_vault.Gate)
                {
                    SetBase(f, hash, data);
                    _vault.SaveState();
                }
            }
            catch (HubException e) when (e.Status == 412)
            {
                await PullPathAsync(f, ct).ConfigureAwait(false);
                again = true;
            }
            catch (HubException e) when (e.Status == 409)
            {
                // Differs only by case from a hub path (or a parent is a file): keep it as a conflict copy.
                lock (_vault.Gate)
                {
                    if (!_vault.FileExists(f)) continue;
                    var copy = VaultPath.ConflictPath(f, Now(), Device, p => _vault.Exists(p) || _vault.Entry(p)?.Base != null);
                    _vault.MoveFileRaw(f, copy);
                    _vault.State.Entries.Remove(f);
                    _vault.RaiseChanged(new[] { f, copy });
                }
                again = true;
            }
            catch (HubException e) when (e.Status is 400 or 413)
            {
                Log.Write($"hub refused {f}: {e.Message}");
            }
        }

        List<KeyValuePair<string, SyncEntry>> gone;
        lock (_vault.Gate)
            gone = _vault.State.Entries.Where(kv => kv.Value.Base != null && !present.Contains(kv.Key)).ToList();
        foreach (var (path, entry) in gone)
        {
            ct.ThrowIfCancellationRequested();
            if (_vault.FileExists(path)) continue; // came back meanwhile
            try
            {
                await Client.DeleteFileAsync(path, entry.Base!, ct).ConfigureAwait(false);
                lock (_vault.Gate) { _vault.State.Entries.Remove(path); _vault.SaveState(); }
            }
            catch (HubException e) when (e.Status == 404)
            {
                lock (_vault.Gate) { _vault.State.Entries.Remove(path); _vault.SaveState(); }
            }
            catch (HubException e) when (e.Status == 412)
            {
                await PullPathAsync(path, ct).ConfigureAwait(false);
            }
        }
        return again;
    }

    public void Dispose()
    {
        _debounce?.Dispose();
        _loopCts?.Cancel();
        _vault.LocalEdit -= NotifyLocalChange;
    }
}
