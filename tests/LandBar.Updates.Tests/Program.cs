using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LandBar.Plugins;
using LandBar.Services;

if (args is ["--live"])
{
    using var live = new HttpClient();
    var catalog = await new ReleaseClient(live).CheckAsync(default);
    Console.WriteLine($"GitHub stable v{catalog.Application?.Version}, plugin pack {catalog.Plugins?.Version.ToString() ?? "not published"}");
    return;
}

string samples = Path.Combine(AppContext.BaseDirectory, "Samples");
string temp = Directory.CreateTempSubdirectory("LandBar-updates-").FullName;
string plugins = Path.Combine(temp, "Plugins");
string archive = Path.Combine(temp, "pack.zip");
string source = "app/PluginExamples/";
var version = new Version(0, 9, 0);
const string repo = "https://github.com/LeoAndJellyfish/LandBar/releases/download/";
byte[] content = "fixture only"u8.ToArray();
try
{
    var resources = PluginResources.Bundled(samples, version);
    await ReleaseChecks();
    PackageChecks();
    await InstallChecks(resources);
    if (OperatingSystem.IsWindows()) await ActionChecks(resources);
    Console.WriteLine("Update checks passed.");
}
finally { Directory.Delete(temp, true); }

object Release(string tag, bool draft = false, bool preview = false, string? url = null)
{
    bool standalone = tag.StartsWith("plugins-v");
    string v = standalone ? tag[8..] : tag;
    string[] files = standalone ? [$"LandBar-plugins-{v}.zip"] :
        [$"LandBar-{v}-win-x64.zip", $"LandBar-plugins-{v}.zip"];
    return new
    {
        draft, prerelease = preview, tag_name = tag,
        assets = files.Select(name => new
        {
            name, size = content.Length, digest = "sha256:" + Digest(content).ToLowerInvariant(),
            browser_download_url = url ?? $"{repo}{tag}/{name}"
        })
    };
}

async Task ReleaseChecks()
{
    byte[] Body(params object[] releases) => JsonSerializer.SerializeToUtf8Bytes(releases);
    var feed = Body(Release("v0.9.4"), Release("v1.0.0", draft: true), Release("v2.0.0", preview: true),
        Release("v0.10.0"), Release("v2.3.4-rc"), Release("plugins-v0.11.0"), Release("v0.9.5"));
    var handler = new Response(feed);
    using var http = new HttpClient(handler);
    var client = new ReleaseClient(http);
    var result = await client.CheckAsync(default);
    Check(result.Application!.Version == new Version(0, 10, 0) &&
        result.Plugins?.Version == new Version(0, 11, 0), "Stable numeric versions in independent channels");
    Check(handler.Url == "https://api.github.com/repos/LeoAndJellyfish/LandBar/releases?per_page=100", "Fixed public feed");
    handler.Data = Body(Release("v0.8.2"));
    Check((await client.CheckAsync(default)).Plugins is null, "Legacy releases without a plugin pack");
    handler.Data = Body(Release("v0.9.1"), Release("plugins-v0.10.1", url: "https://example.org/fake.zip"));
    Check(await client.CheckAsync(default) is { Application: not null, Plugins: null, InvalidPack: true },
        "An invalid pack leaves the host update available");
    handler.Data = Body(Release("v0.9.1", url: "https://example.org/fake.zip"), Release("plugins-v0.10.1"));
    Check(await client.CheckAsync(default) is { Application: null, Plugins: not null },
        "An invalid host release leaves the independent pack available");
    handler.Data = Body(Release("v1.2.3", url: "https://example.org/fake.zip"));
    await Reject<InvalidDataException>(() => client.CheckAsync(default), "Cross-repository URLs");
    handler.Data = [];
    handler.Status = HttpStatusCode.Forbidden;
    await Reject<HttpRequestException>(() => client.CheckAsync(default), "Rate-limited response");
    handler.Status = HttpStatusCode.OK;
    handler.Data = content;
    string file = await client.DownloadAsync(result.Application, temp, null, default);
    Check(handler.Url == result.Application.DownloadUrl && File.ReadAllBytes(file).SequenceEqual(content),
        "Verified downloads are stored under the fixed asset name");
    foreach (var invalid in new[] { new byte[content.Length], new byte[content.Length - 1], new byte[content.Length + 1] })
    {
        handler.Data = invalid;
        await Reject<InvalidDataException>(() => client.DownloadAsync(result.Application, temp, null, default), "Corrupted or truncated download");
    }
    Check(File.ReadAllBytes(file).SequenceEqual(content) && !Directory.EnumerateFiles(temp, "*.part").Any(),
        "Rejected update preserves existing download and removes staging files");
    await Reject<OperationCanceledException>(() => client.DownloadAsync(result.Application, temp, null, new CancellationToken(true)),
        "Cancellation");
}

