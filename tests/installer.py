"""Verify Windows 10/11 clean install, uninstall, and in-place upgrades for Luma Desktop."""
from pathlib import Path
import hashlib
import os
import re
import zipfile
import platform
import subprocess as sp
import sys
import tempfile
import time
import winreg

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"
TOOLS = ROOT / ".tools"

VERSION = re.search(r"<Version>([^<]+)</Version>", (ROOT/"src/Luma.csproj").read_text("utf-8")).group(1)
SETUP = DIST / f"Luma-{VERSION}-win-x64-Setup.exe"
PORTABLE = DIST / f"Luma-{VERSION}-win-x64-portable.zip"
REQUIRED_UPGRADES = ("1.4.1", "1.5.0", "1.5.1", "1.5.2", "1.5.3")
OPTIONAL_UPGRADES = ("1.4.0", "1.3.0", "1.0.0", "0.9.0", "0.8.0")
DEFAULT_DIR = Path(os.environ["LOCALAPPDATA"]) / "Programs" / "Luma Desktop"
INSTALL_DIR: Path
DATA_DIR = Path(os.environ["LOCALAPPDATA"]) / "LumaDesktop"
APP_ID = "{52F0F699-B48A-404E-B8C9-83312F34405B}_is1"
REG_PATH = rf"Software\Microsoft\Windows\CurrentVersion\Uninstall\{APP_ID}"
START_MENU_SHORTCUT = (
    Path(os.environ["APPDATA"])
    / r"Microsoft\Windows\Start Menu\Programs\Luma Desktop\Luma Desktop.lnk"
)

V1_REQUIRED_FILES = [
    "Luma.exe",
    "assets/a4k/SHA256SUMS.txt",
    *["assets/a4k/"+p.name for p in (ROOT/"src/assets/a4k").glob("*.glsl")],
    "Luma.dll",
    "libmpv-2.dll",
    "LICENSE",
    "README.md",
    "THIRD-PARTY.md",
    "SOURCE-OFFER.md",
    "licenses/NuGet.txt",
    "licenses/BUILD-MANIFEST.txt",
    "licenses/InnoSetup.txt",
    "licenses/IJG.txt",
    "licenses/MIT.txt",
    "licenses/ISC.txt",
    "licenses/BSD-2-Clause.txt",
    "licenses/BSD-3-Clause.txt",
    "licenses/Zlib.txt",
    "licenses/mpv-LICENSE.GPL.txt",
    "licenses/ffmpeg-GPLv3.txt",
]


def print_os_info() -> None:
    win = sys.getwindowsversion()
    print(
        f"OS: {platform.platform()} (Windows {win.major}.{win.minor} build {win.build})",
        flush=True,
    )


def get_desktop_shortcut_candidates() -> list[Path]:
    candidates: list[Path] = []
    seen: set[str] = set()

    def add(desktop_dir: Path | None) -> None:
        if not desktop_dir:
            return
        shortcut = desktop_dir / "Luma Desktop.lnk"
        key = os.path.normcase(str(shortcut))
        if key not in seen:
            seen.add(key)
            candidates.append(shortcut)

    user_profile = os.environ.get("USERPROFILE")
    if user_profile:
        add(Path(user_profile) / "Desktop")

    try:
        proc = sp.run(
            ["powershell", "-NoProfile", "-Command", "[Environment]::GetFolderPath('Desktop')"],
            capture_output=True,
            text=True,
            timeout=15,
            check=False,
        )
        resolved = proc.stdout.strip()
        if proc.returncode == 0 and resolved:
            add(Path(resolved))
    except (OSError, sp.SubprocessError):
        pass

    return candidates


def read_uninstall_reg() -> dict[str, str | None] | None:
    fields = ("DisplayVersion", "InstallLocation", "DisplayName", "UninstallString")
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, REG_PATH) as key:
            result: dict[str, str | None] = {}
            for name in fields:
                try:
                    value, _ = winreg.QueryValueEx(key, name)
                    result[name] = value
                except FileNotFoundError:
                    result[name] = None
            return result
    except FileNotFoundError:
        return None


def snapshot_data_dir() -> dict:
    if not DATA_DIR.exists():
        return {"exists": False, "count": 0, "bytes": 0, "files": {}}
    files: dict[str, str] = {}
    total_bytes = 0
    for path in DATA_DIR.rglob("*"):
        if path.is_file():
            size = path.stat().st_size
            with path.open("rb") as stream:
                files[path.relative_to(DATA_DIR).as_posix()] = hashlib.file_digest(stream, "sha256").hexdigest()
            total_bytes += size
    return {
        "exists": True,
        "count": len(files),
        "bytes": total_bytes,
        "files": files,
    }


