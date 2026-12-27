"""Per-checkout production dependencies. No global npm/pip writes, accounts or app licenses."""
import os
import platform
from pathlib import Path
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
BREW = {"python3": "python", "node": "node", "magick": "imagemagick", "git-lfs": "git-lfs",
        "ffmpeg": "ffmpeg", "sox": "sox", "cmake": "cmake", "ninja": "ninja"}

def run(*cmd):
    subprocess.run(cmd, check=True, cwd=HERE, timeout=600, stdin=subprocess.DEVNULL)

def available(program, minimum=0):
    path = shutil.which(program)
    if not path or not minimum:
        return bool(path)
    line = subprocess.check_output([path, "--version"], text=True, timeout=10).split()[-1].lstrip("v")
    return int(line.split(".")[0]) >= minimum

def main():
    if sys.argv[1:] not in (["--check"], ["--install"]):
        raise SystemExit("Use --check or --install")
    install = sys.argv[1] == "--install"
    if sys.platform != "darwin" or platform.machine() not in ("arm64", "x86_64"):
        raise SystemExit("Use a supported Mac with Apple silicon or Intel.")
    os.environ["PATH"] = os.pathsep.join(["/opt/homebrew/bin", "/usr/local/bin", os.environ.get("PATH","")])
    os.environ.update(HOMEBREW_NO_AUTO_UPDATE="1", HOMEBREW_NO_INSTALL_CLEANUP="1",
                      PIP_DISABLE_PIP_VERSION_CHECK="1")
    missing = [v for k,v in BREW.items() if not available(k, 20 if k == "node" else 0)]
    if not available("python3") or subprocess.call(["python3", "-I", "-c",
        "import sys; sys.exit(sys.version_info < (3,10))"]):
        if "python" not in missing:
            missing.append("python")
    if missing:
        if not install or not shutil.which("brew"):
            raise SystemExit("Install Homebrew from brew.sh or supply these tools on PATH: " + ", ".join(missing))
        run("brew", "install", *missing)
    py = HERE / ".venv/bin/python"
    if (HERE / ".venv").is_symlink() or (HERE / "node_modules").is_symlink():
        raise SystemExit("Choose a checkout without linked dependency directories.")
    if install:
        if not py.is_file():
            run("python3", "-I", "-m", "venv", HERE / ".venv")
        run(py, "-I", "-m", "pip", "--isolated", "install", "--index-url", "https://pypi.org/simple",
            "--retries", "1", "--only-binary=:all:", "-r", "requirements.txt")
        run("npm", "ci", "--registry=https://registry.npmjs.org", "--fetch-retries=1",
            "--ignore-scripts", "--no-audit", "--no-fund")
    run(py, "-I", "-m", "pip", "check")
    run(HERE / ".venv/bin/gdlint", "--version")
    for exe in ("playwright", "playwright-mcp", "gltf-transform"):
        run(HERE / "node_modules/.bin" / exe, "--version")
    print("Local production dependencies checked. See /tools for runtime probes.")

if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        raise SystemExit(f"Production dependencies failed ({type(error).__name__}). Check scripts/SETUP.md and rerun.")
