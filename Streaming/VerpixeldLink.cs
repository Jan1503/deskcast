using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using PixPlane;

namespace DeskCast.Streaming;

/// <summary>A wall the verpixeld host runs.</summary>
public sealed record VerpixeldWall(string Id, string Name, bool IsDefault)
{
    public string Label => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

/// <summary>What DeskCast takes over from a verpixeld wall: its panels and its picture settings.</summary>
public sealed class VerpixeldSetup
{
    public List<WallPanel> Panels { get; init; } = [];
    public int ColorBits { get; init; } = 14;
    public double TargetMbps { get; init; } = 19;
    public bool SwapRedBlue { get; init; }
    public bool OutputEnabled { get; init; } = true;
    public string OutputMode { get; init; } = "";
    public double? Gamma { get; init; }
    public double? Contrast { get; init; }
    public double? Brightness { get; init; }
    public double? GainR { get; init; }
    public double? GainG { get; init; }
    public double? GainB { get; init; }
    public List<SeamColumn> Seam { get; init; } = [];
}

/// <summary>
///     Talks to a verpixeld host over its web API: lists its walls, reads a wall's panel layout and picture
///     settings, and pauses / resumes its output (Settings → Output enabled) so DeskCast can have the panels.
///     verpixeld usually runs with a self-signed certificate on the local network, so any certificate is accepted
///     for the address the user typed.
/// </summary>
public sealed class VerpixeldLink : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _wallPrefix;