string BuildPack(string upgrade = "screen-layout", string release = "1.2.0", string? replace = null,
    string? rename = null, byte[]? other = null)
{
    using (var file = File.Create(archive))
    using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
    {
        foreach (string path in Directory.EnumerateFiles(samples, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(samples, path).Replace('\\', '/');
            byte[] bytes = File.ReadAllBytes(path);
            if (relative == upgrade + "/plugin.json")
                bytes = Encoding.UTF8.GetBytes(Regex.Replace(
                    Encoding.UTF8.GetString(bytes),
                    "\"version\"\\s*:\\s*\"[^\"]+\"",
                    "\"version\": \"" + release + "\""));
            if (relative == replace && other is not null) bytes = other;
            var entry = zip.CreateEntry(relative == replace && rename is not null ? rename : source + relative);
            using var output = entry.Open();
            output.Write(bytes);
        }
    }
    return Digest(File.ReadAllBytes(archive));
}

PluginResources ReadPack(string digest) => PluginResources.FromArchive(archive, new Version(0, 10, 0), digest);

void PackageChecks()
{
    Check(ReadPack(BuildPack()).Version > version, "Complete resource pack");
    RejectPack(new string('A', 64), "Modified cache");
    RejectPack(BuildPack(replace: "pixel-pet/README.md", rename: "../escape"), "Path traversal");
    RejectPack(BuildPack(replace: "pixel-pet/README.md", rename: source + "pixel-pet/plugin.json"), "Duplicate entry");
    RejectPack(BuildPack(replace: "screen-layout/Layout.cs", other: new byte[256 * 1024 + 1]), "Oversized resource");
    RejectPack(BuildPack(replace: "screen-layout/plugin.ps1", other: "# no BOM"u8.ToArray()), "Missing PowerShell BOM");
    var unsafeJson = File.ReadAllText(Path.Combine(samples, "screen-layout", "plugin.json")).Replace("plugin.ps1", "other.ps1");
    RejectPack(BuildPack(replace: "screen-layout/plugin.json", other: Encoding.UTF8.GetBytes(unsafeJson)), "Unexpected start arguments");
    Check(!File.Exists(Path.Combine(temp, "escape")), "No archive paths extracted");
}

void RejectPack(string hash, string name)
{
    try { ReadPack(hash); }
    catch (InvalidDataException) { Console.WriteLine("PASS Reject " + name); return; }
    throw new Exception(name);
}

async Task InstallChecks(PluginResources bundled)
{
    const string id = "screen-layout";
    bundled.Install(plugins, id);
    bundled.Install(plugins, "pixel-pet");
    bundled.Install(plugins, "gemini-balance");
    await using var manager = new PluginManager(plugins);
    manager.Discover();
    Check(manager.Plugins.All(p => p.State == PluginState.Disabled) &&
        manager.Plugins.Single(p => p.Id == "gemini-balance").Version == "1.0.3",
        "Resource installation keeps plugins disabled");
    // Use a legacy receipt-less v0.8.2 codex-balance copy with Windows line endings and Python cache.
    string legacy = Path.Combine(plugins, "codex-balance");
    Directory.CreateDirectory(legacy);
    foreach (string file in Directory.GetFiles(Path.Combine(samples, "codex-balance")))
        File.WriteAllText(Path.Combine(legacy, Path.GetFileName(file)),
            File.ReadAllText(file).ReplaceLineEndings("\r\n"));
    string cache = Path.Combine(legacy, "__pycache__");
    Directory.CreateDirectory(cache);
    File.WriteAllBytes(Path.Combine(cache, "plugin.cpython-313.pyc"), [1, 2, 3, 4]);
    manager.Discover();
    var codexPack = ReadPack(BuildPack(upgrade: "codex-balance", release: "1.0.1"));
    Check(codexPack.FindUpgrades(manager) is [{ Id: "codex-balance", Modified: false }],
        "Recognize unmodified v0.8.2 Python provider with __pycache__");
    string extraCache = Path.Combine(cache, "extra.cpython-313.pyc");
    File.WriteAllBytes(extraCache, [5, 6, 7, 8]);
    Check(codexPack.FindUpgrades(manager).Single().Modified, "Unexpected file in __pycache__ is protected");
    File.Delete(extraCache);
    await codexPack.UpgradeAsync(manager, "codex-balance");
    Check(manager.Plugins.Single(p => p.Id == "codex-balance") is { Version: "1.0.1", State: PluginState.Disabled },
        "Disabled plugin updated without launching credentials or processes");

    var newer = ReadPack(BuildPack());
    var path = Path.Combine(plugins, id, "Layout.cs");
    byte[] previous = File.ReadAllBytes(path);
    File.AppendAllText(path, "// custom");
    Check(newer.FindUpgrades(manager) is [{ Id: id, Modified: true }], "Local edits protected");
    await Reject<InvalidDataException>(() => newer.UpgradeAsync(manager, id), "Recheck immediately before replacement");
    Check(File.ReadAllText(path).EndsWith("// custom"), "Local edits retained");
    File.WriteAllBytes(path, previous);
    string extra = Path.Combine(plugins, id, "preferences.json");
    File.WriteAllText(extra, "{}");
    Check(newer.FindUpgrades(manager).Single().Modified, "Local additions protected");
    File.Delete(extra);
    if (OperatingSystem.IsWindows())
    {
        Check(await manager.StartAsync(id), "Screen layout handshake");
        await WaitTab();
        var tab = manager.Views.Single(view => view.Id == "layout");
        Check(tab.Title == "屏幕分布" && tab.Root.Children.Last().ActionId == "arrange" &&
              manager.Views.Single(view => view.Id == "shortcut").Slot == "idle.widget",
              "PowerShell sample publishes layout action and compact shortcut");
        Check(!await manager.ViewActionAsync(id, "layout", "undo"), "Undo unavailable before arranging");
    }
    await newer.UpgradeAsync(manager, id);
    Check(manager.Plugins.Single(p => p.Id == id).Version == "1.2.0" && bundled.FindUpgrades(manager).Count == 0 &&
        Directory.EnumerateDirectories(Path.Combine(temp, "PluginBackups")).Count() == 2,
        "Installed version refreshed, backup retained and downgrade avoided");
    if (OperatingSystem.IsWindows())
    {
        await WaitTab();
        var broken = ReadPack(BuildPack(release: "1.3.0", replace: "screen-layout/plugin.ps1",
            other: Encoding.UTF8.GetBytes("\uFEFFexit 1")));
        await Reject<InvalidOperationException>(() => broken.UpgradeAsync(manager, id), "Failed plugin start");
        await WaitTab();
        Check(manager.Plugins.Single(p => p.Id == id) is { Version: "1.2.0", State: PluginState.Running },
            "Rollback restores previous files and running state");
        await manager.StopAsync(id);
    }
    async Task WaitTab()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (manager.Views.Count != 2) await Task.Delay(30, timeout.Token);
    }
}

