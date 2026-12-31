"""Windows build driver. Run through Build Windows.cmd from the extracted project."""
import os
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time
import traceback

ROOT = Path(__file__).resolve().parents[1]
LOG = ROOT / "Build-Windows.log"
APP = "Unreal2Unity.exe"


def run(command, log, timeout=300, cwd=ROOT, heartbeat=15):
    args = [str(part) for part in command]
    log("> " + subprocess.list2cmdline(args))
    process = subprocess.Popen(args, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                               text=True, encoding="utf-8", errors="replace",
                               env=dict(os.environ, PYTHONIOENCODING="utf-8", PYTHONUTF8="1"))
    events = queue.Queue()

    def collect():
        try:
            with process.stdout as output:
                for line in output:
                    events.put(line.rstrip())
        finally:
            events.put(None)

    threading.Thread(target=collect, daemon=True).start()
    start = time.monotonic()
    try:
        while True:
            remaining = timeout - (time.monotonic() - start)
            if remaining <= 0:
                raise TimeoutError(f"Step exceeded {timeout} seconds. See the last command above.")
            try:
                line = events.get(timeout=min(remaining, heartbeat))
            except queue.Empty:
                log(f"Still running... {int(time.monotonic()-start)} seconds elapsed")
                continue
            if line is None:
                break
            log(line)
        code = process.wait(timeout=max(1,timeout-(time.monotonic()-start)))
        if code:
            raise RuntimeError(f"Command exited with code {code}. See the output above.")
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()


def check_source(root):
    required = ["packaging/launcher.py", "unreal2unity/gui.py", "unreal2unity/__init__.py",
                "unity/Unreal2UnityImporter.cs", "unity/Unreal2UnityBspImporter.cs",
                "unity/Unreal2UnityCatalogImporter.cs", "unity/Unreal2UnityVRChatImporter.cs",
                "unity/Unreal2UnityInteractionImporter.cs", "unity/Unreal2UnityPortal.cs",
                "unity/Common/Runtime/UT99Pickup.cs","unity/Unreal2UnityPickupImporter.cs",
                "unity/Common/Items/Health.json","unity/DirectionalSky.shader"]
    missing = [name for name in required if not (root / name).is_file()]
    if missing:
        raise FileNotFoundError("Extract the entire converter ZIP. Missing " + ", ".join(missing))


def publish(staged, destination):
    if not staged.is_file() or staged.stat().st_size < 1024:
        raise RuntimeError("PyInstaller did not produce a usable executable.")
    with staged.open("rb") as file:
        if file.read(2) != b"MZ":
            raise RuntimeError("Build output is missing its Windows executable header.")
    destination.parent.mkdir(exist_ok=True)
    try:
        staged.replace(destination)
    except PermissionError as exc:
        raise RuntimeError(f"Close any running copy of {destination.name} and check write access to {destination.parent}.") from exc


def build(root, log):
    log(f"Project folder: {root}")
    log(f"Python: {sys.executable}  {sys.version.split()[0]}")
    check_source(root)
    log("[2/5] Checking Tkinter and the converter...")
    run([sys.executable, "-E", "-s", "-c",
         "import tkinter as tk; from unreal2unity.gui import ConverterApp; "
         "w=tk.Tk(); w.withdraw(); ConverterApp(w); w.update_idletasks(); w.destroy(); print('GUI startup OK')"],
        log, 60, root)
    venv_dir = root / ".build-win" / f"py{sys.version_info.major}{sys.version_info.minor}"
    python = venv_dir / "Scripts" / "python.exe"
    log("[3/5] Preparing a private build environment and pip...")
    run([sys.executable, "-I", "-u", "-m", "venv", "--without-pip", venv_dir], log, 120, root)
    run([python, "-I", "-u", "-m", "ensurepip", "--upgrade"], log, 180, root)
    log("[4/5] Checking PyInstaller. The first build needs an internet connection.")
    run([python, "-I", "-u", "-m", "pip", "--disable-pip-version-check", "--no-input",
         "--timeout", "30", "--retries", "2", "install", "pyinstaller>=6.10,<7"], log, 360, root)
    log("[5/5] Building the executable with the Unity scripts and shader...")
    work = root / ".build-win"
    stage = work / "output"
    staged = stage / APP
    if staged.exists():
        staged.unlink()
    run([python, "-I", "-u", "-m", "PyInstaller", "--clean", "--noconfirm", "--onefile",
         "--windowed", "--noupx", "--name", "Unreal2Unity", "--paths", root,
         "--specpath", work, "--workpath", work / "cache", "--distpath", stage,
         "--add-data", str(root / "unity") + ":unity", root / "packaging" / "launcher.py"],
        log, 1200, root)
    destination = root / "dist" / APP
    publish(staged, destination)
    log(f"Built {destination} ({destination.stat().st_size:,} bytes)")


def main():
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")
    with LOG.open("a", encoding="utf-8") as file:
        def log(message):
            print(message, flush=True)
            print(message, file=file, flush=True)
        try:
            if os.name != "nt":
                raise RuntimeError("Run Build Windows.cmd on Windows.")
            build(ROOT, log)
        except (Exception, KeyboardInterrupt):
            log(traceback.format_exc())
            return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
