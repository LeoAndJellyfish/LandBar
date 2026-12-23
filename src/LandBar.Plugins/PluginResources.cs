using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace LandBar.Plugins;

public sealed record PluginUpgrade(string Id, string Name, Version Target, bool Modified);

/// <summary>Only the shipped providers and files can enter the install/update flow.</summary>
public sealed class PluginResources
{
    private sealed record Example(Version Version, Dictionary<string, byte[]> Files);
    private readonly Dictionary<string, Example> _examples = new(StringComparer.Ordinal);
    private const string Receipt = ".landbar-sha256";
    private const string Prefix = "app/PluginExamples/";
    private static readonly Dictionary<string, string[]> Files = new(StringComparer.Ordinal)
    {
        ["focus-timer"] = ["plugin.json", "plugin.ps1", "README.md"],
        ["pixel-pet"] = ["plugin.json", "plugin.ps1", "README.md"],
        ["codex-balance"] = ["plugin.json", "plugin.py", "README.md"],
        ["gemini-balance"] = ["plugin.json", "plugin.py", "README.md"],
        ["screen-layout"] = ["plugin.json", "plugin.ps1", "Layout.cs", "Windows.cs", "README.md"]
    };
    // Installations predating receipts, covering official v0.4.0–v0.8.2 releases (both CRLF and LF).
    private static readonly Dictionary<string, string[]> Legacy = new(StringComparer.Ordinal)
    {
        ["focus-timer"] = ["67F076F5927E666992367D7066BB038FCB934A8995237C1FBD45935D419CC2AF"],
        ["pixel-pet"] = [
            "A1B24ED749CC475740FCA8DBFAD46C3FCB709B54A2BF47EE97C541DAD276A8EB",
            "F34CDAD409B9D71FE32BE024B81DEFCEBE55433B59277E30BA2814C42ACB942D",
            "F3BD86B474E6B5FBE6CAF9960E03A6B99B4555749819AB04BB825641399005FA"
        ],
        ["codex-balance"] = [
            "03A65C22625A2DBDEDC028597AFBBAAEC3EC1FDB10032EBBF2E22EB423CBC697",
            "645432B1469E2123F51EA56902F453CE0B4367DC60B8357CA4D739848A7D108C"
        ],
        ["gemini-balance"] = [
            "982E49A2DFFE6B9BE1A2089E9F17B212D6F4DCCB637573C773E085E0CFF58E36", // v0.8.2
            "3D0F21F446AB42405E2E7B365BAAF300A01F1AFAD0853A290BDACD6C87542739", // v0.8.1
            "BB047397BB7878DC6D3118B34A52DD537E7D8EE957EB701303A7781ADB674811", // v0.8.0
            "6418F74C3B89C23AC2451368F95FE64FCC544B12F7FCFA9CB4D875C7525827B2", // v0.8.0 patched by v0.8.1
            "35CAB9F0B1CB936C9ABD805FD3D5FA861E92799E75B145EEB92DC7FA5CE48774", // v0.8.0 patched by v0.8.2
            "84C35AEA03A1296DBF83646790E8903DFB4D216208C07665241337F2F1167D52"  // v0.8.1 patched by v0.8.2
        ]
    };
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public Version Version { get; }

