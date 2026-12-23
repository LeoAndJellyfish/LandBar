using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace LandBar.Services;

internal sealed record ReleaseAsset(string Tag, Version Version, string Name, int Size, string Sha256)
{
    private const string Repository = "https://github.com/LeoAndJellyfish/LandBar/releases";
    public string NotesUrl => $"{Repository}/tag/{Tag}";
    public string DownloadUrl => $"{Repository}/download/{Tag}/{Name}";
}

internal sealed record ReleaseCatalog(ReleaseAsset? Application, ReleaseAsset? Plugins, bool InvalidPack = false);

/// <summary>Reads public release metadata without credentials. Only the explicit download actions fetch code.</summary>
internal sealed class ReleaseClient(HttpClient http)
{
    private const string Feed = "https://api.github.com/repos/LeoAndJellyfish/LandBar/releases?per_page=100";

    public async Task<ReleaseCatalog> CheckAsync(CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await GetAsync(Feed, timeout.Token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        return Parse(json.RootElement);
    }

    private static ReleaseCatalog Parse(JsonElement releases)
    {
        (Version Version, string Tag, JsonElement Metadata)? app = null, pack = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) continue;
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            bool standalone = tag.StartsWith("plugins-v", StringComparison.Ordinal);
            if (!standalone && !tag.StartsWith('v')) continue;
            string value = tag[(standalone ? "plugins-v".Length : 1)..];
            if (!Version.TryParse(value, out var version) || version.Build < 0 || version.Revision >= 0 ||
                version.Major > 65535 || version.Minor > 65535 || version.Build > 65535 || version.ToString() != value) continue;

            if (!standalone && (app is null || version > app.Value.Version)) app = (version, tag, release);
            if (version >= new Version(0, 9, 0) && (pack is null || version > pack.Value.Version ||
                !standalone && version == pack.Value.Version)) pack = (version, tag, release);
        }
        // A missing or malformed pack must not hide a valid host update (or vice versa).
        var application = app is { } a ? ReadAsset(a.Metadata, a.Tag, a.Version, $"LandBar-v{a.Version}-win-x64.zip", 512 * 1024 * 1024) : null;
        var plugins = pack is { } p ? ReadAsset(p.Metadata, p.Tag, p.Version, $"LandBar-plugins-v{p.Version}.zip", 2 * 1024 * 1024) : null;
        if (application is null && plugins is null) throw new InvalidDataException("Missing stable releases.");
        return new(application, plugins, pack is not null && plugins is null);
    }

    private static ReleaseAsset? ReadAsset(JsonElement release, string tag, Version version, string name, int limit)
    {
        if (!release.TryGetProperty("assets", out var entries) || entries.ValueKind != JsonValueKind.Array) return null;
        var matches = entries.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty("name", out var key) && key.ValueKind == JsonValueKind.String && key.GetString() == name).ToArray();
        if (matches is not [var asset] ||
            !asset.TryGetProperty("digest", out var hash) || hash.ValueKind != JsonValueKind.String || hash.GetString() is not { } digest ||
            !asset.TryGetProperty("size", out var bytes) || bytes.ValueKind != JsonValueKind.Number || !bytes.TryGetInt32(out int size) ||
            size <= 0 || size > limit || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            digest.Length != 71 || !digest[7..].All(char.IsAsciiHexDigit)) return null;
        var result = new ReleaseAsset(tag, version, name, size, digest[7..].ToUpperInvariant());
        return asset.TryGetProperty("browser_download_url", out var url) && url.ValueKind == JsonValueKind.String &&
            url.GetString() == result.DownloadUrl ? result : null;
    }

    private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("LandBar-Update");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        try { return response.EnsureSuccessStatusCode(); }
        catch { response.Dispose(); throw; }
    }

    public async Task<string> DownloadAsync(ReleaseAsset asset, string directory, IProgress<int>? progress,
        CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var response = await GetAsync(asset.DownloadUrl, timeout.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long size && size != asset.Size)
            throw new InvalidDataException("Unexpected download size.");
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, asset.Name);
        string temp = Path.Combine(directory, $"{Guid.NewGuid():N}.part");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buffer = new byte[65536];
                int received = 0, previous = -1, count;
                while ((count = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    received += count;
                    if (received > asset.Size) throw new InvalidDataException("Download exceeds declared size.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                    int percent = (int)(100L * received / asset.Size);
                    if (previous != percent) progress?.Report(previous = percent);
                }
                if (received != asset.Size || Convert.ToHexString(hash.GetHashAndReset()) != asset.Sha256)
                    throw new InvalidDataException("Download checksum mismatch.");
            }
            timeout.Token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            return destination;
        }
        finally { File.Delete(temp); }
    }
}
