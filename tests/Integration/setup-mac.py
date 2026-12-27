#!/usr/bin/env python3
"""Offline launcher tests. Only synthetic packages and tools in a disposable home."""
import contextlib
import hashlib
import importlib.util
import io
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile


sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("setup_mac", ROOT / "scripts/setup_mac.py")
setup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(setup)
PACKAGES = setup.packages
BLENDER = setup.blender_package

# Login status intentionally contains a private marker so accidental
# logging would be observable. Every Studio dependency is a shell stub.
FAKE = r'''#!/bin/sh
set -eu
name=TOOL
case "$*" in
    --version)
        case "$name" in
            dotnet) echo 10.0.405 ;;
            godot) echo 4.8.stable.official.abc123 ;;
            blender) echo 'Blender 4.5.18 LTS' ;;
            *) echo "$name 1.0" ;;
        esac
        exit 0 ;;
    'auth status --hostname github.com'|'login status')
        echo private-status-marker >&2
        if [ -f "$HOME/$name-auth" ]; then
            echo "Logged in using ChatGPT" >&2
            exit 0
        fi
        echo 'Not logged in' >&2
        exit 1 ;;
    'auth login --hostname github.com --web --git-protocol https'|'login')
        : > "$HOME/$name-auth" ;;
    restore*|build*|run*)
        test "$DOTNET_CLI_TELEMETRY_OPTOUT" = 1
        test "$DOTNET_GENERATE_ASPNET_CERTIFICATE" = false
        test -x "$DOTNET_ROOT/dotnet"
        test -x "$DESAV_GODOT"
        test -x "$DESAV_CODEX"
        test -n "$(command -v gh)"
        test -n "$(command -v codex)"
        test -n "$(command -v dotnet)"
        test -f DeSavStudio.slnx ;;
    *) exit 99 ;;
esac
echo "$name $*" >> "$HOME/log"
if [ "$1" = "${FAIL_AT:-}" ]; then exit 7; fi
'''


def binary(name):
    return FAKE.replace("name=TOOL", "name=" + name).encode()


def archive(pkg):
    output = io.BytesIO()
    data = binary(pkg.name)
    if pkg.url.endswith(".zip"):
        with zipfile.ZipFile(output, "w") as file:
            item = zipfile.ZipInfo(pkg.executable)
            item.external_attr = 0o100755 << 16
            file.writestr(item, data)
    else:
        with tarfile.open(fileobj=output, mode="w:gz") as file:
            item = tarfile.TarInfo(pkg.executable)
            item.mode = 0o755
            item.size = len(data)
            file.addfile(item, io.BytesIO(data))
    return output.getvalue()


class LauncherTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(prefix="Mika's setup ")
        self.addCleanup(directory.cleanup)
        home = self.home = Path(directory.name)
        self.root = home / "checkout"
        self.tools = home / "Library/Application Support/DeSav Studio/tools"
        (self.root / "scripts/mobile").mkdir(parents=True)
        (self.root / "DeSavStudio.slnx").touch()
        (self.root / "scripts/mobile/setup.py").write_text(
            'import os,sys\nwith open(os.environ["HOME"] + "/log", "a") as f: print("mobile", *sys.argv[1:], file=f)\n')
        self.bin = home / "existing"
        self.bin.mkdir()
        self.make_tool("git")
        self.log = home / "log"
        self.apply(patch.dict(os.environ, {"HOME": str(home), "PATH": str(self.bin)}, clear=True))
        self.apply(patch.multiple(setup, ROOT=self.root, APPS=home / "apps", EXTRA_BINS=()))
        self.apply(patch.object(setup.sys, "platform", "darwin"))
        self.machine = self.apply(patch.object(setup.platform, "machine", return_value="arm64"))
        self.packs = {}
        self.apply(patch.object(setup, "packages", self.packages))
        self.fetch = self.apply(patch.object(setup, "fetch", side_effect=lambda url, file: file.write_bytes(self.packs[url])))
        self.apply(patch.object(setup, "blender_package", self.blender_package))
        self.apply(patch.object(setup.tempfile, "tempdir", str(home)))
        self.image = self.apply(patch.object(setup, "image_command", side_effect=self.image_command))
        self.identity = ("Authority=Developer ID Application: Stichting Blender Foundation (68UA947AUU)\n"
                         "TeamIdentifier=68UA947AUU\n")
        self.reject = False
        self.collision = False

    def apply(self, change):
        result = change.start()
        self.addCleanup(change.stop)
        return result

    def packages(self, arch):
        result = []
        for pkg in PACKAGES(arch):
            data = self.packs.setdefault(pkg.url, archive(pkg))
            sha = hashlib.sha512 if pkg.name == "dotnet" else hashlib.sha256
            result.append(pkg._replace(digest=sha(data).hexdigest()))
        return result

    def make_tool(self, name):
        tool = self.bin / name
        tool.write_bytes(binary(name))
        tool.chmod(0o700)
        return str(tool)

    def blender_package(self, arch):
        image = BLENDER(arch)
        data = self.packs[image.url] = b"fixture image"
        return image._replace(digest=hashlib.sha256(data).hexdigest())

    def image_command(self, command, *args):
        if command == "/usr/bin/hdiutil" and args[0] == "attach":
            self.assertEqual(args[:4], ("attach", "-nobrowse", "-readonly", "-mountpoint"))
            mount, image = args[4:]
            self.assertEqual(mount.parent, self.home)
            self.assertFalse(any(mount.iterdir()))
            self.assertEqual(image.read_bytes(), b"fixture image")
            exe = mount / setup.BLENDER
            exe.parent.mkdir(parents=True)
            exe.write_bytes(binary("blender"))
            exe.chmod(0o700)
        elif command == "/usr/bin/hdiutil" and args[0] == "detach":
            self.assertEqual(args[1].parent, self.home)
            shutil.rmtree(args[1] / "Blender.app")
        elif command == "/usr/bin/codesign":
            if args[0] == "-dv":
                self.assertEqual(args[:2], ("-dv", "--verbose=3"))
                return self.identity
            self.assertEqual(args[:3], ("--verify", "--deep", "--strict"))
        elif command == "/usr/sbin/spctl":
            self.assertEqual(args[:4], ("--assess", "-vv", "--type", "execute"))
            if self.reject:
                raise subprocess.CalledProcessError(1, command)
        elif command == "/usr/bin/ditto":
            shutil.copytree(*args)
        elif command == "/bin/mv":
            self.assertEqual(args[0], "-n")
            self.assertEqual(args[2], self.home / "Applications")
            target = args[2] / "Blender.app"
            if self.collision:
                target.mkdir()
                (target / "unrelated").write_text("keep")
            if not target.exists():
                args[1].rename(target)
        else:
            self.fail(f"unexpected system tool {command}")
        return ""

    def cli(self, *args, expected=0):
        with patch.dict(os.environ), contextlib.redirect_stdout(io.StringIO()) as out, contextlib.redirect_stderr(io.StringIO()) as err:
            result = setup.main(list(args))
        self.assertEqual(expected, result, out.getvalue() + err.getvalue())
        self.assertNotIn("private-status-marker", out.getvalue() + err.getvalue())
        return out.getvalue()

    def test_shell_entry_point_from_outside_checkout(self):
        wrapper = self.root / "scripts/setup-mac.sh"
        wrapper.write_bytes((ROOT / "scripts/setup-mac.sh").read_bytes())
        python = self.bin / "python3"
        python.write_text('#!/bin/sh\ntest -f DeSavStudio.slnx && echo "$*"\n')
        python.chmod(0o700)
        env = dict(os.environ, PATH=str(self.bin) + ":/usr/bin:/bin")
        command = ["/bin/sh", wrapper, "--check", "--mobile"]
        result = subprocess.check_output(command, cwd=self.home, env=env, text=True)
        self.assertEqual(result.strip(), "-I -B scripts/setup_mac.py --check --mobile")
        self.fetch.assert_not_called()

    def test_check_does_not_install_build_or_launch(self):
        self.cli("--check", "--mobile", expected=1)
        self.fetch.assert_not_called()
        self.assertFalse(self.tools.exists())
        self.assertEqual(self.log.read_text().splitlines(), ["mobile --check"])

    def test_targets_without_mobile_sdk(self):
        self.cli("--check", "--targets", expected=1)
        self.fetch.assert_not_called()
        self.assertEqual(self.log.read_text().splitlines(), ["mobile --check --targets"])

    def test_fresh_mac_launch_then_repeat_and_export_shell_paths(self):
        result = self.cli()
        self.assertIn("127.0.0.1:5067", result)
        self.assertEqual(self.log.read_text().splitlines(), [
            "dotnet restore -m:1", "dotnet build -m:1 --disable-build-servers --no-restore",
            "dotnet run --no-build --project src/GameFactory.Web"])
        self.assertFalse((self.home / "gh-auth").exists())
        self.cli("--check")
        self.assertEqual(self.fetch.call_count, 4)
        script = self.cli("--env") + '\nfor tool in dotnet codex gh godot; do command -v "$tool" || exit 1; done'
        resolved = subprocess.check_output(["/bin/sh", "-ec", script], text=True)
        self.assertEqual(resolved.count(str(self.tools)), 4)

    def test_intel_login_only_when_missing_and_optional_mobile(self):
        self.machine.return_value = "x86_64"
        self.cli("--login", "--mobile", "--no-launch")
        self.cli("--login", "--no-launch")
        self.assertEqual(self.fetch.call_count, 4)
        history = self.log.read_text()
        self.assertEqual(history.count("gh auth login --hostname github.com --web --git-protocol https"), 1)
        self.assertEqual(history.count("codex login"), 1)
        self.assertEqual(history.count("mobile --install"), 1)
        self.assertNotIn("dotnet run", history)
        self.assertNotIn("--scopes", history)

    def test_existing_tools_and_explicit_configuration(self):
        for name in ("gh", "godot", "codex", "dotnet"):
            self.make_tool(name)
        os.environ.update(DESAV_PORT="6034", DESAV_GODOT=str(self.bin / "godot"), DESAV_CODEX=str(self.bin / "codex"))
        self.assertIn("127.0.0.1:6034", self.cli())
        self.fetch.assert_not_called()
        self.assertFalse(self.tools.exists())
        os.environ["DESAV_GODOT"] = str(self.bin / "missing")
        self.cli("--check", expected=1)
        self.fetch.assert_not_called()

    def test_reject_bad_download_and_never_replace_existing_folder(self):
        pkg = self.packages("arm64")[0]
        self.fetch.side_effect = lambda url, file: file.write_bytes(b"corrupt")
        with self.assertRaisesRegex(setup.Blocked, "Checksum"):
            setup.install(pkg, self.tools, "arm64", False)
        self.assertFalse(list(self.tools.iterdir()))
        dest = self.tools / "dotnet-10.0.405-arm64"
        dest.mkdir()
        (dest / "unrelated").write_text("keep")
        with self.assertRaisesRegex(setup.Blocked, "untouched"):
            setup.install(pkg, self.tools, "arm64", False)
        self.assertEqual((dest / "unrelated").read_text(), "keep")
        self.assertEqual(self.fetch.call_count, 1)

    def test_stop_if_build_fails(self):
        os.environ["FAIL_AT"] = "build"
        with self.assertRaisesRegex(setup.Blocked, "build failed"):
            self.cli()
        self.assertNotIn("dotnet run", self.log.read_text())

    def test_blender_optional_check_install_and_environment(self):
        for name in ("gh", "godot", "codex", "dotnet"):
            self.make_tool(name)
        self.cli("--check", "--blender", expected=1)
        self.assertNotIn("DESAV_BLENDER", self.cli("--env"))
        self.cli()
        self.fetch.assert_not_called()
        self.cli("--blender", "--no-launch")
        self.cli("--blender", "--check")
        self.assertIn("DESAV_BLENDER", self.cli("--env"))
        self.assertEqual(self.fetch.call_count, 1)
        self.assertTrue(self.fetch.call_args.args[0].endswith("blender-4.5.18-macos-arm64.dmg"))
        self.assertEqual([call.args[0] for call in self.image.call_args_list], [
            "/usr/bin/hdiutil", "/usr/bin/codesign", "/usr/bin/codesign", "/usr/sbin/spctl",
            "/usr/bin/ditto", "/usr/bin/hdiutil", "/bin/mv"])

    def test_blender_preserves_configured_and_system_installations(self):
        system = setup.APPS / setup.BLENDER
        system.parent.mkdir(parents=True)
        system.write_bytes(binary("blender"))
        system.chmod(0o700)
        self.assertEqual(setup.installed("blender", self.home), system)
        os.environ["DESAV_BLENDER"] = self.make_tool("blender")
        self.assertEqual(setup.installed("blender", self.home), self.bin / "blender")
        self.fetch.assert_not_called()

    def test_unverified_blender_is_never_installed(self):
        destination = self.home / "Applications/Blender.app"
        for field in ("Stichting Blender Foundation", "TeamIdentifier=68UA947AUU"):
            with patch.object(self, "identity", self.identity.replace(field, "unknown")):
                with self.assertRaisesRegex(setup.Blocked, "publisher"):
                    setup.install_blender(self.home, "x86_64")
            self.assertEqual(self.image.call_args.args[1], "detach")
            self.assertFalse(destination.exists())
        self.assertTrue(self.fetch.call_args.args[0].endswith("blender-4.5.18-macos-x64.dmg"))
        self.reject = True
        with self.assertRaises(subprocess.CalledProcessError):
            setup.install_blender(self.home, "x86_64")
        self.assertEqual(self.image.call_args.args[1], "detach")
        self.assertFalse(destination.exists())
        self.image.reset_mock()
        self.fetch.side_effect = lambda url, file: file.write_bytes(b"corrupt")
        with self.assertRaisesRegex(setup.Blocked, "Checksum"):
            setup.install_blender(self.home, "x86_64")
        self.image.assert_not_called()

    def test_concurrent_blender_bundle_is_preserved(self):
        self.collision = True
        with self.assertRaisesRegex(setup.Blocked, "destination changed"):
            setup.install_blender(self.home, "arm64")
        target = self.home / "Applications/Blender.app"
        self.assertEqual((target / "unrelated").read_text(), "keep")
        with self.assertRaisesRegex(setup.Blocked, "untouched"):
            setup.install_blender(self.home, "arm64")
        self.assertEqual(self.fetch.call_count, 1)


if __name__ == "__main__":
    unittest.main()
