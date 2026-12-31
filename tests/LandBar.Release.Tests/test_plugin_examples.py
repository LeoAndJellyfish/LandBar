"""Exercise the production release whitelist with synthetic, non-executed ZIP payloads."""
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest import mock
import warnings
import zipfile


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("verify_release", ROOT / "scripts/Verify-Release.py")
VERIFY = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(VERIFY)


CURRENT = (0, 9, 0)


def fixture(version=CURRENT):
    result = {}
    for name in VERIFY.approved_plugin_files(version):
        provider = name.split("/")[2]
        if name.endswith("plugin.json"):
            manifest = {"id": provider, "name": provider, "description": "", "protocolVersion": 1,
                        "command": "powershell.exe", "version": "1.0.0",
                        "arguments": ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "plugin.ps1"]}
            if provider in ("codex-balance", "gemini-balance"):
                manifest.update(command="py.exe", arguments=["-3", "-u", "plugin.py"])
            result[name] = json.dumps(manifest).encode()
        elif name.endswith("plugin.ps1"):
            result[name] = b"\xef\xbb\xbf# synthetic PowerShell source\r\n"
        elif name.endswith("plugin.py"):
            result[name] = b"# synthetic Python source\npass\n"
        else:
            result[name] = b"Synthetic public documentation\n"
    return result


def archive_bytes(files):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        for name, data in files.items():
            archive.writestr(name, data)
    return buffer.getvalue()


def check(name, condition, detail=None):
    if not condition:
        raise ValueError(name)