def verify_data_preserved(before: dict, label: str) -> None:
    after = snapshot_data_dir()
    print(
        f"DATA_DIR [{label}]: exists={before['exists']}->{after['exists']}, "
        f"files={before['count']}->{after['count']}, "
        f"bytes={before['bytes']}->{after['bytes']}",
        flush=True,
    )
    assert before == after, f"{label}: user file set or SHA-256 changed"
    print(f"PASS byte identity [{label}] {after['count']} files", flush=True)


def print_log_tail(log: Path, lines: int = 40) -> None:
    if not log.exists():
        return
    try:
        content = log.read_text(encoding="utf-8", errors="replace").splitlines()
    except OSError:
        return
    tail = "\n".join(content[-lines:])
    if tail:
        print(f"--- tail of {log.name} ---\n{tail}\n--- end log ---", flush=True)


def run_setup(exe: Path, log: Path, desktop_icon: bool = False) -> None:
    if not exe.is_file():
        raise FileNotFoundError(f"Installer not found: {exe}")
    cmd = [
        str(exe),
        f"/DIR={INSTALL_DIR}",
        "/NOCLOSEAPPLICATIONS",
        "/NORESTARTAPPLICATIONS",
        "/VERYSILENT",
        "/SUPPRESSMSGBOXES",
        "/NORESTART",
        f"/LOG={log}",
    ]
    if desktop_icon:
        cmd.append("/TASKS=desktopicon")
    if not desktop_icon:
        cmd.append("/MERGETASKS=!desktopicon")
    proc = sp.run(cmd, timeout=180)
    if proc.returncode != 0:
        print_log_tail(log)
        raise RuntimeError(f"Installer {exe.name} failed with exit code {proc.returncode}")


def run_uninstall(log: Path) -> None:
    reg = read_uninstall_reg()
    if not reg or Path(reg["InstallLocation"] or "").resolve() != INSTALL_DIR.resolve():
        raise RuntimeError("Refusing to uninstall outside the disposable installation")
    uninstaller = INSTALL_DIR / "unins000.exe"
    if not uninstaller.is_file():
        raise FileNotFoundError(f"Uninstaller not found: {uninstaller}")
    cmd = [
        str(uninstaller),
        "/VERYSILENT",
        "/SUPPRESSMSGBOXES",
        "/NORESTART",
        f"/LOG={log}",
    ]
    proc = sp.run(cmd, timeout=60)
    if proc.returncode != 0:
        print_log_tail(log)
        raise RuntimeError(f"Uninstaller failed with exit code {proc.returncode}")
    # Inno Setup spawns a temporary copy of the uninstaller and exits asynchronously.
    deadline = time.monotonic() + 10.0
    while (INSTALL_DIR.exists() or read_uninstall_reg() is not None) and time.monotonic() < deadline:
        time.sleep(0.25)


def verify_v1_files() -> None:
    missing: list[str] = []
    empty: list[str] = []
    for rel in V1_REQUIRED_FILES:
        path = INSTALL_DIR / rel
        if not path.is_file():
            missing.append(rel)
        elif path.stat().st_size == 0:
            empty.append(rel)
    if missing or empty:
        parts = []
        if missing:
            parts.append(f"missing={missing}")
        if empty:
            parts.append(f"empty={empty}")
        raise AssertionError(f"v{VERSION} file verification failed: " + ", ".join(parts))
    with zipfile.ZipFile(PORTABLE) as archive:
        installed = {p.relative_to(INSTALL_DIR).as_posix() for p in INSTALL_DIR.rglob("*")
                     if p.is_file() and not re.fullmatch(r"unins[0-9]+[.](?:exe|dat|msg)", p.name)}
        entries = {entry.filename.removeprefix("Luma/"): entry for entry in archive.infolist() if not entry.is_dir()}
        assert installed == set(entries), "unexpected extra or missing installed files"
        for rel, entry in entries.items():
            with archive.open(entry) as zipped, (INSTALL_DIR / rel).open("rb") as actual:
                assert hashlib.file_digest(zipped, "sha256").digest() == hashlib.file_digest(actual, "sha256").digest(), rel
        print(f"PASS installed payload equals portable archive ({len(entries)} files)", flush=True)