static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

async Task ActionChecks(PluginResources bundled)
{
    // Exercise the real JSONL, PowerShell and button state machine with no access to desktop APIs.
    const string id = "screen-layout";
    string root = Path.Combine(temp, "actions");
    bundled.Install(root, id);
    await File.WriteAllTextAsync(Path.Combine(root, id, "Windows.cs"), """
        namespace LandBar.ScreenLayout
        {
            public sealed class WindowArranger : System.IDisposable
            {
                public bool CanUndo { get; private set; }
                public string Arrange() { CanUndo = true; return "已排布 3 个窗口"; }
                public string Undo() { CanUndo = false; return "已还原 3 个窗口"; }
                public void Dispose() { }
            }
        }
        """);
    await using var manager = new PluginManager(root);
    manager.Discover();
    Check(await manager.StartAsync(id), "Layout button fixture starts");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    async Task<PluginNode> WaitFor(string? status = null)
    {
        while (true)
        {
            var node = manager.Views.SingleOrDefault(view => view.Id == "layout")?.Root;
            if (node is not null && (status is null || node.Children[0].Children[1].Children[1].Text == status))
                return node.Children.Last();
            await Task.Delay(30, timeout.Token);
        }
    }
    await WaitFor();
    Check(manager.Views.Single(view => view.Id == "shortcut").Root.ActionId == "arrange",
        "Shortcut widget declares direct arrange action when host advertises widgetActions");
    Check(await manager.ViewActionAsync(id, "shortcut", "arrange"), "Dispatch arrange directly from shortcut widget");
    var row = await WaitFor("已排布 3 个窗口");
    Check(row.Children.Select(node => node.ActionId).SequenceEqual(["arrange", "undo"]),
        "Completed layout exposes the undo action");
    Check(await manager.ViewActionAsync(id, "layout", "undo") && (await WaitFor("已还原 3 个窗口")).ActionId == "arrange",
        "Undo round trip restores single-action view");
}

static void Check(bool success, string name)
{
    if (!success) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
static async Task Reject<T>(Func<Task> action, string name) where T : Exception
{
    try { await action(); }
    catch (T) { Console.WriteLine("PASS Reject " + name); return; }
    throw new Exception(name);
}

sealed class Response(byte[] data) : HttpMessageHandler
{
    public byte[] Data = data;
    public HttpStatusCode Status = HttpStatusCode.OK;
    public string? Url;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Url = request.RequestUri!.ToString();
        return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent(Data) });
    }
}