    private PluginResources(Version version, Func<string, string, byte[]> read)
    {
        Version = version;
        foreach (var (id, names) in Files)
        {
            var data = names.ToDictionary(name => name, name => read(id, name), StringComparer.Ordinal);
            foreach (var file in data.Values) _ = Utf8.GetCharCount(file);
            var manifest = PluginProtocol.ParseManifest(id, Utf8.GetString(data["plugin.json"]).TrimStart('\uFEFF'));
            bool python = data.ContainsKey("plugin.py");
            string[] arguments = python ? ["-3", "-u", "plugin.py"] :
                ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "plugin.ps1"];
            if (manifest.Id != id || manifest.Command != (python ? "py.exe" : "powershell.exe") ||
                !manifest.Arguments.SequenceEqual(arguments) || !Version.TryParse(manifest.Version, out var target) ||
                target.Build < 0 || target.Revision >= 0 || target.Major > 65535 || target.Minor > 65535 ||
                target.Build > 65535 || manifest.Version != target.ToString() ||
                (!python && !data["plugin.ps1"].AsSpan().StartsWith(Encoding.UTF8.Preamble)))
                throw new InvalidDataException("Unexpected plugin manifest or encoding.");
            _examples.Add(id, new(target, data));
        }
    }

    public static PluginResources Bundled(string directory, Version version) =>
        new(version, (id, name) => ReadLocal(Path.Combine(directory, id), name));

    public static PluginResources FromArchive(string path, Version version, string sha256)
    {
        PluginProtocol.RejectLinks(path);
        using var file = File.OpenRead(path);
        if (file.Length > 2 * 1024 * 1024 || Convert.ToHexString(SHA256.HashData(file)) != sha256)
            throw new InvalidDataException("Invalid plugin pack digest.");
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count != Files.Values.Sum(names => names.Length))
            throw new InvalidDataException("Unexpected plugin pack contents.");
        // Look up each fixed name. No path from a ZIP entry is ever used as a filesystem path.
        return new(version, (id, name) =>
        {
            var entry = zip.GetEntry($"{Prefix}{id}/{name}") ?? throw new InvalidDataException("Missing resource.");
            if (entry.Length <= 0 || entry.Length > Limit(name) ||
                (entry.ExternalAttributes & 0xF0000000) == 0xA0000000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Invalid resource size or link.");
            using var stream = entry.Open();
            var bytes = new byte[entry.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Invalid resource size.");
            return bytes;
        });
    }

    private static int Limit(string name) => name switch
    {
        "plugin.json" => 16 * 1024, "plugin.py" => 128 * 1024, Receipt => 64, _ => 256 * 1024
    };

    private static byte[] ReadLocal(string folder, string name)
    {
        PluginProtocol.RejectLinks(folder);
        string path = Path.Combine(folder, name);
        PluginProtocol.RejectLinks(path);
        using var file = File.OpenRead(path);
        if (file.Length <= 0 || file.Length > Limit(name)) throw new InvalidDataException("Invalid file size.");
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static string Fingerprint(string id, Func<string, byte[]> read)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string name in Files[id])
        {
            string content = Utf8.GetString(read(name)).Replace("\r\n", "\n", StringComparison.Ordinal);
            hash.AppendData(SHA256.HashData(Utf8.GetBytes(content)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsPythonCache(string cacheDir)
    {
        PluginProtocol.RejectLinks(cacheDir);
        if (!Directory.Exists(cacheDir)) return false;
        foreach (string item in Directory.EnumerateFileSystemEntries(cacheDir))
        {
            PluginProtocol.RejectLinks(item);
            if (!File.Exists(item)) return false;
            string name = Path.GetFileName(item);
            if (!name.StartsWith("plugin.", StringComparison.Ordinal) ||
                (!name.EndsWith(".pyc", StringComparison.Ordinal) && !name.EndsWith(".pyo", StringComparison.Ordinal)))
                return false;
        }
        return true;
    }

    private static bool Unmodified(string folder, string id)
    {
        try
        {
            PluginProtocol.RejectLinks(folder);
            bool python = Files[id].Contains("plugin.py");
            foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                string name = Path.GetFileName(entry);
                if (name == Receipt || Files[id].Contains(name, StringComparer.Ordinal))
                {
                    PluginProtocol.RejectLinks(entry);
                    if (!File.Exists(entry)) return false;
                    continue;
                }
                if (python && name == "__pycache__" && IsPythonCache(entry)) continue;
                return false;
            }
            string actual = Fingerprint(id, name => ReadLocal(folder, name));
            if (File.Exists(Path.Combine(folder, Receipt)))
                return Encoding.ASCII.GetString(ReadLocal(folder, Receipt)) == actual;
            return Legacy.GetValueOrDefault(id)?.Contains(actual, StringComparer.Ordinal) == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
        { return false; }
    }

    public IReadOnlyList<PluginUpgrade> FindUpgrades(PluginManager manager)
    {
        var upgrades = new List<PluginUpgrade>();
        foreach (var item in manager.Plugins)
        {
            if (item.State == PluginState.Invalid || !_examples.TryGetValue(item.Id, out var example) ||
                !Version.TryParse(item.Version, out var installed) || installed >= example.Version ||
                item.DirectoryPath != Path.Combine(manager.RootDirectory, item.Id)) continue;
            upgrades.Add(new(item.Id, item.Name, example.Version, !Unmodified(item.DirectoryPath, item.Id)));
        }
        return upgrades;
    }

    public void Install(string root, string id) => Replace(root, id, upgrade: false);

    public async Task UpgradeAsync(PluginManager manager, string id)
    {
        var item = manager.Plugins.Single(plugin => plugin.Id == id);
        if (item.State is PluginState.Starting or PluginState.Invalid || item.DirectoryPath != Path.Combine(manager.RootDirectory, id))
            throw new InvalidOperationException("Plugin unavailable.");
        if (!FindUpgrades(manager).Any(upgrade => upgrade.Id == id && !upgrade.Modified))
            throw new InvalidDataException("No matching unmodified plugin to update.");
        bool running = item.State == PluginState.Running;
        if (running) await manager.StopAsync(id);
        string? backup = null;
        try
        {
            backup = Replace(manager.RootDirectory, id, upgrade: true);
            manager.Discover();
            if (running && !await manager.StartAsync(id)) throw new InvalidOperationException("Plugin failed to restart.");
        }
        catch
        {
            if (backup is not null)
            {
                await manager.StopAsync(id);
                Directory.Move(item.DirectoryPath, backup + ".failed");
                Directory.Move(backup, item.DirectoryPath);
            }
            manager.Discover();
            if (running && Unmodified(item.DirectoryPath, id)) await manager.StartAsync(id);
            throw;
        }
    }

    /// <summary>Stage before swapping. Previous versions live outside the plugin discovery root.</summary>
    private string? Replace(string root, string id, bool upgrade)
    {
        if (!_examples.TryGetValue(id, out var example)) throw new ArgumentException("Unknown plugin.", nameof(id));
        Directory.CreateDirectory(root);
        PluginProtocol.RejectLinks(root);
        string destination = Path.Combine(root, id);
        string parent = Directory.GetParent(root)!.FullName;
        string stage = Path.Combine(parent, $".install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var (name, data) in example.Files) File.WriteAllBytes(Path.Combine(stage, name), data);
            File.WriteAllText(Path.Combine(stage, Receipt), Fingerprint(id, name => example.Files[name]));
            if (!upgrade)
            {
                Directory.Move(stage, destination);
                return null;
            }

            var current = PluginProtocol.ReadManifest(destination);
            if (current.Id != id || !Version.TryParse(current.Version, out var installed) ||
                installed >= example.Version || !Unmodified(destination, id))
                throw new InvalidDataException("Installed plugin changed.");
            string backups = Path.Combine(parent, "PluginBackups");
            Directory.CreateDirectory(backups);
            PluginProtocol.RejectLinks(backups);
            string backup = Path.Combine(backups, $"{id}-{installed}-{Guid.NewGuid():N}");
            Directory.Move(destination, backup);
            try { Directory.Move(stage, destination); }
            catch
            {
                Directory.Move(backup, destination);
                throw;
            }
            return backup;
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                foreach (string name in example.Files.Keys.Append(Receipt)) File.Delete(Path.Combine(stage, name));
                Directory.Delete(stage);
            }
        }
    }
}
