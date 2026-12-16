using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tailnote.Core;

public class HubException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public string? CurrentHash { get; }
    public HubException(int status, string code, string message, string? currentHash = null)
        : base($"{status} {code}: {message}")
    {
        Status = status; Code = code; CurrentHash = currentHash;
    }
}

/// <summary>The hub could not be reached (no network, refused, timeout).</summary>
public class HubUnreachableException : Exception
{
    public HubUnreachableException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record HubInfo(string Name, int Protocol, string Version, long Seq, bool Auth);

public sealed record HubChange(long Seq, string Path, bool Deleted, string? Hash, long Size, double Mtime);

public sealed record HubChanges(long Seq, List<HubChange> Changes);

public sealed record HubVersion(string Rev, string Time, string Device, bool Deleted);

public sealed record KeepImportResult(int Imported, int Skipped, string Folder);

/// <summary>HTTP client for the hub API (SPEC 4).</summary>
public sealed class HubClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    public string BaseUrl { get; }
    public string Device { get; }

    public HubClient(string hubUrl, string device, string? token, TimeSpan? timeout = null)
    {
        var url = (hubUrl ?? "").Trim().TrimEnd('/');
        if (!url.Contains("://")) url = "http://" + url;
        if (!url.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase)) url += "/api/v1";
        BaseUrl = url;
        Device = device;
        _http = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = false,
        })
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(90),
        };
        _http.DefaultRequestHeaders.Add("X-Device", device);
        if (!string.IsNullOrWhiteSpace(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    /// <summary>Host name of the hub, for the status line ("my-pc").</summary>
    public string HostName => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) ? u.Host : BaseUrl;

    private static string Q(string path) => Uri.EscapeDataString(VaultPath.Nfc(path));

    /// <summary>Test hook: behave as if the network were down.</summary>
    internal bool SimulateOffline { get; set; }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct,
        HttpCompletionOption opt = HttpCompletionOption.ResponseContentRead)
    {
        if (SimulateOffline) throw new HubUnreachableException("offline (simulated)");
        try
        {
            return await _http.SendAsync(req, opt, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new HubUnreachableException(e.Message, e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new HubUnreachableException("timed out", e);
        }
    }

    private static async Task ThrowIfErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        string code = "http_" + (int)resp.StatusCode, msg = resp.ReasonPhrase ?? "";
        string? current = null;
        try
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) code = e.GetString()!;
            if (root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) msg = m.GetString()!;
            if (root.TryGetProperty("current_hash", out var h) && h.ValueKind == JsonValueKind.String) current = h.GetString();
        }
        catch (Exception) { /* not JSON */ }
        throw new HubException((int)resp.StatusCode, code, msg, current);
    }

    private async Task<T> ReadJsonAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        await ThrowIfErrorAsync(resp, ct).ConfigureAwait(false);
        var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return (await JsonSerializer.DeserializeAsync<T>(stream, Json, ct).ConfigureAwait(false))!;
    }

    public async Task<HubInfo> InfoAsync(CancellationToken ct = default)
    {
        using var resp = await SendAsync(new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/info"), ct).ConfigureAwait(false);
        return await ReadJsonAsync<HubInfo>(resp, ct).ConfigureAwait(false);
    }

    public async Task<HubChanges> ChangesAsync(long since, int waitSeconds = 0, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}/changes?since={since}&wait={waitSeconds}";
        using var resp = await SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
        var r = await ReadJsonAsync<HubChanges>(resp, ct).ConfigureAwait(false);
        foreach (var c in r.Changes.ToList())
            if (!VaultPath.IsValid(c.Path)) r.Changes.Remove(c);
        return r;
    }

    /// <summary>The file's bytes and hash, or null when it does not exist.</summary>
    public async Task<(byte[] Data, string Hash)?> GetFileAsync(string path, string? rev = null, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}/file?path={Q(path)}";
        if (rev != null) url += "&rev=" + Uri.EscapeDataString(rev);
        using var resp = await SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        await ThrowIfErrorAsync(resp, ct).ConfigureAwait(false);
        var data = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var hash = resp.Headers.ETag?.Tag.Trim('"') ?? Hashing.Sha256(data);
        return (data, hash);
    }

    /// <summary>PUT with If-Match (baseHash) or If-None-Match: * (baseHash null). Returns the new hash and seq.</summary>
    public async Task<(string Hash, long Seq)> PutFileAsync(string path, byte[] data, string? baseHash, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, $"{BaseUrl}/file?path={Q(path)}")
        {
            Content = new ByteArrayContent(data),
        };
        if (baseHash == null) req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        else req.Headers.TryAddWithoutValidation("If-Match", $"\"{baseHash}\"");
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        var r = await ReadJsonAsync<PutReply>(resp, ct).ConfigureAwait(false);
        return (r.Hash, r.Seq);
    }

    public async Task<long> DeleteFileAsync(string path, string baseHash, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Delete, $"{BaseUrl}/file?path={Q(path)}");
        req.Headers.TryAddWithoutValidation("If-Match", $"\"{baseHash}\"");
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<SeqReply>(resp, ct).ConfigureAwait(false)).Seq;
    }

    public async Task<long> MoveAsync(string from, string to, string? ifMatch, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new MoveRequest(VaultPath.Nfc(from), VaultPath.Nfc(to), ifMatch), Json);
        var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/move")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        return (await ReadJsonAsync<SeqReply>(resp, ct).ConfigureAwait(false)).Seq;
    }

    public async Task<List<HubVersion>> HistoryAsync(string path, int limit = 50, CancellationToken ct = default)
    {
        using var resp = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/history?path={Q(path)}&limit={limit}"), ct).ConfigureAwait(false);
        return (await ReadJsonAsync<HistoryReply>(resp, ct).ConfigureAwait(false)).Versions;
    }

    public async Task<KeepImportResult> ImportGoogleKeepAsync(Stream zip, CancellationToken ct = default)
    {
        var content = new StreamContent(zip);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/import/google-keep") { Content = content };
        using var resp = await SendAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonAsync<KeepImportResult>(resp, ct).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();

    private sealed record PutReply(string Hash, long Seq);
    private sealed record SeqReply(long Seq);
    private sealed record HistoryReply(List<HubVersion> Versions);
    private sealed record MoveRequest(string From, string To, string? IfMatch);
}
