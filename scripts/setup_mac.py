#!/usr/bin/env python3
"""Set up DeSav Studio on macOS and start the local dashboard."""
import argparse
import hashlib
import os
from pathlib import Path
import platform
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
from typing import NamedTuple


ROOT = Path(__file__).resolve().parents[1]
APPS = Path("/Applications")
EXTRA_BINS = (Path("/opt/homebrew/bin"), Path("/usr/local/bin"), Path("/usr/local/share/dotnet"))
SETTINGS = {
    "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1",
    "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true", "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
    "GH_NO_UPDATE_NOTIFIER": "1", "GH_NO_EXTENSION_UPDATE_NOTIFIER": "1",
}
OVERRIDES = {"godot": "DESAV_GODOT", "codex": "DESAV_CODEX", "blender": "DESAV_BLENDER"}
BLENDER = "Blender.app/Contents/MacOS/Blender"


class Blocked(Exception):
    pass


class Package(NamedTuple):
    name: str
    version: str
    url: str
    digest: str
    executable: str


def blender_package(arch):
    cpu, checksum = {
        "arm64": ("arm64", "b3d17097e7ae8550183897d4a7455cabb96cfb4dfe9c377d7a9085d23c6cf507"),
        "x86_64": ("x64", "3a63826aa6611f00cfbd1dd6d5861af3c59559a45a7c233c53777b10924dee35"),
    }[arch]
    return Package("blender", "4.5.18",
                   f"https://download.blender.org/release/Blender4.5/blender-4.5.18-macos-{cpu}.dmg",
                   checksum, BLENDER)


def packages(arch):
    # Fixed release URLs and publisher checksums, with sources in SETUP.md.
    if arch not in ("arm64", "x86_64"):
        raise Blocked("Use an Apple silicon or Intel Mac.")
    arm = arch == "arm64"
    net = "arm64" if arm else "x64"
    gh = "arm64" if arm else "amd64"
    codex = "codex-" + ("aarch64" if arm else "x86_64") + "-apple-darwin"
    return [
        Package("dotnet", "10.0.405",
                f"https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-osx-{net}.tar.gz",
                "4930fde3d05c805ea811953d18fdad639dc5b06d865a24a5cbfa19552ec136b5cd30795d73c9cac5df4ec7e3f8c9236df154d2edb3ee3adbee0156f674cf4543" if arm else
                "7bfabbb3225bf94932bbc22e2bd736b4198c4411845de25e0f20c890acc018d3748932e243110a378d328e4fef46869e484d74078b180fbf596f5ded22db77e5",
                "dotnet"),
        Package("godot", "4.8",
                f"https://github.com/godotengine/godot-builds/releases/download/4.8-stable/Godot_v4.8-stable_macos.{arch}.zip",
                "dfeed8673bc0795672fd895cec7ec0b0a7fe11185b1bff75cfe9883af6f1868a" if arm else
                "257f25b6b488a922db01ada7bb417284d77b8655cde27bb7f52a2835db39fdde",
                "Godot.app/Contents/MacOS/Godot"),
        Package("gh", "2.108.0",
                f"https://github.com/cli/cli/releases/download/v2.108.0/gh_2.108.0_macOS_{gh}.zip",
                "1d64e18a3b08c9c22109179b4c7e71efee59851afdcf36a67f0dbedbb77dc509" if arm else
                "6cbee34b495083414c5d24539741b1cd0628ac96f8ee1007ca205f1a4a3f50c4",
                f"gh_2.108.0_macOS_{gh}/bin/gh"),
        Package("codex", "0.180.0",
                f"https://github.com/openai/codex/releases/download/rust-v0.180.0/{codex}.tar.gz",
                "831d567bcae971710c6f8ea876dc25c386d25b1f4c9149fad421e506ab5ade8a" if arm else
                "5254d568880ea6a8d255db68bd43d8e31e92a99e8b48514e23c5f3229a8beb9b",
                codex),
    ]


def probe(command):
    # CLI status text may contain account details. Never echo it or persist it.
    try:
        result = subprocess.run(command, cwd=ROOT, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True, timeout=15)
        return result.returncode == 0, result.stdout.strip()
    except (OSError, UnicodeError, subprocess.SubprocessError):
        return False, ""