class PluginArchiveChecks(unittest.TestCase):
    def verify(self, files, version=CURRENT, *, standalone=False):
        with zipfile.ZipFile(io.BytesIO(archive_bytes(files))) as archive:
            VERIFY.verify_plugin_examples(archive, version, check, standalone=standalone)

    def test_current_version_requires_exactly_five_public_examples(self):
        files = fixture()
        self.assertEqual(17, len(files))
        self.verify(files)
        self.verify(files, standalone=True)

    def test_older_versions_retain_their_original_example_sets(self):
        for version, count in (((0, 3, 10), 0), ((0, 4, 0), 3), ((0, 5, 1), 6), ((0, 7, 1), 9), ((0, 8, 2), 12)):
            with self.subTest(version=version):
                files = fixture(version)
                self.assertEqual(count, len(files))
                self.verify(files, version)

    def test_missing_codex_program_is_rejected(self):
        files = fixture()
        del files["app/PluginExamples/codex-balance/plugin.py"]
        with self.assertRaisesRegex(ValueError, "exact approved public plugin files"):
            self.verify(files)

    def test_gemini_is_required_only_from_080(self):
        previous = fixture((0, 7, 1))
        self.verify(previous, (0, 7, 1))
        for files, version in ((previous, (0, 8, 0)), (fixture((0, 8, 0)), (0, 7, 1))):
            with self.subTest(version=version):
                with self.assertRaisesRegex(ValueError, "exact approved public plugin files"):
                    self.verify(files, version)

    def test_private_files_and_nested_programs_are_rejected(self):
        for extra in ("auth.json", "settings.json", "plugin.py.bak", "helper.exe", "__pycache__/plugin.pyc", "nested/plugin.py"):
            with self.subTest(extra=extra):
                files = fixture()
                files["app/PluginExamples/codex-balance/" + extra] = b"synthetic rejected payload"
                with self.assertRaisesRegex(ValueError, "exact approved public plugin files"):
                    self.verify(files)

    def test_unapproved_provider_is_rejected(self):
        files = fixture()
        files["app/PluginExamples/unapproved/plugin.json"] = b"{}"
        with self.assertRaisesRegex(ValueError, "exact approved public plugin files"):
            self.verify(files)

    def test_alternate_windows_path_casing_cannot_bypass_the_allowlist(self):
        files = fixture()
        files["app/pluginexamples/codex-balance/plugin.py"] = b"# rejected Windows path alias"
        with self.assertRaisesRegex(ValueError, "exact approved public plugin files"):
            self.verify(files)

    def test_portable_python_launcher_and_arguments_are_required(self):
        path = "app/PluginExamples/codex-balance/plugin.json"
        for change in ({"command": "C:/Users/Example/python.exe"},
                       {"arguments": ["-3", "-u", "other.py"]}, {"command": "cmd.exe"}):
            with self.subTest(change=change):
                files = fixture()
                manifest = json.loads(files[path])
                manifest.update(change)
                files[path] = json.dumps(manifest).encode()
                with self.assertRaisesRegex(ValueError, "portable Python launcher"):
                    self.verify(files)

    def test_invalid_or_oversized_python_source_is_rejected_without_execution(self):
        path = "app/PluginExamples/codex-balance/plugin.py"
        for source, error in ((b"invalid syntax )", SyntaxError), (b"#" * (128 * 1024 + 1), ValueError)):
            with self.subTest(error=error):
                files = fixture()
                files[path] = source
                with self.assertRaises(error):
                    self.verify(files)

    def test_powershell_encoding_is_preserved(self):
        files = fixture()
        files["app/PluginExamples/pixel-pet/plugin.ps1"] = b"# missing BOM"
        with self.assertRaisesRegex(ValueError, "PowerShell encoding"):
            self.verify(files)

    def test_repository_samples_match_the_release_contract(self):
        files = {}
        for path in VERIFY.approved_plugin_files(CURRENT):
            source = ROOT / "samples" / Path(path).relative_to("app/PluginExamples")
            files[path] = source.read_bytes()
        self.verify(files, standalone=True)

    def test_pack_rejects_extra_missing_duplicate_and_oversized_files(self):
        path = "app/PluginExamples/screen-layout/Windows.cs"
        for name in ("app/LandBar.exe", "../file", "app/PluginExamples/", path.upper()):
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.verify({**fixture(), name: b"extra"}, standalone=True)
        files = fixture()
        del files[path]
        with self.assertRaises(ValueError):
            self.verify(files, standalone=True)
        files[path] = b"A" * (256 * 1024 + 1)
        with self.assertRaises(ValueError):
            self.verify(files, standalone=True)
        buffer = io.BytesIO(archive_bytes(fixture()))
        with warnings.catch_warnings(), zipfile.ZipFile(buffer, "a") as archive:
            warnings.simplefilter("ignore", UserWarning)
            archive.writestr(path, b"second copy")
        with zipfile.ZipFile(buffer) as archive, self.assertRaises(ValueError):
            VERIFY.verify_plugin_examples(archive, CURRENT, check, standalone=True)

    def test_pack_requires_portable_launchers_and_versioned_plugins(self):
        path = "app/PluginExamples/screen-layout/plugin.json"
        for change in ({"version": "1"}, {"version": "0.9.2-dev"}, {"version": "65536.0.0"},
                       {"command": "cmd.exe"}, {"arguments": ["-File", "other.ps1"]},
                       {"name": " "}, {"description": "🤖" * 121}, {"protocolVersion": True}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                files = fixture()
                files[path] = json.dumps({**json.loads(files[path]), **change}).encode()
                self.verify(files, standalone=True)
        files = fixture()
        files[path] = b'{"command":"cmd.exe",' + files[path][1:]
        with self.assertRaisesRegex(ValueError, "Duplicate manifest field"):
            self.verify(files, standalone=True)

    def test_pack_must_match_the_application_when_shipped_together(self):
        with TemporaryDirectory() as directory:
            app, pack = Path(directory) / "app.zip", Path(directory) / "plugins.zip"
            files = fixture()
            pack.write_bytes(archive_bytes(files))
            files["app/LandBar.exe"] = b"synthetic"
            app.write_bytes(archive_bytes(files))
            VERIFY.verify_plugin_pack(pack, CURRENT, check, app)
            name = "app/PluginExamples/screen-layout/Layout.cs"
            files[name] = files[name].swapcase()
            app.write_bytes(archive_bytes(files))
            with self.assertRaisesRegex(ValueError, "matches bundled examples"):
                VERIFY.verify_plugin_pack(pack, CURRENT, check, app)
            pack.write_bytes(bytes(2 * 1024 * 1024 + 1))
            with self.assertRaisesRegex(ValueError, "bounded size"):
                VERIFY.verify_plugin_pack(pack, CURRENT, check)


class ReleaseAssetChecks(unittest.TestCase):
    def test_archive_sets_by_tag(self):
        self.assertEqual(((0, 8, 2), "LandBar-v0.8.2-win-x64.zip", None, None), VERIFY.release_archives("v0.8.2"))
        self.assertEqual((CURRENT, "LandBar-v0.9.0-win-x64.zip", "LandBar-plugins-v0.9.0.zip", None),
                         VERIFY.release_archives("v0.9.0"))
        self.assertEqual(((0, 9, 4), "LandBar-v0.9.4-win-x64.zip", "LandBar-plugins-v0.9.4.zip", None),
                         VERIFY.release_archives("v0.9.4"))
        self.assertEqual(((0, 9, 5), "LandBar-v0.9.5-win-x64.zip", "LandBar-plugins-v0.9.5.zip", "LandBar-Setup-v0.9.5.exe"),
                         VERIFY.release_archives("v0.9.5"))
        self.assertEqual(((0, 9, 1), None, "LandBar-plugins-v0.9.1.zip", None), VERIFY.release_archives("plugins-v0.9.1"))
        self.assertEqual(((0, 9, 5), None, "LandBar-plugins-v0.9.5.zip", None), VERIFY.release_archives("plugins-v0.9.5"))
        for bad in ("plugins-v0.8.2", "0.9.0", "plugins-v0.9.0-beta", "v0.09.0", "v0.9.65536"):
            with self.subTest(tag=bad), self.assertRaises(ValueError):
                VERIFY.release_archives(bad)

    def test_one_checksum_per_expected_archive(self):
        expected = {"app.zip": "a" * 64, "plugins.zip": "b" * 64}
        lines = [f"{digest}  {name}\n" for name, digest in expected.items()]
        text = "".join(lines)
        self.assertEqual(expected, VERIFY.parse_checksums(text, expected))
        for invalid in (lines[0], text + lines[0], text + "unrecognized", text.replace("app.zip", "junk.zip")):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                VERIFY.parse_checksums(invalid, expected)

    def test_plugin_release_verifier_requires_api_digest_and_published_checksum(self):
        repo, tag, commit = "test/LandBar", "plugins-v0.9.1", "a" * 40
        name = "LandBar-plugins-v0.9.1.zip"
        pack = archive_bytes(fixture())
        checksum = hashlib.sha256(pack).hexdigest()
        files = {name: pack, "SHA256SUMS.txt": f"{checksum}  {name}\n".encode()}
        release = {"tag_name": tag, "draft": False, "prerelease": False, "target_commitish": commit,
                   "html_url": "https://github.com/test/LandBar/releases", "id": 1, "assets": [
                       {"name": key, "size": len(data), "digest": "sha256:" + hashlib.sha256(data).hexdigest(),
                        "browser_download_url": f"https://github.com/{repo}/releases/download/{tag}/{key}"}
                       for key, data in files.items()]}

        def api(request, timeout):
            data = release if "/releases/" in request.full_url else {"private": False, "sha": commit}
            return io.BytesIO(json.dumps(data).encode())

        def download(command, **kwargs):
            Path(command[-2]).write_bytes(files[command[-1].split("/")[-1]])
            return subprocess.CompletedProcess(command, 0)

        with TemporaryDirectory() as output, mock.patch.object(VERIFY.urllib.request, "urlopen", api), \
                mock.patch.object(VERIFY.subprocess, "run", download), mock.patch("builtins.print"), \
                mock.patch.object(sys, "argv", ["verify", "--repository", repo, "--tag", tag, "--output", output]):
            self.assertEqual(0, VERIFY.main())
            release["assets"][0]["digest"] = None
            self.assertEqual(1, VERIFY.main())
            files[name] = pack[:-1] + b"x"
            release["assets"][0]["digest"] = "sha256:" + hashlib.sha256(files[name]).hexdigest()
            self.assertEqual(1, VERIFY.main())
            report = json.loads(Path(output, "verification.json").read_text(encoding="utf-8"))
            self.assertIn("Published checksum", report["error"])

    def test_app_release_verifier_accepts_32bit_inno_installer_pe(self):
        repo, tag, commit = "test/LandBar", "v0.9.5", "b" * 40
        app_name = "LandBar-v0.9.5-win-x64.zip"
        pack_name = "LandBar-plugins-v0.9.5.zip"
        installer_name = "LandBar-Setup-v0.9.5.exe"
        plugins = fixture()
        pack = archive_bytes(plugins)
        x64_exe = b"MZ" + bytes(58) + (64).to_bytes(4, "little") + b"PE\x00\x00" + (0x8664).to_bytes(2, "little")
        inno_exe = b"MZ" + bytes(58) + (64).to_bytes(4, "little") + b"PE\x00\x00" + (0x014C).to_bytes(2, "little")
        manifest = b'<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Identity Name="LandBar.Desktop" Version="0.9.5.0" /></Package>'
        app_files = {
            **plugins,
            "app/LandBar.exe": x64_exe,
            "app/LandBar.dll": b"dll",
            "app/LandBar.Core.dll": b"dll",
            "app/LandBar.Plugins.dll": b"dll",
            "app/coreclr.dll": b"dll",
            "app/hostfxr.dll": b"dll",
            "app/PresentationFramework.dll": b"dll",
            "app/System.Windows.Forms.dll": b"dll",
            "app/LandBar.deps.json": json.dumps({"libraries": {
                "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.0": {},
                "runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.0": {},
            }}).encode(),
            "app/LandBar.runtimeconfig.json": b"{}",
            "app/Assets/Fonts/OFL.txt": b"ofl",
            "app/Assets/Fonts/README.md": b"readme",
            "LandBar.identity.msix": archive_bytes({"AppxManifest.xml": manifest}),
            "identity/AppxManifest.xml": manifest,
            "Install.ps1": b"#",
            "Start.ps1": b"#",
            "Uninstall.ps1": b"#",
            "安装并启动.cmd": b"@echo off",
            "启动.cmd": b"@echo off",
            "卸载.cmd": b"@echo off",
            "README.md": b"# LandBar",
            "THIRD_PARTY_NOTICES.md": b"# notices",
            "docs/installation.md": b"# install",
            "docs/development.md": b"# dev",
            "docs/plugins.md": b"# plugins",
            "docs/images/hero.svg": b"<svg/>",
            "third_party/dotnet/COMPONENTS.txt": b"ok",
            "third_party/dotnet/Microsoft.NETCore.App.Runtime.win-x64/10.0.0/LICENSE.TXT": b"mit",
            "third_party/dotnet/Microsoft.NETCore.App.Runtime.win-x64/10.0.0/THIRD-PARTY-NOTICES.TXT": b"notices",
            "third_party/dotnet/Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.0/LICENSE.TXT": b"mit",
            "third_party/windows-sdk/sdk_license.rtf": b"{\\rtf1 " + b"a" * 10050,
        }
        app = archive_bytes(app_files)
        files = {app_name: app, pack_name: pack, installer_name: inno_exe}
        checksum_text = "".join(f"{hashlib.sha256(data).hexdigest()}  {name}\n" for name, data in files.items())
        files["SHA256SUMS.txt"] = checksum_text.encode()
        release = {"tag_name": tag, "draft": False, "prerelease": False, "target_commitish": commit,
                   "html_url": "https://github.com/test/LandBar/releases", "id": 2, "assets": [
                       {"name": key, "size": len(data), "digest": "sha256:" + hashlib.sha256(data).hexdigest(),
                        "browser_download_url": f"https://github.com/{repo}/releases/download/{tag}/{key}"}
                       for key, data in files.items()]}

        def api(request, timeout):
            data = release if "/releases/" in request.full_url else {"private": False, "sha": commit}
            return io.BytesIO(json.dumps(data).encode())

        def download(command, **kwargs):
            Path(command[-2]).write_bytes(files[command[-1].split("/")[-1]])
            return subprocess.CompletedProcess(command, 0)

        with TemporaryDirectory() as output, mock.patch.object(VERIFY.urllib.request, "urlopen", api), \
                mock.patch.object(VERIFY.subprocess, "run", download), mock.patch("builtins.print"), \
                mock.patch.object(sys, "argv", ["verify", "--repository", repo, "--tag", tag, "--output", output]):
            self.assertEqual(0, VERIFY.main())
            report = json.loads(Path(output, "verification.json").read_text(encoding="utf-8"))
            self.assertEqual(hashlib.sha256(inno_exe).hexdigest(), report["installerSha256"])
            bad_exe = b"not-a-pe-file"
            files[installer_name] = bad_exe
            files["SHA256SUMS.txt"] = "".join(
                f"{hashlib.sha256(data).hexdigest()}  {name}\n"
                for name, data in files.items() if name != "SHA256SUMS.txt"
            ).encode()
            for asset in release["assets"]:
                data = files[asset["name"]]
                asset["size"] = len(data)
                asset["digest"] = "sha256:" + hashlib.sha256(data).hexdigest()
            self.assertEqual(1, VERIFY.main())
            report = json.loads(Path(output, "verification.json").read_text(encoding="utf-8"))
            self.assertIn("valid Windows PE executable", report["error"])

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 required for packaging")
    def test_plugins_only_build_is_independent_of_app_version_and_excludes_local_files(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "scripts").mkdir()
            for name in ("Package.ps1", "Verify-Release.py"):
                shutil.copyfile(ROOT / "scripts" / name, root / "scripts" / name)
            project = root / "src/LandBar/LandBar.csproj"
            project.parent.mkdir(parents=True)
            project.write_text("<Project><PropertyGroup><Version>0.9.0</Version></PropertyGroup></Project>")
            files = fixture()
            for name, data in files.items():
                sample = root / "samples" / Path(name).relative_to("app/PluginExamples")
                sample.parent.mkdir(parents=True, exist_ok=True)
                sample.write_bytes(data)
            (root / "samples/screen-layout/settings.json").write_bytes(b"private")
            command = ["pwsh", "-NoProfile", "-File", str(root / "scripts/Package.ps1"),
                       "-PluginsOnly", "-Version", "v0.9.1"]
            result = subprocess.run(command, capture_output=True, timeout=30)
            self.assertEqual(0, result.returncode, result.stderr)
            output = root / "releases/plugins"
            pack = output / "LandBar-plugins-v0.9.1.zip"
            self.assertEqual({pack.name, "SHA256SUMS.txt"}, {item.name for item in output.iterdir()})
            self.assertEqual(f"{hashlib.sha256(pack.read_bytes()).hexdigest()}  {pack.name}\n",
                             (output / "SHA256SUMS.txt").read_text(encoding="utf-8"))
            with zipfile.ZipFile(pack) as archive:
                self.assertEqual(files, {name: archive.read(name) for name in archive.namelist()})
            previous = {item.name: item.read_bytes() for item in output.iterdir()}
            (root / "samples/screen-layout/plugin.json").write_bytes(b"{}")
            failure = subprocess.run(command, capture_output=True, timeout=30)
            self.assertNotEqual(0, failure.returncode)
            self.assertEqual(previous, {item.name: item.read_bytes() for item in output.iterdir()})


if __name__ == "__main__":
    unittest.main()
