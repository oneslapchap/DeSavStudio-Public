#!/usr/bin/env python3
"""Stage and export the trusted M8 project without installing or publishing it."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "game"
GODOT_APP = Path("/Applications/Godot.app/Contents/MacOS/Godot")
ENGINE = "4.8.stable"
TARGETS = {
    "android-debug": ("Android Debug", "--export-debug", ".apk", "android_debug.apk"),
    "android-store": ("Android Store", "--export-release", ".aab", "android_source.zip"),
    "ios": ("iOS Development", "--export-debug", ".zip", "ios.zip"),
}
MAX_EXPORT_SECONDS = 900
ANDROID_SIGNING = (
    "GODOT_ANDROID_KEYSTORE_RELEASE_PATH",
    "GODOT_ANDROID_KEYSTORE_RELEASE_USER",
    "GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD",
)


class ExportError(Exception):
    pass


def default_templates():
    if sys.platform == "darwin":
        data = Path.home() / "Library/Application Support/Godot"
    else:
        data = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share")) / "godot"
    return data / "export_templates" / ENGINE


def resolve_godot(explicit):
    candidate = explicit or os.environ.get("DESAV_GODOT")
    if candidate is None:
        candidate = str(GODOT_APP) if GODOT_APP.is_file() else shutil.which("godot")
    if candidate is None:
        raise ExportError("Godot is unavailable. Use --godot to select Godot 4.8 Standard.")
    path = Path(candidate).expanduser().resolve()
    if not path.is_file() or not os.access(path, os.X_OK):
        raise ExportError(f"Godot executable is missing or not executable: {path}")
    return path


def argv(godot, target, project, output):
    preset, mode, _, _ = TARGETS[target]
    command = [str(godot), "--headless", "--path", str(project)]
    if target == "android-store":
        command.append("--install-android-build-template")
    return [*command, mode, preset, str(output)]


def validate_destination(target, output):
    suffix = TARGETS[target][2]
    if output.suffix != suffix:
        raise ExportError(f"Output for {target} must end in {suffix}.")
    if output.exists() or output.is_symlink():
        raise ExportError(f"Output already exists: {output}")


def trusted_project():
    return (PROJECT / "project.godot").is_file() and (PROJECT / "export_presets.cfg").is_file()


def version_at(godot):
    result = subprocess.run([str(godot), "--version"], capture_output=True, text=True, timeout=10)
    if result.returncode or not re.fullmatch(r"4\.8\.stable(?:\.official(?:\.[a-f0-9]+)?)?", result.stdout.strip()):
        raise ExportError(f"Godot {ENGINE} Standard is required.")
    return result.stdout.strip()


def android_blockers(target, env):
    blockers = []
    sdk = env.get("ANDROID_HOME") or env.get("ANDROID_SDK_ROOT")
    if sdk is None:
        blockers.append("Android SDK path is missing. Set ANDROID_HOME and use the same SDK in Godot Editor Settings.")
    else:
        sdk = Path(sdk)
        if not (sdk / "platform-tools/adb").is_file():
            blockers.append("Android SDK platform-tools/adb is missing.")
        if not any((sdk / "platforms").glob("android-*/android.jar")):
            blockers.append("An Android SDK platform containing android.jar is required.")
        if not any(
            (directory / "zipalign").is_file() and ((directory / "apksigner").is_file())
            for directory in (sdk / "build-tools").glob("*")
        ):
            blockers.append("Android SDK build-tools with zipalign and apksigner are missing.")

    java = env.get("JAVA_HOME")
    if java is None or any(not (Path(java) / "bin" / tool).is_file() for tool in ("java", "keytool", "javac")):
        blockers.append("Set JAVA_HOME to a complete supported JDK and use the same JDK in Godot Editor Settings.")
    if target == "android-store":
        if any(not env.get(name) for name in ANDROID_SIGNING):
            blockers.append("Android store signing is missing. Set the Godot release keystore path, user and password locally.")
        elif not Path(env[ANDROID_SIGNING[0]]).is_file():
            blockers.append("The Android release keystore file was not found.")
    return blockers


def ios_blockers(env):
    blockers = []
    team_id = env.get("DESAV_IOS_TEAM_ID", "")
    if not re.fullmatch(r"[A-Z0-9]{10}", team_id):
        blockers.append("Set DESAV_IOS_TEAM_ID to the development team's 10-character identifier.")
    if sys.platform != "darwin":
        blockers.append("iOS project export requires macOS and full Xcode.")
    else:
        xcrun = shutil.which("xcrun")
        if xcrun is None or subprocess.run(
            [xcrun, "--sdk", "iphoneos", "--show-sdk-path"], capture_output=True, timeout=10
        ).returncode:
            blockers.append("Select a full Xcode installation with the iPhoneOS SDK; Command Line Tools alone are insufficient.")
    return blockers


def preflight(godot, target, templates):
    version = version_at(godot)
    blockers = []
    required_template = templates / TARGETS[target][3]
    if not required_template.is_file():
        blockers.append(f"Matching export template missing: {required_template}")
    if not trusted_project():
        blockers.append("The trusted Godot project or export presets are missing.")
    if target.startswith("android"):
        blockers.extend(android_blockers(target, os.environ))
    else:
        blockers.extend(ios_blockers(os.environ))
    if blockers:
        raise ExportError("\n".join(blockers))
    return version


def copy_project(destination):
    excluded = {".godot", ".git", ".DS_Store", "export_credentials.cfg"}
    # Ignore build caches and local GameFactory files. Do not copy external symlink targets.
    for source in sorted(PROJECT.rglob("*")):
        relative = source.relative_to(PROJECT)
        if excluded.intersection(relative.parts):
            continue
        if source.is_symlink():
            raise ExportError(f"Refusing a symlink in the export project: {relative}")
        if source.is_dir():
            (destination / relative).mkdir(parents=True, exist_ok=True)
        elif source.is_file():
            target = destination / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)


def stage_team_id(project, team_id):
    path = project / "export_presets.cfg"
    text = path.read_text(encoding="utf-8")
    # Only the known empty team field in the checked-in development preset is replaceable.
    placeholder = 'application/app_store_team_id=""'
    if text.count(placeholder) != 1:
        raise ExportError("Expected one empty team identifier in the trusted iOS export preset.")
    path.write_text(text.replace(placeholder, f'application/app_store_team_id="{team_id}"'), encoding="utf-8")


def export(godot, target, output):
    with tempfile.TemporaryDirectory(prefix="desav-mobile-") as directory:
        root = Path(directory)
        project = root / "game"
        project.mkdir()
        copy_project(project)
        if target == "ios":
            stage_team_id(project, os.environ["DESAV_IOS_TEAM_ID"])
        artifact = root / output.name
        command = argv(godot, target, project, artifact)
        # Keep raw engine and signing diagnostics out of console and committed files.
        with subprocess.Popen(command, cwd=project, stdin=subprocess.DEVNULL,
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                              start_new_session=True) as process:
            try:
                status = process.wait(MAX_EXPORT_SECONDS)
            except (subprocess.TimeoutExpired, KeyboardInterrupt):
                if process.poll() is None:
                    try:
                        os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                process.wait()
                raise ExportError("Godot export stopped before completion.") from None
        if status != 0 or not artifact.is_file() or artifact.stat().st_size == 0:
            raise ExportError(f"Godot did not create an export (exit {status}). No output was written.")
        output.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(prefix=".desav-export-", dir=output.parent) as staged:
            with artifact.open("rb") as source:
                shutil.copyfileobj(source, staged)
            staged.flush()
            # Publish atomically and fail if another process created the destination.
            os.link(staged.name, output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=TARGETS)
    parser.add_argument("output", type=Path)
    parser.add_argument("--godot", help="Path to the installed Godot 4.8 Standard executable.")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--dry-run", action="store_true", help="Print command shape without invoking any tool.")
    mode.add_argument("--check", action="store_true", help="Check toolchain only.")
    mode.add_argument("--export", action="store_true", help="Create a local build artifact only.")
    args = parser.parse_args()
    output = Path(os.path.abspath(os.path.expanduser(args.output)))
    try:
        validate_destination(args.target, output)
        if args.dry_run:
            godot = args.godot or os.environ.get("DESAV_GODOT") or str(GODOT_APP if sys.platform == "darwin" else "godot")
            print(json.dumps({"argv": argv(godot, args.target, "<disposable-project>", output), "executed": False}, indent=2))
            return 0
        godot = resolve_godot(args.godot)
        version = preflight(godot, args.target, default_templates())
        if args.check:
            print(f"Preflight passed for {args.target} with {version}. No build was run.")
            return 0
        export(godot, args.target, output)
        print(f"Exported local artifact: {output}")
        return 0
    except (ExportError, OSError, subprocess.SubprocessError) as error:
        print(f"Mobile export blocked: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
