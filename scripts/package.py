"""Build, verify, and package a Windows setup executable. Never installs locally."""
import hashlib
import importlib.metadata
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]


def run(*argv, **kwargs):
    print("+ " + " ".join(str(arg) for arg in argv), flush=True)
    return subprocess.run([str(arg) for arg in argv], cwd=ROOT, check=True, **kwargs)


def collect_licenses(destination):
    destination.mkdir(parents=True, exist_ok=True)
    base = Path(sys.base_prefix)
    python_license = base / "LICENSE.txt"
    if not python_license.is_file():
        raise RuntimeError("Python LICENSE.txt is missing; refusing to package without notices")
    # CPython's Windows build combines its dependency notices in LICENSE.txt.
    # See PCbuild/regen.targets: _LicenseSources / _RegenLicense.
    notices = " ".join(python_license.read_text(encoding="utf-8").split())
    for marker in ("Scriptics Corporation", "Corporation and other parties.",
                   "Corporation, Apple Inc. and other parties."):
        if marker not in notices:
            raise RuntimeError("The Python installation lacks bundled Tcl/Tk license notices")
    shutil.copyfile(python_license, destination / "PYTHON-AND-THIRD-PARTY-LICENSES.txt")


def main():
    if sys.platform != "win32" or sys.maxsize <= 2**32:
        raise RuntimeError("Package on Windows with 64-bit Python")
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise RuntimeError("VERSION must be major.minor.patch")
    requirement = (ROOT / "scripts/requirements-build.txt").read_text().strip().split("==")[1]
    if importlib.metadata.version("PyInstaller") != requirement:
        raise RuntimeError("Install scripts/requirements-build.txt before packaging")
    run("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "scripts/build.ps1", "-Check")
    run(sys.executable, "-m", "unittest", "discover", "-s", "tests", "-v")
    work = ROOT / ".build/package"
    work.mkdir(parents=True, exist_ok=True)
    licenses = work / "licenses"
    collect_licenses(licenses)
    name = "codux-duck-" + version + "-windows-x64"
    args = [sys.executable, "-m", "PyInstaller", "--noconfirm", "--clean", "--onefile",
            "--windowed", "--noupx", "--name", name, "--distpath", str(ROOT / "dist"),
            "--workpath", str(work / "pyinstaller"), "--specpath", str(work)]
    for file in ("CoduxDuck.exe", "animation.json", "spritesheet.png", "quack.wav"):
        args += ["--add-data", str(ROOT / ".build" / file) + ";runtime"]
    for file in ("VERSION", "LICENSE", "NOTICE"):
        args += ["--add-data", str(ROOT / file) + ";."]
    args += ["--add-data", str(licenses) + ";licenses", str(ROOT / "scripts/setup.py")]
    run(*args)
    executable = ROOT / "dist" / (name + ".exe")
    report = ROOT / ".build/package-check.json"
    # PATH intentionally contains no Python: run exactly the downloadable executable.
    env = dict(os.environ)
    env["PATH"] = str(Path(env["WINDIR"]) / "System32")
    env.pop("PYTHONPATH", None)
    env.pop("PYTHONHOME", None)
    run(executable, "--check-package", "--report", report, env=env,
        creationflags=subprocess.CREATE_NO_WINDOW, timeout=90)
    result = json.loads(report.read_bytes())
    if not result.get("passed") or result.get("version") != version:
        raise RuntimeError("The packaged executable failed validation")
    checksum = hashlib.sha256(executable.read_bytes()).hexdigest()
    (ROOT / "dist/SHA256SUMS.txt").write_text(checksum + "  " + executable.name + "\n", encoding="ascii")
    result.update({"sha256": checksum, "bytes": executable.stat().st_size, "file": executable.name})
    report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result, indent=2), flush=True)


if __name__ == "__main__":
    main()
