"""Verify a published release by downloading its public assets; never executes archive contents."""
import argparse
import ast
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import subprocess
import sys
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
import zipfile


PLUGIN_PACK_VERSION = (0, 9, 0)
INSTALLER_VERSION = (0, 9, 5)
PLUGIN_PACK_LIMIT = 2 * 1024 * 1024
VERSION = r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}"


def release_archives(tag):
    """A stable app release includes a pack from v0.9.0 and an installer from v0.9.5. A plugins-v tag ships just the pack."""
    match = re.fullmatch(rf"(plugins-)?v({VERSION})", tag)
    if not match:
        raise ValueError("Version tag format")
    version = tuple(map(int, match[2].split(".")))
    if max(version) > 65535 or (match[1] and version < PLUGIN_PACK_VERSION):
        raise ValueError("Version tag range")
    app = None if match[1] else f"LandBar-v{match[2]}-win-x64.zip"
    pack = f"LandBar-plugins-v{match[2]}.zip" if version >= PLUGIN_PACK_VERSION else None
    installer = f"LandBar-Setup-v{match[2]}.exe" if (not match[1] and version >= INSTALLER_VERSION) else None
    return version, app, pack, installer


def parse_checksums(text, expected):
    hashes = {}
    for line in text.splitlines():
        match = re.fullmatch(r"([0-9a-fA-F]{64})[ \t]+\*?(.+)", line)
        if not match or match[2] in hashes or match[2] not in expected:
            raise ValueError("Invalid, unexpected or duplicate checksum")
        hashes[match[2]] = match[1].lower()
    if hashes.keys() != set(expected):
        raise ValueError("Missing archive checksum")
    return hashes


def approved_plugin_files(version):
    """Versioned public examples, with exact paths rather than provider-directory wildcards."""
    providers = {}
    if version >= (0, 4, 0):
        providers["focus-timer"] = ("plugin.json", "plugin.ps1", "README.md")
    if version >= (0, 5, 0):
        providers["pixel-pet"] = ("plugin.json", "plugin.ps1", "README.md")
    if version >= (0, 6, 0):
        providers["codex-balance"] = ("plugin.json", "plugin.py", "README.md")
    if version >= (0, 8, 0):
        providers["gemini-balance"] = ("plugin.json", "plugin.py", "README.md")
    if version >= PLUGIN_PACK_VERSION:
        providers["screen-layout"] = ("plugin.json", "plugin.ps1", "Layout.cs", "Windows.cs", "README.md")
    return {f"app/PluginExamples/{provider}/{filename}"
            for provider, filenames in providers.items() for filename in filenames}


def unique_object(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError("Duplicate manifest field")
    return fields


def verify_plugin_examples(archive, version, check, *, standalone=False):
    expected = approved_plugin_files(version)
    entries = [entry for entry in archive.infolist()
               if standalone or entry.filename.casefold().startswith("app/pluginexamples/")]
    actual = {entry.filename for entry in entries}
    check("Only exact approved public plugin files are bundled", actual == expected and len(entries) == len(expected),
          {"missing": sorted(expected - actual), "unexpected": sorted(actual - expected)})
    for entry in entries:
        check(f"Regular, bounded plugin file {entry.filename}",
              entry.filename == entry.orig_filename and not stat.S_ISLNK(entry.external_attr >> 16)
              and entry.compress_type in (zipfile.ZIP_DEFLATED, zipfile.ZIP_STORED)
              and 0 < entry.file_size <= 256 * 1024)
        if standalone:
            # Read every file, including documentation and C# sources, to check CRC and encoding.
            archive.read(entry).decode("utf-8-sig")
    for name in sorted(expected):
        if not name.endswith("/plugin.json"):
            continue
        prefix = name.removesuffix("plugin.json")
        provider = name.split("/")[2]
        manifest_bytes = archive.read(name)
        check(f"{provider} manifest size", len(manifest_bytes) <= 16 * 1024)
        manifest = json.loads(manifest_bytes.decode("utf-8-sig"), object_pairs_hook=unique_object)
        check(f"{provider} declares supported protocol", isinstance(manifest, dict) and
              manifest.get("id") == provider and type(manifest.get("protocolVersion")) is int and
              manifest["protocolVersion"] == 1)
        if version >= PLUGIN_PACK_VERSION:
            for field, limit in (("name", 64), ("description", 240)):
                value = manifest.get(field)
                check(f"{provider} has a valid {field}", isinstance(value, str) and "\x00" not in value and
                      len(value.encode("utf-16-le")) <= 2 * limit and (field == "description" or value.strip()))
            declared = manifest.get("version")
            check(f"{provider} declares a plugin version", isinstance(declared, str) and
                  re.fullmatch(VERSION, declared) and max(map(int, declared.split("."))) <= 65535)
        if prefix + "plugin.py" in expected:
            check(f"{provider} uses a portable Python launcher", manifest.get("command") == "py.exe" and
                  manifest.get("arguments") == ["-3", "-u", "plugin.py"])
            source = archive.read(prefix + "plugin.py")
            check(f"{provider} source size", 0 < len(source) <= 128 * 1024)
            ast.parse(source.decode("utf-8-sig"), filename=provider + "/plugin.py")
            check(f"{provider} contains valid Python source", True)
        else:
            check(f"{provider} uses Windows PowerShell", manifest.get("command") == "powershell.exe")
            if version >= PLUGIN_PACK_VERSION:
                check(f"{provider} uses approved PowerShell arguments", manifest.get("arguments") ==
                      ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "plugin.ps1"])
            check(f"{provider} preserves PowerShell encoding",
                  archive.read(prefix + "plugin.ps1").startswith(b"\xef\xbb\xbf"))


