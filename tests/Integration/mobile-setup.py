#!/usr/bin/env python3
"""Exercise the setup CLI with a temporary home, fake programs and a tiny in-memory pack."""
import contextlib
import hashlib
import importlib.util
import io
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile


sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("mobile_setup", ROOT / "scripts/mobile/setup.py")
setup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(setup)


class PinnedFiles(unittest.TestCase):
    def test_hashes_match_the_exporters(self):
        repository = ROOT / "src/GameFactory.Repositories"
        sources = (repository / "MobilePlaytestExporter.cs").read_text() + (repository / "PlaytestExporter.cs").read_text()
        names = {"android_debug.apk": "AndroidSha", "android_source.zip": "BundleSha",
                 "ios.zip": "IosSha", "macos.zip": "TemplateSha"}
        portable = (repository / "PortablePlaytestExporter.cs").read_text()
        additions = {"linux_release.x86_64", "windows_release_x86_64.exe", "web_nothreads_release.zip"}
        self.assertEqual(names.keys() | additions, setup.TEMPLATES.keys())
        for filename in additions:
            self.assertIn(f'"{filename}"', portable)
            self.assertIn(f'"{setup.TEMPLATES[filename]}"', portable)
        for filename, constant in names.items():
            self.assertIn(f'{constant} = "{setup.TEMPLATES[filename]}"', sources)


def tool(path, command="exit 0"):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("#!/bin/sh\nset -eu\n" + command + "\n")
    path.chmod(0o700)


class SetupTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="setup fixture ")
        self.addCleanup(temp.cleanup)
        home = self.home = Path(temp.name)
        self.sdk = home / "Library/Android/sdk"
        self.manager = self.sdk / "cmdline-tools/latest/bin/sdkmanager"
        self.directory = home / "Library/Application Support/Godot/export_templates/4.8.stable"
        self.log = home / "manager.log"
        self.jdk = home / "fake JDK"
        for name in ("javac", "java", "keytool"):
            tool(self.jdk / "bin" / name)
        (self.jdk / "release").write_text('JAVA_VERSION="17.0.2"\n')
        tool(home / "godot", 'test "$*" = "--version" && echo 4.8.stable.official.abc123')
        tool(home / "xcrun", 'test "$*" = "--sdk iphoneos --show-sdk-path" && echo "/fake SDK"')
        tool(self.manager, r'''
test "$JAVA_HOME" = "$HOME/fake JDK"
test -z "${DESAV_IOS_TEAM_ID:-}"
if read -r answer; then exit 8; fi
printf '%s\n' "$@" > "$HOME/manager.log"
shift 2
for package in "$@"; do
    case "$package" in
        platform-tools) files='platform-tools/adb' ;;
        'platforms;android-36') files='platforms/android-36/android.jar' ;;
        'build-tools;36.1.0') files='build-tools/36.1.0/zipalign build-tools/36.1.0/apksigner' ;;
        'ndk;29.0.14206865') files='ndk/29.0.14206865/ndk-build' ;;
        'cmake;3.22.1') files='cmake/3.22.1/bin/cmake' ;;
        *) exit 9 ;;
    esac
    for file in $files; do
        file="$ANDROID_HOME/$file"
        mkdir -p "${file%/*}"
        touch "$file"
        chmod +x "$file"
    done
done
''')
        pack = io.BytesIO()
        with zipfile.ZipFile(pack, "w") as archive:
            for name in setup.TEMPLATES:
                archive.writestr("templates/" + name, name)
            archive.writestr("templates/unused", b"unrelated")
        data = pack.getvalue()
        self.download = self.apply(patch.object(setup, "urlopen", side_effect=lambda *a, **k: io.BytesIO(data)))
        self.apply(patch.multiple(setup, TEMURIN=self.jdk, BUNDLED=home / "absent", XCRUN=home / "xcrun",
                                  ARCHIVE_SHA=hashlib.sha256(data).hexdigest(),
                                  TEMPLATES={k: hashlib.sha256(k.encode()).hexdigest() for k in setup.TEMPLATES}))
        self.apply(patch.dict(os.environ, {"HOME": str(home), "PATH": "/usr/bin:/bin",
                                           "DESAV_GODOT": str(home / "godot"), "DESAV_IOS_TEAM_ID": "unused"}, clear=True))
        self.apply(patch.object(sys, "platform", "darwin"))

    def apply(self, change):
        result = change.start()
        self.addCleanup(change.stop)
        return result

    def cli(self, option, expected):
        with contextlib.redirect_stdout(io.StringIO()) as output:
            result = setup.main([option])
        self.assertEqual(expected, result, output.getvalue())
        return output.getvalue()

    def test_check_is_read_only_and_install_requires_explicit_choice(self):
        for args in ([], ["--ins"], ["--check", "--install"]):
            with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                setup.main(args)
        result = self.cli("--check", 1)
        self.assertIn("ndk;29.0.14206865", result)
        self.assertIn("android_source.zip", result)
        self.assertFalse(self.directory.exists() or self.log.exists())
        self.download.assert_not_called()

    def test_desktop_skips_mobile_sdks(self):
        (self.home / "xcrun").unlink()
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(setup.main(["--targets", "--check"]), 1)
            self.assertEqual(setup.main(["--targets", "--install"]), 0)
            self.assertEqual(setup.main(["--targets", "--check"]), 0)
        self.assertEqual({p.name for p in self.directory.iterdir()},
                         {"linux_release.x86_64", "windows_release_x86_64.exe", "web_nothreads_release.zip", "macos.zip"})
        self.assertTrue(os.access(self.directory / "linux_release.x86_64", os.X_OK))
        self.assertFalse(self.log.exists())
        self.download.assert_called_once()

    def test_add_only_missing_and_retry(self):
        self.directory.mkdir(parents=True)
        existing = self.directory / "ios.zip"
        existing.write_text(existing.name)
        inode = existing.stat().st_ino
        tool(self.sdk / "platform-tools/adb")
        self.cli("--install", 0)
        self.assertEqual(existing.stat().st_ino, inode)
        self.assertEqual(set(p.name for p in self.directory.iterdir()), set(setup.TEMPLATES))
        self.assertEqual(self.log.read_text().splitlines(), [
            f"--sdk_root={self.sdk}", "--install", "platforms;android-36",
            "build-tools;36.1.0", "ndk;29.0.14206865", "cmake;3.22.1"])
        self.log.unlink()
        self.cli("--install", 0)
        self.cli("--check", 0)
        self.download.assert_called_once_with(setup.URL, timeout=90)
        self.assertFalse(self.log.exists())

    def test_corrupt_pack_or_member_never_publishes_files(self):
        self.manager.unlink()
        with patch.object(setup, "ARCHIVE_SHA", "0" * 64):
            self.assertIn("SHA-256", self.cli("--install", 1))
        setup.TEMPLATES["macos.zip"] = "0" * 64
        self.assertIn("macos.zip failed", self.cli("--install", 1))
        self.assertFalse(any(self.directory.glob("*")))
        self.assertFalse(self.log.exists())

    def test_partial_or_mismatched_paths_are_preserved(self):
        self.directory.mkdir(parents=True)
        original = self.directory / "ios.zip"
        original.write_text("custom")
        (self.directory / "macos.zip").symlink_to(original)
        tool(self.sdk / "build-tools/36.1.0/zipalign")
        result = self.cli("--install", 1)
        self.assertIn("left untouched", result)
        self.assertIn("Repair the incomplete", result)
        self.assertNotIn("build-tools", self.log.read_text())
        self.assertEqual(original.read_text(), "custom")
        self.assertTrue((self.directory / "macos.zip").is_symlink())

    def test_missing_tools_and_unsuccessful_install(self):
        (self.home / "xcrun").unlink()
        os.environ["JAVA_HOME"] = ""
        result = self.cli("--install", 1)
        self.assertIn("Open full Xcode", result)
        self.assertIn("JAVA_HOME", result)
        self.assertFalse(self.log.exists())
        del os.environ["JAVA_HOME"]
        tool(self.manager)  # Simulate sdkmanager declining to install despite exiting zero.
        self.assertIn("license prompts", self.cli("--install", 1))
        self.manager.unlink()
        self.assertIn("Command-line Tools", self.cli("--check", 1))

    def test_refuses_linked_destination_and_allows_bundled_runtime(self):
        outside = self.home / "other"
        outside.mkdir()
        self.directory.parent.mkdir(parents=True)
        self.directory.symlink_to(outside)
        (self.jdk / "release").write_text('JAVA_VERSION="21"')
        self.assertIn("JAVA_HOME", self.cli("--check", 1))
        with patch.object(setup, "BUNDLED", self.jdk):
            self.assertIn("symbolic link", self.cli("--install", 1))
        self.assertTrue(self.log.exists())
        self.assertFalse(any(outside.iterdir()))
        self.download.assert_not_called()


if __name__ == "__main__":
    unittest.main()
