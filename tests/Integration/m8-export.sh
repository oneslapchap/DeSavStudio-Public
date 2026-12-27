#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
PYTHONDONTWRITEBYTECODE=1 python3 - <<'PY'
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from unittest.mock import patch

script = Path("scripts/mobile/export.py").resolve()
spec = importlib.util.spec_from_file_location("mobile_export", script)
mobile = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mobile)


def require(condition, label):
    if not condition:
        raise AssertionError(label)


with tempfile.TemporaryDirectory(prefix="desav-export-test-") as directory:
    work = Path(directory)
    executable = work / "fake Godot"
    executable.write_text(
        f"#!{sys.executable}\n"
        "import json, pathlib, sys\n"
        "args = sys.argv[1:]\n"
        "if args == ['--version']:\n"
        "    print('4.8.stable.official.1abc')\n"
        "else:\n"
        "    project = pathlib.Path(args[args.index('--path') + 1])\n"
        "    assert not (project / '.godot').exists()\n"
        "    assert not (project / 'export_credentials.cfg').exists()\n"
        "    pathlib.Path(args[-1]).write_text(json.dumps({"
        "'args': args[:-1], 'preset': (project / 'export_presets.cfg').read_text()}))\n",
        encoding="utf-8",
    )
    executable.chmod(0o700)

    expected = [
        ("android-debug", ".apk", "--export-debug", "Android Debug"),
        ("android-store", ".aab", "--export-release", "Android Store"),
        ("ios", ".zip", "--export-debug", "iOS Development"),
    ]
    for target, suffix, flag, preset in expected:
        output = work / f"export output{suffix}"
        pending = subprocess.run(
            [sys.executable, str(script), target, str(output), "--dry-run", "--godot", "/nonexistent/fake"],
            capture_output=True, text=True, check=True,
        )
        dry_run = json.loads(pending.stdout)
        require(not dry_run["executed"] and not output.exists(), "dry run did not execute")
        require(dry_run["argv"][-3:] == [flag, preset, str(output)], "exact preset and output arguments")
        require(("--install-android-build-template" in dry_run["argv"]) == (target == "android-store"),
                "Gradle template flag confined to store build")

    source = work / "source"
    source.mkdir()
    (source / "project.godot").write_text("config_version=5", encoding="utf-8")
    presets = source / "export_presets.cfg"
    presets.write_text('application/app_store_team_id=""\n', encoding="utf-8")
    (source / "export_credentials.cfg").write_text("placeholder fixture", encoding="utf-8")
    (source / ".godot").mkdir()
    templates = work / "templates"
    templates.mkdir()

    sdk = work / "sdk"
    java = work / "java"
    for filename in (
        sdk / "platform-tools/adb", sdk / "platforms/android-test/android.jar",
        sdk / "build-tools/test/zipalign", sdk / "build-tools/test/apksigner",
        java / "bin/java", java / "bin/javac", java / "bin/keytool",
    ):
        filename.parent.mkdir(parents=True, exist_ok=True)
        filename.touch()

    with patch.object(mobile, "PROJECT", source), patch.dict(
        os.environ, {"ANDROID_HOME": str(sdk), "JAVA_HOME": str(java), "DESAV_IOS_TEAM_ID": "TESTTEAM01"}, clear=True
    ):
        try:
            mobile.preflight(executable, "android-debug", templates)
        except mobile.ExportError as error:
            require("android_debug.apk" in str(error), "missing template diagnostic")
        else:
            raise AssertionError("missing template accepted")
        (templates / "android_debug.apk").touch()
        require(mobile.preflight(executable, "android-debug", templates).startswith("4.8.stable"), "matching preflight")

        (templates / "android_source.zip").touch()
        try:
            mobile.preflight(executable, "android-store", templates)
        except mobile.ExportError as error:
            require("store signing is missing" in str(error), "missing Android signing diagnostic")
        else:
            raise AssertionError("unsigned store release accepted")

        with patch.object(mobile.sys, "platform", "darwin"), patch.object(mobile.shutil, "which", return_value=None):
            require(any("full Xcode" in issue for issue in mobile.ios_blockers(os.environ)), "missing Xcode diagnostic")

        output = work / "ios output.zip"
        mobile.export(executable, "ios", output)
        fake_result = json.loads(output.read_text(encoding="utf-8"))
        require(fake_result["args"][-2:] == ["--export-debug", "iOS Development"], "staged iOS invocation")
        require('application/app_store_team_id="TESTTEAM01"' in fake_result["preset"], "team ID inserted into copy")
        require(presets.read_text(encoding="utf-8") == 'application/app_store_team_id=""\n', "source preset untouched")
        try:
            mobile.validate_destination("ios", output)
        except mobile.ExportError:
            pass
        else:
            raise AssertionError("existing export allowed to be overwritten")

print("M8_EXPORT_WRAPPER_PASS dry_run android_preflight missing_signing missing_xcode isolated_fake_export")
PY
