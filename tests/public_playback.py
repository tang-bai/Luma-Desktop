"""Opt-in HTTPS integration tests. No personal account, no external progress writes.

py tests/public_playback.py
The official Jellyfin demo handles login, metadata, stream negotiation and MP4 header ranges. Public
video samples run in separate mpv instances without authentication headers.
"""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / '.tools'


def main():
    with tempfile.TemporaryDirectory(prefix='public-https-', dir=TOOLS, ignore_cleanup_errors=True) as tmp:
        work = Path(tmp)
        for file in (ROOT / 'src').iterdir():
            if file.is_file():
                shutil.copy2(file, work / file.name)
        project = work / 'Luma.csproj'
        cs = project.read_text(encoding='utf-8-sig')
        cs = cs.replace('../.tools/mpv/', '../mpv/').replace(
            '<OutputType>WinExe</OutputType>',
            '<OutputType>Exe</OutputType><StartupObject>Luma.PublicPlaybackProbe</StartupObject>')
        project.write_text(cs, encoding='utf-8')
        shutil.copy2(ROOT / 'tests/PublicPlaybackProbe.cs', work)
        subprocess.run([TOOLS / 'dotnet.exe', 'build', project, '-c', 'Release',
                        '--source', TOOLS / 'feed', '-v:q'], check=True, timeout=120)
        exe = work / 'bin/Release/net10.0-windows/win-x64/Luma.exe'
        subprocess.run([exe], cwd=work, env={**os.environ, 'DOTNET_ROOT': str(TOOLS)},
                       check=True, timeout=360)


if __name__ == '__main__':
    main()
