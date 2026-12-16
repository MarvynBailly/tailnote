using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Tailnote.Core;
using Xunit;

namespace Tailnote.Core.Tests;

public class UpdaterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tn-updater-" + Guid.NewGuid().ToString("N"));

    public UpdaterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Release(string tag, string asset, long size = 10, bool prerelease = false) => $$"""
        {"tag_name": "{{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
         "assets": [
           {"name": "tailnote-{{tag.TrimStart('v')}}.apk", "browser_download_url": "http://x/a.apk", "size": 5},
           {"name": "{{asset}}", "browser_download_url": "http://x/{{asset}}", "size": {{size}}}
         ]}
        """;

    [Theory]
    [InlineData("v0.1.2", "0.1.2")]
    [InlineData("0.10.0", "0.10.0")]
    [InlineData("v1.2.3.4", "1.2.3")]
    public void ParseTag_reads_release_tags(string tag, string want) =>
        Assert.Equal(Version.Parse(want), Updater.ParseTag(tag));

    [Theory]
    [InlineData("v1.2")]
    [InlineData("latest")]
    [InlineData("v1.2.3-beta")]
    [InlineData("")]
    public void ParseTag_rejects_other_tags(string tag) => Assert.Null(Updater.ParseTag(tag));

    [Fact]
    public void ParseRelease_finds_the_windows_zip()
    {
        var info = Updater.ParseRelease(Release("v0.2.0", "tailnote-windows-0.2.0.zip", 1234));
        Assert.NotNull(info);
        Assert.Equal(new Version(0, 2, 0), info!.Version);
        Assert.Equal("http://x/tailnote-windows-0.2.0.zip", info.ZipUrl);
        Assert.Equal(1234, info.ZipSize);
    }

    [Fact]
    public void ParseRelease_ignores_prereleases_and_releases_without_the_zip()
    {
        Assert.Null(Updater.ParseRelease(Release("v0.2.0", "tailnote-windows-0.2.0.zip", prerelease: true)));
        Assert.Null(Updater.ParseRelease(Release("v0.2.0", "tailnote-windows-0.1.9.zip")));
    }

    [Fact]
    public void Dev_builds_do_not_update() => Assert.True(new Updater(new Version(0, 0, 0)).IsDevBuild);

    [Fact]
    public void Install_replaces_files_keeps_the_old_ones_aside_and_adds_new_ones()
    {
        var install = Path.Combine(_dir, "install");
        var from = Path.Combine(_dir, "new");
        Directory.CreateDirectory(Path.Combine(install, "Fonts"));
        Directory.CreateDirectory(Path.Combine(from, "Fonts"));
        File.WriteAllText(Path.Combine(install, "Tailnote.App.exe"), "old exe");
        File.WriteAllText(Path.Combine(install, "Fonts", "LICENSE.txt"), "old license");
        File.WriteAllText(Path.Combine(install, "mine.txt"), "not part of the app");
        File.WriteAllText(Path.Combine(from, "Tailnote.App.exe"), "new exe");
        File.WriteAllText(Path.Combine(from, "Fonts", "LICENSE.txt"), "new license");
        File.WriteAllText(Path.Combine(from, "extra.dll"), "added");

        // The running exe is open (it can be renamed, not overwritten): hold it open like Windows does.
        using (new FileStream(Path.Combine(install, "Tailnote.App.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            Updater.Install(from, install);

        Assert.Equal("new exe", File.ReadAllText(Path.Combine(install, "Tailnote.App.exe")));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "Tailnote.App.exe.old")));
        Assert.Equal("new license", File.ReadAllText(Path.Combine(install, "Fonts", "LICENSE.txt")));
        Assert.Equal("added", File.ReadAllText(Path.Combine(install, "extra.dll")));
        Assert.Equal("not part of the app", File.ReadAllText(Path.Combine(install, "mine.txt")));

        Updater.CleanUpOldFiles(install);
        Assert.Empty(Directory.GetFiles(install, "*.old", SearchOption.AllDirectories));
        Assert.True(File.Exists(Path.Combine(install, "mine.txt")));
    }

    [Fact]
    public void Install_puts_everything_back_when_a_file_cannot_be_replaced()
    {
        var install = Path.Combine(_dir, "install");
        var from = Path.Combine(_dir, "new");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(from);
        File.WriteAllText(Path.Combine(install, "a.exe"), "old a");
        File.WriteAllText(Path.Combine(install, "b.dll"), "old b");
        File.WriteAllText(Path.Combine(from, "a.exe"), "new a");
        File.WriteAllText(Path.Combine(from, "b.dll"), "new b");

        // b.dll is open without delete sharing, so it can't be renamed.
        using (new FileStream(Path.Combine(install, "b.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => Updater.Install(from, install));

        Assert.Equal("old a", File.ReadAllText(Path.Combine(install, "a.exe")));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(install, "b.dll")));
        Assert.Empty(Directory.GetFiles(install, "*.old"));
    }

    [Fact]
    public async Task Check_and_download_from_a_feed()
    {
        var zip = MakeZip(("Tailnote/Tailnote.App.exe", "v0.3.0 exe"), ("Tailnote/Fonts/OFL-LICENSE.txt", "license"));
        using var server = new FakeFeed(zip, "v0.3.0", "tailnote-windows-0.3.0.zip");

        using var current = new Updater(new Version(0, 3, 0), server.Feed);
        Assert.Null(await current.CheckAsync());

        using var old = new Updater(new Version(0, 2, 9), server.Feed);
        var info = await old.CheckAsync();
        Assert.Equal(new Version(0, 3, 0), info!.Version);

        var work = Path.Combine(_dir, "update");
        var exeDir = await old.DownloadAsync(info, work, "Tailnote.App.exe");
        Assert.Equal("v0.3.0 exe", File.ReadAllText(Path.Combine(exeDir, "Tailnote.App.exe")));
        Assert.True(File.Exists(Path.Combine(exeDir, "Fonts", "OFL-LICENSE.txt")));
        Assert.Empty(Directory.GetFiles(work, "*.zip*"));

        // A second call reuses the finished download.
        int requests = server.ZipRequests;
        Assert.Equal(exeDir, await old.DownloadAsync(info, work, "Tailnote.App.exe"));
        Assert.Equal(requests, server.ZipRequests);
    }

    [Fact]
    public async Task Download_rejects_a_truncated_zip()
    {
        var zip = MakeZip(("Tailnote/Tailnote.App.exe", "exe"));
        using var server = new FakeFeed(zip, "v0.3.0", "tailnote-windows-0.3.0.zip", claimedSize: zip.Length + 100);
        using var old = new Updater(new Version(0, 2, 0), server.Feed);
        var info = await old.CheckAsync();
        var work = Path.Combine(_dir, "update");
        await Assert.ThrowsAsync<IOException>(() => old.DownloadAsync(info!, work, "Tailnote.App.exe"));
        Assert.Empty(Directory.GetFiles(work, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void CleanUpDownloads_keeps_only_newer_versions()
    {
        var work = Path.Combine(_dir, "update");
        foreach (var v in new[] { "0.1.0", "0.2.0", "0.3.0", "junk" }) Directory.CreateDirectory(Path.Combine(work, v));
        Updater.CleanUpDownloads(work, new Version(0, 2, 0));
        Assert.Equal(new[] { "0.3.0" }, Directory.GetDirectories(work).Select(Path.GetFileName).ToArray());
    }

    private static byte[] MakeZip(params (string Name, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }
        return ms.ToArray();
    }

    /// <summary>Serves a GitHub-style "latest release" and its zip on localhost.</summary>
    private sealed class FakeFeed : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _prefix;
        public int ZipRequests;

        public FakeFeed(byte[] zip, string tag, string assetName, long? claimedSize = null)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            _prefix = $"http://localhost:{port}/";
            _listener.Prefixes.Add(_prefix);
            _listener.Start();
            var json = $$"""
                {"tag_name": "{{tag}}", "draft": false, "prerelease": false,
                 "assets": [{"name": "{{assetName}}", "browser_download_url": "{{_prefix}}{{assetName}}", "size": {{claimedSize ?? zip.Length}}}]}
                """;
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await _listener.GetContextAsync(); }
                    catch (Exception) { return; }
                    var path = ctx.Request.Url!.AbsolutePath;
                    var body = path == "/latest" ? Encoding.UTF8.GetBytes(json) : zip;
                    if (path != "/latest") Interlocked.Increment(ref ZipRequests);
                    ctx.Response.ContentLength64 = body.Length;
                    await ctx.Response.OutputStream.WriteAsync(body);
                    ctx.Response.Close();
                }
            });
        }

        public string Feed => _prefix + "latest";

        public void Dispose() => _listener.Close();
    }
}
