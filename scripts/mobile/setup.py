#!/usr/bin/env python3
"""Check or add the pinned DeSav Studio playtest dependencies on macOS."""
import argparse
import hashlib
from http.client import HTTPException
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from urllib.request import urlopen
import zipfile


URL = ("https://github.com/godotengine/godot-builds/releases/download/4.8-stable/"
       "Godot_v4.8-stable_export_templates.tpz")
ARCHIVE_SHA = "b8469c093e25fab3b78c8e3e12474cd962550116ba363eac7bb83adc9c730c78"
TEMPLATES = {
    "android_debug.apk": "1814b37b1cb96da6ea6215fefeba2fe48c352f6c1c1a082493dc2bd2031cb023",
    "android_source.zip": "2080fcfd2ce973b4bf3553caf114ee4b5be013983cd82ca3ddd89a9d09305be1",
    "ios.zip": "03c70ecf0ae27885ca93ce942e74dd4c0d5f7354370f7fa2152ba68c24174d1e",
    "linux_release.x86_64": "b82e14a8372e07ac58abf333459175bbe2c156e2c66258390dcc7adb4900a535",
    "web_nothreads_release.zip": "db4f4b1b66353f7e33e0f190dc2e608e50970a1995e8ad9628e8d2852e57105a",
    "windows_release_x86_64.exe": "582330ed96d4981bc408e6db5cf2c46033c5e46c43254f229a6ab1ee1711f9eb",
    "macos.zip": "f96640cbbf5c126cd32f021459a08635e184aa04a7d98aabf10cbaec97946197",
}
# Package names also encode the installation directory under the SDK.
PACKAGES = {
    "platform-tools": ("adb",),
    "platforms;android-36": ("android.jar",),
    "build-tools;36.1.0": ("zipalign", "apksigner"),
    "ndk;29.0.14206865": ("ndk-build",),
    "cmake;3.22.1": ("bin/cmake",),
}
GODOT = Path("/Applications/Godot.app/Contents/MacOS/Godot")
XCRUN = Path("/usr/bin/xcrun")
TEMURIN = Path("/Library/Java/JavaVirtualMachines/temurin-17.jdk/Contents/Home")
BUNDLED = Path("/Applications/Android Studio.app/Contents/jbr/Contents/Home")


def executable(path):
    return path.is_absolute() and path.is_file() and os.access(path, os.X_OK)


def tool_environment():
    keys = ("PATH", "HOME", "TMPDIR", "LANG", "LC_ALL", "DEVELOPER_DIR")
    return {key: os.environ[key] for key in keys if key in os.environ}


def probe(command):
    try:
        return subprocess.check_output(command, stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                       env=tool_environment(), timeout=10, text=True).strip()
    except (OSError, UnicodeError, subprocess.SubprocessError):
        return ""


def digest(stream, output=None):
    sha = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        sha.update(block)
        if output is not None:
            output.write(block)
    return sha.hexdigest()


def add_templates(directory, missing):
    print("Downloading the official Godot 4.8 Standard template pack…", flush=True)
    with tempfile.TemporaryFile() as pack:
        with urlopen(URL, timeout=90) as response:
            if digest(response, pack) != ARCHIVE_SHA:
                raise ValueError("The template pack failed its SHA-256 check.")
        directory.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(pack) as archive, tempfile.TemporaryDirectory(dir=directory) as stage:
            # Use only the exact pinned members. Verify every addition before publishing any.
            for name in missing:
                with archive.open("templates/" + name) as source, (Path(stage) / name).open("xb") as file:
                    if digest(source, file) != TEMPLATES[name]:
                        raise ValueError(f"{name} failed its SHA-256 check.")
            for name in missing:
                if name == "linux_release.x86_64":
                    (Path(stage) / name).chmod(0o755)
                os.link(Path(stage) / name, directory / name)  # Atomic, never replaces another file.
                print(f"Added {name}.")


def safe_directory(root, directory):
    for part in directory.relative_to(root).parts:
        root = root / part
        if root.is_symlink() or (root.exists() and not root.is_dir()):
            return False
    return True


def templates(home, install, desktop=False):
    directory = home / "Library/Application Support/Godot/export_templates/4.8.stable"
    if not safe_directory(home, directory):
        print("Check the Godot templates directory. Setup cannot install through a file or symbolic link.")
        return False
    missing = []
    valid = True
    for name, expected in TEMPLATES.items():
        if desktop and name.startswith(("android_", "ios.")):
            continue
        path = directory / name
        if not path.is_symlink():
            if not path.exists():
                missing.append(name)
                continue
            if path.is_file():
                with path.open("rb") as file:
                    if digest(file) == expected:
                        continue
        print(f"Check {name} in {directory}. The existing entry is unexpected and was left untouched.")
        valid = False
    if missing:
        print("Missing Godot templates — " + ", ".join(missing))
        if not install:
            return False
        add_templates(directory, missing)
    if valid:
        print("Godot 4.8 templates verified.")
    return valid


