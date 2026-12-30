"""Exercise the real Jellyfin Danmu v2.8.0 plugin in a disposable Jellyfin instance.

The ZIP must match the pinned release. Optional XML should contain scrolling
comments near 4 and 90 seconds. The default fixture is generated offline.
"""
from pathlib import Path
import argparse
import hashlib
import os
import shutil
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / ".tools"
SHA256 = "34be037b25a249a24773453f40a81c52f82a88c2a79d2583b62b40eb0f581c74"
DLL = "Jellyfin.Plugin.Danmu.dll"


def build(stage):
    for p in (ROOT / "src").iterdir():
        if p.is_file():
            shutil.copy2(p, stage / p.name)
    shutil.copytree(ROOT / "src/assets", stage / "assets")
    shutil.copy2(ROOT / "tests/DanmuPluginProbe.cs", stage)

    def patch(file, before, after):
        path = stage / file
        text = path.read_text("utf-8-sig")
        if text.count(before) != 1:
            raise ValueError(f"Unexpected {file} in test build")
        path.write_text(text.replace(before, after), encoding="utf-8")

    patch("Luma.csproj", "../.tools/mpv/", "../mpv/")
    patch("Server.cs", "Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)",
          "Environment.CurrentDirectory")
    patch("App.cs", "Closed+=(_,_)=>{page.Cancel();", """
        ShowActivated=false;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.Manual;
        Position=new PixelPoint(-20000,-20000);
        Opened+=async(_,_)=>await CheckPlugin();
        Closed+=(_,_)=>{page.Cancel();""")
    patch("Player.cs", "WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark",
          "WindowStartupLocation=WindowStartupLocation.Manual,Position=new PixelPoint(-20000,-20000),"
          "ShowActivated=false,ShowInTaskbar=false,RequestedThemeVariant=ThemeVariant.Dark")
    patch("Player.cs", 'mpv=new(screen.Handle,local?"":api.Account.Token);',
          'mpv=new(screen.Handle,local?"":api.Account.Token);pluginPlayer=mpv;')
    subprocess.run([TOOLS / "dotnet.exe", "build", stage, "-c", "Release", "--source", TOOLS / "feed", "-v:q"],
                   check=True, timeout=120)
    return stage / "bin/Release/net10.0-windows/win-x64/Luma.exe"


def test(client, dll, sample):
    def install(work):
        plugins = work / "plugins"
        dest = plugins / "Danmu_2.8.0.0"
        dest.mkdir(parents=True)
        (dest / DLL).write_bytes(dll)
        config = plugins / "configurations"
        config.mkdir()
        (config / "Jellyfin.Plugin.Danmu.xml").write_text(
            "<PluginConfiguration><DownloadOption><EnableAutoDownload>false</EnableAutoDownload>"
            "</DownloadOption></PluginConfiguration>", encoding="utf-8")

    def exercise(work, url, api, password):
        plugin = next(p for p in api("Plugins", auth=True) if p["Name"] == "Danmu")
        if plugin["Version"] != "2.8.0.0" or plugin["Status"] != "Active":
            raise RuntimeError("Plugin not active")
        print("PASS Danmu plugin", plugin["Version"], plugin["Status"], flush=True)
        sidecar = next((work / "movies").glob("*.mkv")).with_suffix(".xml")
        if sample:
            shutil.copyfile(sample, sidecar)
        else:
            rows = (f'<d p="{i/10:.1f},1,25,16777215,0,0,0,{i}">验收 {i}</d>' for i in range(3600))
            sidecar.write_text("<i>" + "".join(rows) + "</i>", encoding="utf-8")
        log = work / "plugin-result.log"
        for scenario in ("present", "missing"):
            if scenario == "missing":
                sidecar.unlink()
            result = subprocess.run([client, url, scenario], cwd=work, timeout=90,
                                    env={**os.environ, "LUMA_TEST_PASSWORD": password, "DOTNET_ROOT": str(TOOLS)})
            if log.exists():
                print(log.read_text("utf-8"), flush=True)
                log.unlink()
            result.check_returncode()

    # Use the same disposable server, generated movies and shutdown as the installer test.
    local = ROOT / "tests/local.py"
    script = local.read_text("utf-8")
    start = script.index("            test=sp.run")
    end = script.index("        finally:", start)
    script = script[:start] + "            exercise(work, url, api, password)\n" + script[end:]
    script = script.replace("    config=work/'config'", "    install(work)\n    config=work/'config'")
    exec(compile(script, str(local), "exec"), {"__file__": str(local), "install": install, "exercise": exercise})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, help="Local v2.8.0 plugin release ZIP")
    parser.add_argument("--xml", type=Path, help="Optional dense XML sample (up to 16 MiB)")
    args = parser.parse_args()
    if args.xml and (not args.xml.is_file() or not 0 < args.xml.stat().st_size <= 16 * 1024 * 1024):
        parser.error("Expected a nonempty XML file up to 16 MiB")
    with args.archive.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != SHA256:
            parser.error("Unexpected plugin release checksum")
        with zipfile.ZipFile(stream) as archive:
            plugin_dll = archive.read(DLL)
    with tempfile.TemporaryDirectory(prefix="plugin-test-", dir=TOOLS, ignore_cleanup_errors=True) as folder:
        test(build(Path(folder)), plugin_dll, args.xml)