def usable(name, path):
    if not path.is_absolute() or not path.is_file() or not os.access(path, os.X_OK):
        return False
    ok, output = probe([path, "--version"])
    if not ok:
        return False
    if name == "godot":
        return bool(re.fullmatch(r"4\.8\.stable(?:\.official(?:\.[a-f0-9]+)?)?", output))
    if name == "dotnet":
        return bool(re.search(r"^10\.0\.\d+$", output, re.MULTILINE))
    if name == "blender":
        return bool(re.search(r"^Blender \d+\.\d+", output, re.MULTILINE))
    return bool(output)


def installed(name, home):
    var = OVERRIDES.get(name)
    if var and var in os.environ:
        path = Path(os.environ[var]).expanduser()
        if usable(name, path):
            return path
        raise Blocked(f"Check {var} or unset it to use automatic setup.")
    candidates = []
    if name == "dotnet" and os.environ.get("DOTNET_ROOT"):
        candidates.append(Path(os.environ["DOTNET_ROOT"]) / "dotnet")
    if name == "godot":
        candidates.extend(app / "Godot.app/Contents/MacOS/Godot" for app in (APPS, home / "Applications"))
    if name == "blender":
        candidates.extend(app / BLENDER for app in (APPS, home / "Applications"))
    if name == "codex":
        candidates.append(home / ".local/bin/codex")
    candidates.extend(Path(folder) / name for folder in os.environ.get("PATH", "").split(os.pathsep))
    candidates.extend(folder / name for folder in (*EXTRA_BINS, home / ".dotnet", home / ".local/bin"))
    return next((path for path in dict.fromkeys(candidates) if usable(name, path)), None)


def fetch(url, archive):
    # macOS curl uses the system trust store. Ignore curlrc and allow HTTPS redirects only.
    subprocess.run(["/usr/bin/curl", "-q", "--fail", "--location", "--proto", "=https",
                    "--proto-redir", "=https", "--connect-timeout", "20", "--max-time", "1200",
                    "--retry", "2", "--progress-bar", "--output", archive, url],
                   check=True, stdin=subprocess.DEVNULL)


def verified_download(pkg, archive):
    fetch(pkg.url, archive)
    checksum = hashlib.sha512() if len(pkg.digest) == 128 else hashlib.sha256()
    with archive.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(block)
    if checksum.hexdigest() != pkg.digest:
        raise Blocked(f"Checksum mismatch for {pkg.name}. Discarded the download.")


def image_command(*args):
    return subprocess.run(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, text=True, check=True).stdout


def copy_blender(image, destination):
    # Never recursively clean up a mount point, even when detach fails.
    mount = Path(tempfile.mkdtemp(prefix="desav-blender-image-"))
    attached = False
    try:
        image_command("/usr/bin/hdiutil", "attach", "-nobrowse", "-readonly", "-mountpoint", mount, image)
        attached = True
        app = mount / "Blender.app"
        image_command("/usr/bin/codesign", "--verify", "--deep", "--strict", app)
        identity = image_command("/usr/bin/codesign", "-dv", "--verbose=3", app).splitlines()
        if ("TeamIdentifier=68UA947AUU" not in identity or
                "Authority=Developer ID Application: Stichting Blender Foundation (68UA947AUU)" not in identity):
            raise Blocked("Blender publisher verification failed. Setup did not install the application.")
        image_command("/usr/sbin/spctl", "--assess", "-vv", "--type", "execute", app)
        image_command("/usr/bin/ditto", app, destination)
    finally:
        if attached or mount.is_mount():
            try:
                image_command("/usr/bin/hdiutil", "detach", mount)
            except (OSError, subprocess.SubprocessError):
                raise Blocked(f"Eject the Blender image at {mount} before retrying setup.") from None
        if mount.exists():
            mount.rmdir()


def install_blender(home, arch):
    apps = home / "Applications"
    target = apps / "Blender.app"
    if apps.is_symlink() or target.is_symlink() or target.exists():
        raise Blocked(f"Review {target}. Setup left the existing path untouched.")
    pkg = blender_package(arch)
    print(f"Installing Blender {pkg.version} LTS for this user…", flush=True)
    apps.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".desav-blender-", dir=apps) as staging:
        image = Path(staging) / "verified.dmg"
        stage = Path(staging) / "Blender.app"
        verified_download(pkg, image)
        copy_blender(image, stage)
        if not usable(pkg.name, Path(staging) / pkg.executable):
            raise Blocked("The signed Blender app could not run. Check macOS compatibility.")
        # Move into the parent to avoid nesting our app in a concurrently created bundle.
        image_command("/bin/mv", "-n", stage, apps)
        if stage.exists() or not (apps / pkg.executable).is_file():
            raise Blocked("The Blender destination changed. Setup left the existing app untouched.")
    return apps / pkg.executable