    public VerpixeldLink(string address, string wallId)
    {
        BaseUrl = Normalise(address);
        _wallPrefix = string.IsNullOrWhiteSpace(wallId) ? "" : "/wall/" + Uri.EscapeDataString(wallId);
        _http = new HttpClient(new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
            ConnectTimeout = TimeSpan.FromSeconds(3)
        }) { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(6) };
    }

    public string BaseUrl { get; }

    /// <summary>"nas:5006" becomes "https://nas:5006"; an address with a scheme stays as it is.</summary>
    public static string Normalise(string address)
    {
        var a = address.Trim().TrimEnd('/');
        if (a.Length == 0) throw new ArgumentException("Enter the address of the verpixeld host.");
        if (!a.Contains("://")) a = "https://" + a;
        var u = new Uri(a);
        return u.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>The walls of a host with several; one implicit wall for an older host.</summary>
    public async Task<List<VerpixeldWall>> WallsAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync("/api/walls", ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [new VerpixeldWall("", "Wall", true)];
        var data = await DataAsync(resp, ct).ConfigureAwait(false);
        var list = new List<VerpixeldWall>();
        if (data?["walls"] is JsonArray walls)
            foreach (var w in walls)
            {
                if (w is null) continue;
                list.Add(new VerpixeldWall(Str(w, "id"), Str(w, "name"), w["default"]?.GetValue<bool>() ?? false));
            }

        return list.Count > 0 ? list : [new VerpixeldWall("", "Wall", true)];
    }

    /// <summary>Panels, colour depth, pacing, image correction and seam of this wall.</summary>
    public async Task<VerpixeldSetup> SetupAsync(CancellationToken ct = default)
    {
        var net = await GetDataAsync("/api/settings/network", ct).ConfigureAwait(false)
                  ?? throw new InvalidOperationException("This verpixeld does not answer /api/settings/network.");
        var outputs = await GetDataAsync("/api/settings/outputs", ct).ConfigureAwait(false);
        var image = await GetDataAsync("/api/settings/image-correction", ct).ConfigureAwait(false);
        var bits = Int(net, "colorBits", 14);
        var seamData = await GetDataAsync($"/api/settings/seam?bits={(bits >= 14 ? 14 : 8)}", ct).ConfigureAwait(false);

        var panels = new List<WallPanel>();
        if (net["panels"] is JsonArray arr)
            foreach (var p in arr)
            {
                if (p is null) continue;
                var host = Str(p, "host");
                if (host.Length == 0) continue;
                panels.Add(new WallPanel
                {
                    Host = host,
                    Name = Str(p, "panelId"),
                    Port = Int(p, "port", 7777),
                    X = Int(p, "x", 0),
                    Y = Int(p, "y", 0),
                    Width = Int(p, "width", 0),
                    Height = Int(p, "height", 0),
                    Rgb = p["rgb"]?.GetValue<bool>() ?? false,
                    Enabled = p["enabled"]?.GetValue<bool>() ?? true
                });
            }

        var seam = new List<SeamColumn>();
        var seamOn = seamData?["enabled"]?.GetValue<bool>() ?? false;
        if (seamOn && seamData?["columns"] is JsonArray cols)
            seam = cols.Deserialize<List<SeamColumn>>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];

        var curve = image != null ? Str(image, "curve") : "";
        return new VerpixeldSetup
        {
            Panels = panels,
            ColorBits = bits,
            TargetMbps = Dbl(net, "targetMbps") ?? 19,
            SwapRedBlue = net["swapRedBlue"]?.GetValue<bool>() ?? false,
            OutputEnabled = outputs?["outputEnabled"]?.GetValue<bool>() ?? true,
            OutputMode = outputs != null ? Str(outputs, "activeMode") : "",
            Gamma = image == null ? null : curve == "gamma" ? Dbl(image, "gamma") : 1.0,
            Contrast = image == null ? null : Dbl(image, "contrast"),
            Brightness = image == null ? null : Dbl(image, "brightness"),
            GainR = image == null ? null : Dbl(image, "gainR"),
            GainG = image == null ? null : Dbl(image, "gainG"),
            GainB = image == null ? null : Dbl(image, "gainB"),
            Seam = seam
        };
    }

    /// <summary>Whether verpixeld sends to its panels right now.</summary>
    public async Task<bool> OutputEnabledAsync(CancellationToken ct = default)
    {
        var outputs = await GetDataAsync("/api/settings/outputs", ct).ConfigureAwait(false);
        return outputs?["outputEnabled"]?.GetValue<bool>() ?? true;
    }

    /// <summary>Pause (false) or resume (true) verpixeld's output. The preview in its web page keeps running.</summary>
    public async Task SetOutputEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync(_wallPrefix + "/api/settings/output/enabled", new { enabled }, ct).ConfigureAwait(false);
        var data = await DataAsync(resp, ct, throwOnFail: true).ConfigureAwait(false);
        var now = data?["outputEnabled"]?.GetValue<bool>();
        if (now.HasValue && now.Value != enabled)
            throw new InvalidOperationException("verpixeld did not take the output switch.");
    }

    private async Task<JsonNode?> GetDataAsync(string path, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(_wallPrefix + path, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return await DataAsync(resp, ct).ConfigureAwait(false);
    }

    private static async Task<JsonNode?> DataAsync(HttpResponseMessage resp, CancellationToken ct, bool throwOnFail = false)
    {
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonNode? root;
        try { root = JsonNode.Parse(body); }
        catch (JsonException) { root = null; }

        var ok = resp.IsSuccessStatusCode && (root?["success"]?.GetValue<bool>() ?? true);
        if (!ok && throwOnFail)
            throw new InvalidOperationException(root?["error"]?.ToString() ?? $"verpixeld answered {(int)resp.StatusCode}.");
        return ok ? root?["data"] : null;
    }

    private static string Str(JsonNode n, string key) => n[key]?.ToString() ?? "";

    private static int Int(JsonNode n, string key, int fallback)
    {
        try { return n[key]?.GetValue<int>() ?? fallback; }
        catch (Exception) { return (int)(Dbl(n, key) ?? fallback); }
    }

    private static double? Dbl(JsonNode n, string key)
    {
        try { return n[key]?.GetValue<double>(); }
        catch (Exception) { return null; }
    }

    public void Dispose() => _http.Dispose();
}
