using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PS5_Duplicate_Finder;

record Item(string Name, string Kind, long Bytes, long Modified);
record Installed(string Id, string Title, string Source, string Origin, bool Image);
record Metadata(string Id, string Name, string Version, bool HasIcon);

interface IConsole : IDisposable
{
    Task<(List<Installed> apps, bool complete)> Apps();
    Task<List<string>> Volumes();
    Task<List<Item>> List(string path);
    Task<Metadata> Meta(string path);
    Task<string> Hash(string path, long size);
    Task<byte[]> Icon(string path, string id);
}

static class JsonFields
{
    public static JsonElement Field(this JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    public static string Text(this JsonElement obj, string name) =>
        obj.Field(name).ValueKind == JsonValueKind.String ? obj.Field(name).GetString()!.Trim() : "";
    public static bool Yes(this JsonElement obj, string name) => obj.Field(name).ValueKind == JsonValueKind.True;
    public static long Number(this JsonElement obj, string name, long fallback = 0) =>
        obj.Field(name).ValueKind == JsonValueKind.Number && obj.Field(name).TryGetInt64(out var v) ? v : fallback;
}

sealed class PS5Upload : IConsole
{
    readonly HttpClient client;
    readonly string address;
    readonly CancellationToken token;
    public static bool ValidIp(string value)
    {
        if (!IPAddress.TryParse(value, out var ip) || ip.ToString() != value) return false;
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168));
    }
    internal static string SingleHost(JsonElement result)
    {
        var consoles = result.Field("consoles");
        if (consoles.ValueKind != JsonValueKind.Array || consoles.GetArrayLength() != 1) return "";
        var host = consoles[0].Text("host");
        return ValidIp(host) ? host : "";
    }
    internal static async Task<string> FindConsole(int port, CancellationToken cancel)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            MaxResponseContentBufferSize = 1024 * 1024,
            Timeout = Timeout.InfiniteTimeSpan
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(4000);
        try
        {
            using var response = await http.GetAsync($"http://127.0.0.1:{port}/api/consoles", deadline.Token);
            if (response.IsSuccessStatusCode)
                return SingleHost(await response.Content.ReadFromJsonAsync<JsonElement>(deadline.Token));
        }
        catch (Exception e) when (!cancel.IsCancellationRequested &&
                 e is HttpRequestException or JsonException or OperationCanceledException or NotSupportedException)
        { }
        cancel.ThrowIfCancellationRequested();
        return "";
    }
    public PS5Upload(string ip, int port, CancellationToken cancel)
    {
        if (!ValidIp(ip) || port < 1 || port > 65535) throw new ArgumentException("Check the PS5's local IPv4 address and the PS5Upload port.");
        token = cancel;
        address = ip;
        client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/api/ps5/"),
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
    }
    public void Dispose() => client.Dispose();
    async Task<JsonElement> Read(string endpoint, string query = "", string? hashedFile = null)
    {
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(hashedFile == null ? 20 : 300));
        try
        {
            // Hash is a read-only query. The API requires its arguments in a JSON body.
            using var response = hashedFile == null ?
                await client.GetAsync(endpoint + "?addr=" + address + query, limit.Token) :
                await client.PostAsJsonAsync("fs/hash", new { addr = address, path = hashedFile, algo = "blake3" }, limit.Token);
            if (!response.IsSuccessStatusCode) throw new InvalidDataException($"PS5Upload · HTTP {(int)response.StatusCode} ({endpoint})");
            var obj = await response.Content.ReadFromJsonAsync<JsonElement>(limit.Token);
            if (obj.ValueKind != JsonValueKind.Object || obj.Text("error").Length > 0)
                throw new InvalidDataException("Unexpected response from PS5Upload.");
            return obj;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("PS5Upload timed out. Check your console connection.");
        }
    }
    public async Task<(List<Installed>, bool)> Apps()
    {
        var obj = await Read("apps/installed");
        var entries = obj.Field("titles");
        if (entries.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Application list unavailable.");
        return (entries.EnumerateArray().Where(e => e.Text("origin") != "system" && e.Text("title_id") != "")
            .Select(e => new Installed(e.Text("title_id").ToUpperInvariant(), e.Text("title_name"),
                e.Text("source").TrimEnd('/'), e.Text("origin"), e.Yes("image_backed"))).ToList(),
            obj.Field("incomplete").ValueKind == JsonValueKind.False && obj.Field("registered_unavailable").ValueKind == JsonValueKind.False);
    }
    public long? Available { get; private set; }
    public async Task<List<string>> Volumes()
    {
        var obj = await Read("volumes");
        List<string> volumes = ["/data"];
        foreach (var v in obj.GetProperty("volumes").EnumerateArray())
        {
            var path = v.Text("path").TrimEnd('/');
            if (path == "/data" && v.Number("free_bytes", -1) >= 0) Available = v.Number("free_bytes");
            if (!v.Yes("is_placeholder") && v.Text("source_image") == "" && Regex.IsMatch(path, @"^/mnt/(usb|ext)\d{1,2}$"))
                volumes.Add(path);
        }
        return volumes.Distinct().ToList();
    }
    static string Query(string path) => "&path=" + Uri.EscapeDataString(path);
    public async Task<List<Item>> List(string path)
    {
        var entries = new List<Item>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total = -1;
        for (int page = 0; page < 1024; page++)
        {
            var obj = await Read("list-dir", Query(path) + "&limit=256&offset=" + entries.Count);
            var pageItems = obj.GetProperty("entries");
            var count = pageItems.GetArrayLength();
            var reported = obj.Number("total_scanned", -1);
            if (obj.Text("path").TrimEnd('/') != path || count != obj.Number("returned", -1) ||
               (total >= 0 && reported != total) || reported < entries.Count + count)
                throw new InvalidDataException("The file list is incomplete or changed during the scan.");
            total = reported;
            foreach (var e in pageItems.EnumerateArray())
            {
                string n = e.GetProperty("name").GetString() ?? "";
                if (n is "" or "." or ".." || n.IndexOfAny(['/', '\\', '\0']) >= 0 || !seen.Add(n))
                    throw new InvalidDataException("Invalid or duplicate directory entry.");
                entries.Add(new Item(n, e.Text("kind"), e.Number("size", -1), e.Number("mtime")));
            }
            if (entries.Count == total && !obj.Yes("truncated")) return entries;
            if (count == 0 || entries.Count >= total) break;
        }
        throw new InvalidDataException("PS5Upload returned an incomplete file list.");
    }
    public async Task<Metadata> Meta(string path)
    {
        var obj = await Read("game-meta", Query(path));
        return new Metadata(obj.Text("title_id").ToUpperInvariant(), obj.Text("title"), obj.Text("content_version"), obj.Yes("has_icon"));
    }
    public async Task<string> Hash(string path, long size)
    {
        var obj = await Read("fs/hash", "", path);
        string hash = obj.Text("hash");
        if (obj.Number("size", -1) != size || !Regex.IsMatch(hash, "^[0-9a-fA-F]{64}$"))
            throw new InvalidDataException("Invalid checksum or file size.");
        return hash.ToLowerInvariant();
    }
    public async Task<byte[]> Icon(string path, string id)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(4500);
        string uri = (path == "" ? "app-icon?addr=" + address + "&title_id=" + Uri.EscapeDataString(id) :
            "game-icon?addr=" + address + Query(path)) + "&size=128";
        return await client.GetByteArrayAsync(uri, deadline.Token);
    }
}
