"""Run py tests/enhancement.py [--soak] with Windows, D3D11, ffmpeg and the local SDK."""
import os, pathlib, shutil, subprocess as sp, sys, tempfile
root=pathlib.Path(__file__).resolve().parents[1]
tools=root/'.tools'
with tempfile.TemporaryDirectory(prefix='画质 GPU ',dir=tools,ignore_cleanup_errors=True) as work:
    wd=pathlib.Path(work)
    src=root/'src'
    shutil.copy2(src/'VideoEnhancer.cs',wd)
    shutil.copy2(root/'tests/EnhancementProbe.cs',wd)
    mpv=(src/'Mpv.cs').read_text(encoding='utf-8-sig')
    (wd/'Mpv.cs').write_text('using System.Runtime.InteropServices; using System.Globalization; namespace Luma;\n'+mpv[mpv.index('sealed class Mpv:'):],encoding='utf8')
    (wd/'Probe.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>')
    run=lambda *a:sp.run(a,cwd=wd,check=True)
    run(tools/'dotnet.exe','build','--source',tools/'feed','-o','out')
    shutil.copytree(src/'assets',wd/'out/assets')
    shutil.copy2(tools/'mpv/libmpv-2.dll',wd/'out')
    run('ffmpeg','-loglevel','error','-f','lavfi','-i','testsrc2=size=854x480:rate=24','-t','10','-preset','ultrafast','-c:v','libx264','clip.mp4')
    run('ffmpeg','-loglevel','error','-stream_loop','62','-i','clip.mp4','-c','copy','long.mp4')
    run(tools/'dotnet.exe','out/Probe.dll',*sys.argv[1:])