def java_home():
    choices = [Path(os.environ["JAVA_HOME"])] if "JAVA_HOME" in os.environ else [TEMURIN, BUNDLED]
    for home in choices:
        if not all(executable(home / "bin" / tool) for tool in ("java", "javac", "keytool")):
            continue
        if home.resolve() == BUNDLED.resolve():
            return home
        release = home / "release"
        if release.is_file() and re.search(r'^JAVA_VERSION="17[."]', release.read_text(), re.MULTILINE):
            return home
    return None


def complete(directory, files):
    return all((directory / f).is_file() if f == "android.jar" else executable(directory / f) for f in files)


def android(home, install):
    sdk = Path(os.environ.get("ANDROID_HOME", os.environ.get("ANDROID_SDK_ROOT", home / "Library/Android/sdk")))
    if not sdk.is_absolute():
        print("Set ANDROID_HOME to the absolute path of your Android SDK.")
        return False
    manager = sdk / "cmdline-tools/latest/bin/sdkmanager"
    jdk = java_home()
    if not executable(manager):
        print("Open Android Studio → Tools → SDK Manager and install Android SDK Command-line Tools (latest).")
    if not jdk:
        print("Set JAVA_HOME to a complete JDK 17 or use the bundled Android Studio runtime.")
    ready = executable(manager) and jdk is not None
    missing = []
    for package, files in PACKAGES.items():
        directory = sdk.joinpath(*package.split(";"))
        if complete(directory, files):
            continue
        if directory.exists() or not safe_directory(sdk, directory):
            print(f"Repair the incomplete {package} package in Android Studio. Setup left it untouched.")
            ready = False
        else:
            missing.append(package)
    if missing:
        print("Missing Android packages — " + ", ".join(missing), flush=True)
        if not install or not jdk or not executable(manager):
            return False
        env = tool_environment()
        env.update(JAVA_HOME=str(jdk), ANDROID_HOME=str(sdk), ANDROID_SDK_ROOT=str(sdk))
        result = subprocess.run([manager, f"--sdk_root={sdk}", "--install", *missing], env=env,
                                stdin=subprocess.DEVNULL, timeout=3600)
        if result.returncode or any(not complete(sdk.joinpath(*p.split(";")), PACKAGES[p]) for p in missing):
            print("SDK installation incomplete. Review any license prompts yourself in Android Studio and retry.")
            return False
    if ready:
        print("Android SDK and Java tools found.")
    return ready


def main(args=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--check", action="store_true", help="Report missing tools without installing anything.")
    mode.add_argument("--install", action="store_true", help="Download and add only missing templates and Android packages.")
    parser.add_argument("--targets", action="store_true", help="Only prepare Web, Windows, Linux and macOS templates.")
    options = parser.parse_args(args)
    home = Path.home()
    if sys.platform != "darwin" or not home.is_absolute() or not home.is_dir():
        print("Run setup on a Mac with a local home directory.")
        return 1
    godot = Path(os.environ["DESAV_GODOT"]) if "DESAV_GODOT" in os.environ else (
        GODOT if GODOT.is_file() else Path(shutil.which("godot") or ""))
    version = probe([godot, "--version"]) if executable(godot) else ""
    engine = bool(re.fullmatch(r"4\.8\.stable(?:\.official(?:\.[a-f0-9]+)?)?", version))
    print("Godot 4.8 Standard found." if engine else "Install Godot 4.8 Standard or set DESAV_GODOT to its executable.")
    ready = engine
    if not options.targets:
        xcode = probe([XCRUN, "--sdk", "iphoneos", "--show-sdk-path"])
        print("iPhoneOS SDK found." if xcode else
              "Open full Xcode to review its license and finish setup. Select Xcode with the iPhoneOS SDK.")
        ready = ready and bool(xcode)
    for check in ((templates,) if options.targets else (templates, android)):
        try:
            extra = (options.targets,) if check is templates else ()
            if not check(home, options.install, *extra):
                ready = False
        except ValueError as error:
            print(error)
            ready = False
        except (OSError, HTTPException, KeyError, zipfile.BadZipFile, subprocess.SubprocessError):
            print(f"Could not finish {check.__name__} setup. Check access, disk space and downloads, then retry.")
            ready = False
    if not ready and options.check:
        print("Run with --install --targets to add Web and desktop templates." if options.targets else
              "Run with --install to add missing templates and Android packages.")
    return 0 if ready else 1


if __name__ == "__main__":
    raise SystemExit(main())
