"""Read real 1.4.1, 1.5.0, 1.5.1, 1.5.2 and 1.5.3 databases and downloads using current code in a test directory.

Requires matching release source archives in dist/, the local SDK and Jellyfin fixture.
The only changes in each test build are the profile directory, executable entry point
and the path to the pinned mpv library. No access to the user's Luma profile.
"""
from pathlib import Path
from tempfile import TemporaryDirectory
import hashlib
import os
import shutil
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / ".tools"


def build(directory, old=None):
    directory.mkdir()
    if old:
        name = f"Luma-{old}-source.zip"
        archive = ROOT / "dist" / name
        sums = (archive.parent / f"Luma-{old}-SHA256SUMS.txt").read_text("ascii")
        expected = {row.split()[1]: row.split()[0] for row in sums.splitlines() if row.strip()}
        if hashlib.sha256(archive.read_bytes()).hexdigest().upper() != expected[name]:
            raise ValueError("source archive hash mismatch")
        with zipfile.ZipFile(archive) as z:
            for entry in z.infolist():
                rel = Path(entry.filename.replace(chr(92), "/"))
                if rel.parts[:1] != ("src",) or ".." in rel.parts or entry.is_dir():
                    continue
                target = directory.joinpath(*rel.parts[1:]).resolve()
                if not target.is_relative_to(directory.resolve()):
                    raise ValueError("unexpected source archive path")
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(z.read(entry))
    else:
        for file in (ROOT / "src").iterdir():
            if file.is_file():
                shutil.copy2(file, directory / file.name)
        shutil.copytree(ROOT / "src/assets", directory / "assets")

    def replace(filename, before, after):
        target = directory / filename
        contents = target.read_text(encoding="utf-8-sig")
        if contents.count(before) != 1:
            raise ValueError(f"Unexpected {filename} in {old or 'current'}")
        target.write_text(contents.replace(before, after), encoding="utf-8")

    replace("Server.cs", "Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)",
            "Environment.CurrentDirectory")
    replace("Luma.csproj", "../.tools/mpv/", "../../mpv/")
    replace("Luma.csproj", "<OutputType>WinExe</OutputType>",
            "<OutputType>Exe</OutputType><StartupObject>Luma.UpgradeDataProbe</StartupObject>")
    shutil.copy2(ROOT / "tests/UpgradeDataProbe.cs", directory)
    subprocess.run([TOOLS / "dotnet.exe", "build", directory, "-c", "Release", "--source",
                    TOOLS / "feed", "-v:q"], check=True, timeout=120)
    return directory / "bin/Release/net10.0-windows/win-x64/Luma.exe"


def run_fixture(old, previous, current):
    def test(work, url, password):
        env = {**os.environ, "LUMA_TEST_PASSWORD": password, "DOTNET_ROOT": str(TOOLS)}
        for stage, binary in (("seed", previous), ("verify", current), ("reopen", current)):
            subprocess.run([binary, stage, old, url], cwd=work, env=env, timeout=90, check=True)
        print(f"PASS {old} profile -> current, migration and reopen", flush=True)

    local = ROOT / "tests/local.py"
    script = local.read_text("utf-8")
    start = script.index("            test=sp.run")
    end = script.index("        finally:", start)
    script = script[:start] + "            check_data(work, url, password)\n" + script[end:]
    exec(compile(script, str(local), "exec"), {"__file__": str(local), "check_data": test})


if __name__ == "__main__":
    with TemporaryDirectory(prefix="compat-", dir=TOOLS, ignore_cleanup_errors=True) as td:
        root = Path(td)
        latest = build(root / "current")
        for version in ("1.4.1", "1.5.0", "1.5.1", "1.5.2", "1.5.3"):
            run_fixture(version, build(root / version, version), latest)