def verify_removed(desktop_candidates: list[Path], label: str) -> None:
    assert not INSTALL_DIR.exists(), f"{label}: INSTALL_DIR still exists: {INSTALL_DIR}"
    reg = read_uninstall_reg()
    assert reg is None, f"{label}: uninstall registry entry still exists: {reg}"
    assert not START_MENU_SHORTCUT.exists(), (
        f"{label}: Start Menu shortcut still exists: {START_MENU_SHORTCUT}"
    )
    remaining_desktop = [p for p in desktop_candidates if p.exists()]
    assert not remaining_desktop, (
        f"{label}: Desktop shortcut(s) still exist: {[str(p) for p in remaining_desktop]}"
    )


def run_local_smoke() -> None:
    sp.run(
        [sys.executable, str(ROOT / "tests" / "local.py"), str(INSTALL_DIR / "Luma.exe")],
        check=True,
    )


def assert_version(expected: str, label: str) -> dict[str, str | None]:
    reg = read_uninstall_reg()
    assert reg is not None, f"{label}: uninstall registry entry missing"
    assert reg["DisplayVersion"] == expected, (
        f"{label}: expected DisplayVersion={expected!r}, got {reg['DisplayVersion']!r}"
    )
    assert Path(reg["InstallLocation"] or "").resolve() == INSTALL_DIR.resolve(), "wrong install location"
    return reg


def verify_archive(filename: Path, version: str):
    sums = (DIST / f"Luma-{version}-SHA256SUMS.txt").read_text("ascii").splitlines()
    expected = {line.split()[1]: line.split()[0] for line in sums if line.strip()}[filename.name]
    with filename.open("rb") as stream:
        assert hashlib.file_digest(stream, "sha256").hexdigest().upper() == expected, filename.name


def main() -> int:
    global INSTALL_DIR
    print_os_info()
    if not __debug__:
        raise RuntimeError("Run without the -O flag to retain installer checks")
    desktops = get_desktop_shortcut_candidates()
    if DEFAULT_DIR.exists() or read_uninstall_reg() is not None or START_MENU_SHORTCUT.exists() or any(p.exists() for p in desktops):
        print("REFUSE existing installation, registry entry or shortcut. No changes made.", file=sys.stderr)
        return 2

    verify_archive(SETUP, VERSION)
    verify_archive(PORTABLE, VERSION)
    versions = list(REQUIRED_UPGRADES)
    for old in OPTIONAL_UPGRADES:
        if (DIST / f"Luma-{old}-win-x64-Setup.exe").is_file():
            versions.append(old)
        else:
            print(f"SKIP optional legacy installer {old} (absent)", flush=True)
    for old in versions:
        verify_archive(DIST / f"Luma-{old}-win-x64-Setup.exe", old)

    before = snapshot_data_dir()
    print(f"Host data baseline {before['count']} files, {before['bytes']} bytes", flush=True)
    TOOLS.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="installer-", dir=TOOLS, ignore_cleanup_errors=True) as tmp:
        logs = Path(tmp)
        INSTALL_DIR = logs / "中文 验收" / "Luma Desktop"
        for old in (None, *versions):
            label = f"{old} -> {VERSION}" if old else f"clean {VERSION}"
            verify_removed(desktops, "before " + label)
            try:
                if old:
                    run_setup(DIST / f"Luma-{old}-win-x64-Setup.exe", logs / f"old-{old}.log")
                    assert_version(old, "old installation")
                    assert (INSTALL_DIR / "Luma.exe").is_file()
                    verify_data_preserved(before, "installed " + old)
                run_setup(SETUP, logs / f"current-{old}.log", desktop_icon=old is None)
                assert_version(VERSION, label)
                verify_v1_files()
                assert START_MENU_SHORTCUT.is_file(), "missing start shortcut"
                if not old:
                    assert any(p.is_file() for p in desktops), "missing desktop shortcut"
                verify_data_preserved(before, label)
                run_local_smoke()
                verify_data_preserved(before, "smoke " + label)
            finally:
                if (INSTALL_DIR / "unins000.exe").is_file():
                    run_uninstall(logs / f"remove-{old}.log")
            verify_removed(desktops, label)
            verify_data_preserved(before, "uninstalled " + label)
            print(f"PASS {label} install, local smoke, clean uninstall", flush=True)
    assert not DEFAULT_DIR.exists(), "unexpected default installation"
    verify_data_preserved(before, "final")
    print(f"PASS installer suite {len(versions)} upgrades and one clean install", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