def verify_plugin_pack(path, version, check, application=None):
    check("Plugin pack has a bounded size", 0 < path.stat().st_size <= PLUGIN_PACK_LIMIT)
    with zipfile.ZipFile(path) as pack:
        verify_plugin_examples(pack, version, check, standalone=True)
        if application is not None:
            with zipfile.ZipFile(application) as app:
                check("Plugin pack matches bundled examples",
                      all(pack.getinfo(name).file_size == app.getinfo(name).file_size and
                          pack.read(name) == app.read(name) for name in pack.namelist()))


def main():
    parser = argparse.ArgumentParser()
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--repository")
    source.add_argument("--plugin-pack", type=Path, help="Validate a local plugin ZIP without network access")
    parser.add_argument("--tag", required=True)
    parser.add_argument("--expected-commit", default="")
    parser.add_argument("--output", default="artifacts/release-verification")
    args = parser.parse_args()
    output = Path(args.output)
    report = {"repository": args.repository, "tag": args.tag, "passed": False,
              "downloadAuthentication": "none", "checks": []}

    def check(name, condition, detail=None):
        report["checks"].append({"name": name, "passed": bool(condition), "detail": detail})
        if not condition:
            raise ValueError(name)

    if args.plugin_pack:
        version, app_name, pack_name, _installer_name = release_archives(args.tag)
        check("Plugin pack filename", args.plugin_pack.name == pack_name)
        verify_plugin_pack(args.plugin_pack, version, check, args.plugin_pack.with_name(app_name) if app_name else None)
        return 0

    output.mkdir(parents=True, exist_ok=True)

    def api(path):
        headers = {"Accept": "application/vnd.github+json", "User-Agent": "LandBar-release-verifier",
                   "X-GitHub-Api-Version": "2022-11-28"}
        token = os.environ.get("GH_TOKEN")
        if token:
            headers["Authorization"] = "Bearer " + token
        request = urllib.request.Request("https://api.github.com/" + path, headers=headers)
        with urllib.request.urlopen(request, timeout=45) as response:
            return json.load(response)

    def digest(path):
        result = hashlib.sha256()
        with path.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                result.update(chunk)
        return result.hexdigest()

    def download(asset, filename):
        url = asset["browser_download_url"]
        expected = f"https://github.com/{args.repository}/releases/download/{args.tag}/{filename}"
        check(f"Public download URL for {filename}", url == expected)
        destination = output / filename
        environment = {key: value for key, value in os.environ.items()
                       if key not in ("GH_TOKEN", "GITHUB_TOKEN")}
        # No token or Authorization header is supplied to curl. --disable ignores curlrc files.
        command = ["curl", "--disable", "--fail", "--location", "--silent", "--show-error",
                   "--retry", "3", "--retry-all-errors", "--retry-delay", "2",
                   "--retry-max-time", "600", "--connect-timeout", "30", "--max-time", "300",
                   "--proto", "=https", "--proto-redir", "=https", "--max-filesize", str(asset["size"]),
                   "--output", str(destination), url]
        result = subprocess.run(command, env=environment, text=True, capture_output=True)
        check(f"Unauthenticated download of {filename}", result.returncode == 0,
              {"curlExitCode": result.returncode})
        check(f"Download length for {filename}", destination.stat().st_size == asset["size"],
              {"expected": asset["size"], "actual": destination.stat().st_size})
        asset_digest = asset.get("digest") or ""
        if (version >= PLUGIN_PACK_VERSION and filename.endswith(".zip")) or (
            version >= INSTALLER_VERSION and filename.endswith(".exe")
        ):
            # The desktop updater and WinGet manifests rely on the release API SHA256 digest.
            check(f"GitHub publishes a SHA256 digest for {filename}", re.fullmatch("sha256:[a-fA-F0-9]{64}", asset_digest))
        if asset_digest.startswith("sha256:"):
            check(f"GitHub asset digest for {filename}", digest(destination) == asset_digest[7:].lower())
        return destination

    try:
        check("Repository format", bool(re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", args.repository)))
        version, archive_name, pack_name, installer_name = release_archives(args.tag)
        if args.expected_commit:
            check("Expected commit format", bool(re.fullmatch(r"[0-9a-fA-F]{40}", args.expected_commit)))
        repository = api(f"repos/{args.repository}")
        check("Repository is public", repository.get("private") is False)
        release = api(f"repos/{args.repository}/releases/tags/{args.tag}")
        check("Published stable release", release["tag_name"] == args.tag and
              release["draft"] is False and release["prerelease"] is False)
        tagged = api(f"repos/{args.repository}/commits/{urllib.parse.quote(args.tag, safe='')}")["sha"]
        target = release["target_commitish"]
        target_commit = api(f"repos/{args.repository}/commits/{urllib.parse.quote(target, safe='')}")["sha"]
        check("Release target matches tag commit", target_commit == tagged)
        if args.expected_commit:
            check("Release workflow commit matches tag", tagged.lower() == args.expected_commit.lower())
        report.update({"releaseUrl": release["html_url"], "tagCommit": tagged,
                       "targetCommit": target_commit, "releaseId": release["id"]})
        assets = {asset["name"]: asset for asset in release["assets"]}
        archives = {name for name in (archive_name, pack_name, installer_name) if name}
        check("Expected release asset set", len(assets) == len(release["assets"]) and
              set(assets) == archives | {"SHA256SUMS.txt"}, sorted(assets))
        check("Checksum file has a bounded size", 0 < assets["SHA256SUMS.txt"]["size"] < 64 * 1024)
        checksum_path = download(assets["SHA256SUMS.txt"], "SHA256SUMS.txt")
        expected_hashes = parse_checksums(checksum_path.read_text(encoding="utf-8-sig"), archives)

        def checked_download(name, limit):
            check(f"Bounded download for {name}", 0 < assets[name]["size"] <= limit)
            path = download(assets[name], name)
            check(f"Published checksum matches {name}", digest(path) == expected_hashes[name])
            return path

        archive_path = checked_download(archive_name, 512 * 1024 * 1024) if archive_name else None
        if pack_name:
            pack_path = checked_download(pack_name, PLUGIN_PACK_LIMIT)
            verify_plugin_pack(pack_path, version, check, archive_path)
            report.update({"pluginPackBytes": pack_path.stat().st_size, "pluginPackSha256": expected_hashes[pack_name]})
        if installer_name:
            installer_path = checked_download(installer_name, 512 * 1024 * 1024)
            with installer_path.open("rb") as stream:
                dos_header = stream.read(64)
                pe_offset = int.from_bytes(dos_header[60:64], "little") if len(dos_header) >= 64 else -1
                pe_signature = b""
                if pe_offset >= 0:
                    stream.seek(pe_offset)
                    pe_signature = stream.read(4)
            check("Installer is a valid Windows PE executable",
                  dos_header[:2] == b"MZ" and pe_signature == b"PE\x00\x00")
            report.update({"installerBytes": installer_path.stat().st_size,
                           "installerSha256": expected_hashes[installer_name],
                           "installerDownloadUrl": assets[installer_name]["browser_download_url"]})
        if not archive_path:
            report["passed"] = True
            return 0

        report.update({"archiveBytes": archive_path.stat().st_size, "sha256": expected_hashes[archive_name],
                       "publicDownloadUrl": assets[archive_name]["browser_download_url"]})

        with zipfile.ZipFile(archive_path) as archive:
            infos = archive.infolist()
            names = [entry.filename for entry in infos]
            check("Archive paths are relative and unique", len(names) == len({name.casefold() for name in names}) and
                  all(not name.startswith("/") and "\\" not in name and
                      ".." not in PurePosixPath(name).parts and ":" not in name for name in names))
            check("Archive expansion is bounded", len(names) < 2000 and
                  sum(entry.file_size for entry in infos) < 1024 * 1024 * 1024)
            check("Archive CRC", archive.testzip() is None)
            required = {"app/LandBar.exe", "app/LandBar.dll", "app/LandBar.Core.dll", "app/coreclr.dll",
                        "app/hostfxr.dll", "app/PresentationFramework.dll", "app/System.Windows.Forms.dll",
                        "app/LandBar.deps.json", "app/LandBar.runtimeconfig.json", "app/Assets/Fonts/OFL.txt",
                        "app/Assets/Fonts/README.md", "LandBar.identity.msix", "identity/AppxManifest.xml",
                        "Install.ps1", "Start.ps1", "Uninstall.ps1", "安装并启动.cmd", "启动.cmd", "卸载.cmd",
                        "README.md", "THIRD_PARTY_NOTICES.md", "docs/installation.md", "docs/development.md",
                        "third_party/dotnet/COMPONENTS.txt", "third_party/windows-sdk/sdk_license.rtf"}
            if version >= (0, 4, 0):
                required.update({"app/LandBar.Plugins.dll", "docs/plugins.md",
                                 "app/PluginExamples/focus-timer/plugin.json",
                                 "app/PluginExamples/focus-timer/plugin.ps1",
                                 "app/PluginExamples/focus-timer/README.md"})
            check("Required application, identity, documentation and license files", required.issubset(names),
                  {"missing": sorted(required.difference(names))})
            verify_plugin_examples(archive, version, check)
            blocked = {"smoke-result.json", "notification-test-result.json", "settings.json", "deployment.json", "diagnostics.log",
                       "auth.json", "accounts.json", "config.toml"}
            forbidden = [name for name in names if name.lower().endswith(".pdb") or
                         name.lower().endswith((".pyc", ".pyo", ".bak")) or
                         PurePosixPath(name).name.lower() in blocked or
                         any(part.lower() in ("artifacts", "obj", "bin", "artwork", "__pycache__", ".codex") or
                             part.lower().startswith("evidence-v") for part in PurePosixPath(name).parts)]
            check("No symbols, runtime cache or local diagnostic evidence", not forbidden, forbidden)
            check("README image assets present", any(name.startswith("docs/images/") for name in names))
            executable = archive.read("app/LandBar.exe")
            pe_offset = int.from_bytes(executable[60:64], "little")
            check("Application is Windows x64", executable[:2] == b"MZ" and
                  executable[pe_offset:pe_offset + 4] == b"PE\x00\x00" and
                  int.from_bytes(executable[pe_offset + 4:pe_offset + 6], "little") == 0x8664)
            namespace = "{http://schemas.microsoft.com/appx/manifest/foundation/windows10}"
            identity = ET.fromstring(archive.read("identity/AppxManifest.xml")).find(namespace + "Identity")
            expected_version = args.tag[1:] + ".0"
            check("Identity manifest version matches release", identity is not None and
                  identity.get("Name") == "LandBar.Desktop" and identity.get("Version") == expected_version)
            with zipfile.ZipFile(io.BytesIO(archive.read("LandBar.identity.msix"))) as package:
                check("Identity package CRC", package.testzip() is None)
                embedded = ET.fromstring(package.read("AppxManifest.xml")).find(namespace + "Identity")
                check("Identity package and external manifest agree", embedded is not None and
                      embedded.get("Version") == expected_version and embedded.get("Name") == "LandBar.Desktop")
            deps = json.loads(archive.read("app/LandBar.deps.json"))
            runtime_packs = [name for name in deps["libraries"] if name.startswith("runtimepack.")]
            for package_name in ("Microsoft.NETCore.App.Runtime.win-x64", "Microsoft.WindowsDesktop.App.Runtime.win-x64"):
                matches = [name for name in runtime_packs if name.startswith("runtimepack." + package_name + "/")]
                check(f"Self-contained {package_name}", len(matches) == 1)
                runtime_version = matches[0].split("/")[1]
                prefix = f"third_party/dotnet/{package_name}/{runtime_version}/"
                files = [name for name in names if name.startswith(prefix)]
                check(f"Actual runtime license for {package_name}", any("license" in PurePosixPath(name).name.lower() for name in files))
                if package_name.startswith("Microsoft.NETCore"):
                    check("Runtime third-party notices", any("notice" in PurePosixPath(name).name.lower() for name in files))
            check("Windows SDK license is complete RTF", len(archive.read("third_party/windows-sdk/sdk_license.rtf")) > 10000 and
                  archive.read("third_party/windows-sdk/sdk_license.rtf").startswith(b"{\\rtf"))
            report.update({"archiveEntries": len(names), "identityVersion": expected_version,
                           "runtimePacks": runtime_packs})
        report["passed"] = True
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    finally:
        (output / "verification.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(json.dumps({key: report.get(key) for key in
                          ("passed", "tag", "tagCommit", "sha256", "archiveBytes", "pluginPackSha256", "installerSha256", "error")},
                         ensure_ascii=False))
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