def install(pkg, root, arch, check):
    target = root / f"{pkg.name}-{pkg.version}-{arch}"
    marker = ".desav-source"
    entry = Path("bin") / pkg.name
    if root.is_symlink() or root.parent.is_symlink() or target.is_symlink():
        raise Blocked(f"Check the symbolic link in the installation path for {pkg.name}.")
    if target.exists():
        stamp = target / marker
        if stamp.is_file() and stamp.read_text() == pkg.digest and usable(pkg.name, target / entry):
            return target / entry
        raise Blocked(f"Review the existing folder {target}. Setup left it untouched.")
    if check:
        raise Blocked(f"Missing {pkg.name} {pkg.version}.")
    print(f"Installing {pkg.name} {pkg.version} for this user…", flush=True)
    root.mkdir(mode=0o700, parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".install-", dir=root) as work:
        archive = Path(work) / "download"
        verified_download(pkg, archive)
        # macOS bsdtar understands both tar.gz and ZIP. Unpack only verified
        # publisher bytes in a fresh directory, preserving executable bits.
        stage = Path(work) / "package"
        stage.mkdir()
        subprocess.run(["/usr/bin/tar", "-xf", archive, "-C", stage], stdin=subprocess.DEVNULL, check=True)
        executable = stage / pkg.executable
        if not usable(pkg.name, executable):
            raise Blocked(f"The verified {pkg.name} package could not run. Check macOS compatibility.")
        (stage / "bin").mkdir(exist_ok=True)
        (stage / entry).symlink_to(Path("..") / pkg.executable)
        (stage / marker).write_text(pkg.digest)
        if target.exists() or target.is_symlink():
            raise Blocked(f"The destination for {pkg.name} changed. Run setup again.")
        stage.rename(target)
    return target / entry


def configure(tools, emit):
    settings = dict(SETTINGS)
    for name, key in OVERRIDES.items():
        if name in tools:
            settings[key] = str(tools[name])
    if "dotnet" in tools:
        settings["DOTNET_ROOT"] = str(tools["dotnet"].resolve().parent)
    bins = os.pathsep.join(dict.fromkeys(str(path.parent) for path in tools.values()))
    if emit:
        # --env writes only shell-quoted assignments. Never dump existing
        # environment variables, credentials or command diagnostics.
        for key, value in settings.items():
            print(f"export {key}={shlex.quote(value)}")
        print(f'export PATH={shlex.quote(bins)}:"$PATH"')
    else:
        os.environ.update(settings)
        os.environ["PATH"] = bins + os.pathsep + os.environ.get("PATH", "")


def accounts(tools, login):
    for name, label, check, authorize in (
        ("gh", "GitHub", ["auth", "status", "--hostname", "github.com"],
         ["auth", "login", "--hostname", "github.com", "--web", "--git-protocol", "https"]),
        ("codex", "ChatGPT", ["login", "status"], ["login"]),
    ):
        if name not in tools:
            continue
        command = tools[name]
        ok, output = probe([command, *check])
        if login and not ok and "not logged" in output.lower():
            print(f"Follow the {label} sign-in instructions in this terminal.", flush=True)
            subprocess.run([command, *authorize], cwd=ROOT)
            ok, output = probe([command, *check])
        if ok and (name == "gh" or "Logged in using ChatGPT" in output):
            print(f"{label} sign-in found.")
        elif login or ok:
            print(f"Check {label} sign-in with {name} {' '.join(check)}. Local play remains available.")
        else:
            print(f"To connect {label}, rerun this launcher with --login.")


