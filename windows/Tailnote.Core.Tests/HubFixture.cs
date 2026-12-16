using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Tailnote.Core;

namespace Tailnote.Core.Tests;

/// <summary>
/// Starts a throwaway hub in WSL (never the real one on 8790) for the sync tests, or uses
/// TAILNOTE_TEST_HUB when it is set (e.g. http://localhost:8795).
/// </summary>
public sealed class HubFixture : IAsyncLifetime
{
    /// <summary>hub/tailnote_hub.py of this checkout, as WSL sees it (C:\x\y -> /mnt/c/x/y).</summary>
    private static readonly string HubScript = FindHubScript();

    private static string FindHubScript()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "hub", "tailnote_hub.py"))) dir = dir.Parent;
        if (dir == null) throw new InvalidOperationException("hub/tailnote_hub.py not found above " + AppContext.BaseDirectory);
        var full = Path.Combine(dir.FullName, "hub", "tailnote_hub.py");
        return "/mnt/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }
    private Process? _proc;
    private string? _dir;
    public string Url { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var env = Environment.GetEnvironmentVariable("TAILNOTE_TEST_HUB");
        if (!string.IsNullOrWhiteSpace(env))
        {
            Url = env.TrimEnd('/');
            await WaitForHubAsync();
            return;
        }
        var port = FreePort();
        _dir = "/tmp/tn-win/test-" + Guid.NewGuid().ToString("N")[..10];
        var script = $"mkdir -p {_dir} && echo $$ > {_dir}/pid && TAILNOTE_HUB_QUIET=1 exec python3 {HubScript} serve " +
                     $"--root {_dir}/notes --state {_dir}/state --bind 0.0.0.0 --port {port}";
        var psi = new ProcessStartInfo("wsl.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-d", "Ubuntu", "--", "bash", "-c", script }) psi.ArgumentList.Add(a);
        _proc = Process.Start(psi)!;
        _proc.OutputDataReceived += (_, _) => { };
        _proc.ErrorDataReceived += (_, _) => { };
        _proc.BeginOutputReadLine();
        _proc.BeginErrorReadLine();
        Url = $"http://127.0.0.1:{port}";
        await WaitForHubAsync();
    }

    private async Task WaitForHubAsync()
    {
        using var c = new HubClient(Url, "probe", null, TimeSpan.FromSeconds(3));
        var until = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            try { await c.InfoAsync(); return; }
            catch (HubUnreachableException) when (DateTime.UtcNow < until) { await Task.Delay(300); }
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public async Task DisposeAsync()
    {
        if (_dir == null) return;
        var kill = Process.Start(new ProcessStartInfo("wsl.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-d", "Ubuntu", "--", "bash", "-c", $"kill $(cat {_dir}/pid) 2>/dev/null; sleep 0.3; rm -rf {_dir}" },
        });
        if (kill != null) await kill.WaitForExitAsync();
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch (InvalidOperationException) { }
    }
}

[CollectionDefinition("hub")]
public sealed class HubCollection : ICollectionFixture<HubFixture> { }

/// <summary>One app instance: its own data folder, vault, state and engine.</summary>
public sealed class TestClient : IDisposable
{
    public DataDirs Dirs { get; }
    public Vault Vault { get; }
    public SyncEngine Engine { get; }
    public HubClient Hub { get; }

    public TestClient(string hubUrl, string device)
    {
        var root = Path.Combine(Path.GetTempPath(), "tailnote-tests", device + "-" + Guid.NewGuid().ToString("N")[..8]);
        Dirs = new DataDirs(root);
        Vault = new Vault(Dirs);
        Engine = new SyncEngine(Vault) { PushDelay = TimeSpan.FromHours(1) };
        Hub = new HubClient(hubUrl, device, null);
        Engine.SetClient(Hub);
    }

    public bool Offline
    {
        get => Hub.SimulateOffline;
        set => Hub.SimulateOffline = value;
    }

    public Task SyncAsync() => Engine.SyncOnceAsync();

    /// <summary>Visible and hidden files under a folder, with their hashes.</summary>
    public SortedDictionary<string, string> Snapshot(string folder)
    {
        var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in Vault.EnumerateFiles().Where(f => VaultPath.IsUnder(f, folder)))
            d[f] = Hashing.Sha256(Vault.ReadBytes(f));
        return d;
    }

    public void Dispose()
    {
        Engine.Dispose();
        Hub.Dispose();
        try { Directory.Delete(Dirs.Root, true); } catch (IOException) { }
    }
}