def main(args=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Report available tools without installing or building.")
    mode.add_argument("--env", action="store_true", help="Print exports for the calling shell without installing.")
    mode.add_argument("--no-launch", action="store_true", help="Prepare and build without starting the dashboard.")
    parser.add_argument("--login", action="store_true", help="Offer browser login for missing GitHub and ChatGPT sessions.")
    parser.add_argument("--targets", action="store_true", help="Prepare Web, Windows, Linux and macOS exports without mobile SDKs.")
    parser.add_argument("--mobile", action="store_true", help="Also prepare mobile export tools, or check them with --check.")
    parser.add_argument("--blender", action="store_true", help="Add Blender 4.5 LTS when missing, or check it with --check.")
    parser.add_argument("--production", action="store_true", help="Add local graphics, audio, browser and import tools, including Blender.")
    options = parser.parse_args(args)
    if options.production:
        options.blender = True
    if options.login and (options.check or options.env) or (options.mobile or options.targets) and options.env:
        parser.error("Use --login during setup and --mobile or --targets during setup or --check.")
    if sys.platform != "darwin" or not (ROOT / "DeSavStudio.slnx").is_file():
        raise Blocked("Run this command inside the DeSav Studio checkout on macOS.")
    home = Path.home()
    if not home.is_absolute() or not home.is_dir():
        raise Blocked("Run setup with a local home directory.")
    arch = platform.machine()
    root = home / "Library/Application Support/DeSav Studio/tools"
    os.environ.update(SETTINGS)
    tools = {}
    check = options.check or options.env
    for package in packages(arch):
        try:
            path = installed(package.name, home) or install(package, root, arch, check)
            tools[package.name] = path
            if not options.env:
                print(f"Found {package.name} at {path}.")
        except Blocked as error:
            print(error, file=sys.stderr)
        except (OSError, UnicodeError, subprocess.SubprocessError):
            print(f"Cannot prepare {package.name}. Check network access, permissions and disk space.", file=sys.stderr)
    complete = len(tools) == 4
    try:
        blender = installed("blender", home)
        if options.blender and not blender:
            if check:
                raise Blocked("Blender is missing. Run setup with --blender to install it.")
            blender = install_blender(home, arch)
        if blender:
            tools["blender"] = blender
            if not options.env:
                print(f"Found Blender at {blender}.")
    except Blocked as error:
        print(error, file=sys.stderr)
        if options.blender:
            complete = False
    except (OSError, UnicodeError, subprocess.SubprocessError):
        print("Blender setup failed. Check disk access, the download and macOS security settings.", file=sys.stderr)
        if options.blender:
            complete = False
    if options.env:
        if complete:
            configure(tools, True)
        return 0 if complete else 1
    configure(tools, False)
    git = shutil.which("git")
    if not git or not probe([git, "--version"])[0]:
        print("Git is missing. Run xcode-select --install for Apple Command Line Tools.", file=sys.stderr)
        complete = False
    accounts(tools, options.login)
    if options.mobile or options.targets:
        scope = [] if options.mobile else ["--targets"]
        result = subprocess.run([sys.executable, "-I", "-B", ROOT / "scripts/mobile/setup.py",
                                 "--check" if options.check else "--install", *scope], cwd=ROOT)
        if result.returncode:
            print("Finish export setup when ready. The dashboard can still run locally.", file=sys.stderr)
            complete = False
    if options.production:
        result = subprocess.run([sys.executable, "-I", "-B", ROOT / "scripts/toolchain/setup.py",
                                 "--check" if options.check else "--install"], cwd=ROOT)
        if result.returncode:
            print("Finish local production dependencies using scripts/SETUP.md.", file=sys.stderr)
            complete = False
    if options.check:
        return 0 if complete else 1
    if "dotnet" not in tools or "godot" not in tools:
        raise Blocked("Install the .NET 10 SDK and Godot 4.8 Standard, then retry.")
    dotnet = tools["dotnet"]
    for command in (["restore", "-m:1"], ["build", "-m:1", "--disable-build-servers", "--no-restore"]):
        result = subprocess.run([dotnet, *command], cwd=ROOT)
        if result.returncode:
            raise Blocked(f"Studio {command[0]} failed. Fix the issue above and rerun setup.")
    if options.no_launch:
        return 0 if complete else 1
    port = os.environ.get("DESAV_PORT", "5067")
    if not re.fullmatch(r"[0-9]{4,5}", port) or not 1024 <= int(port) <= 65535:
        raise Blocked("Set DESAV_PORT to a number between 1024 and 65535.")
    print(f"Starting DeSav Studio on http://127.0.0.1:{port} — stop with Control-C.", flush=True)
    return subprocess.call([dotnet, "run", "--no-build", "--project", "src/GameFactory.Web"], cwd=ROOT)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Blocked as failure:
        print(failure, file=sys.stderr)
        raise SystemExit(1)
    except KeyboardInterrupt:
        raise SystemExit(130)
