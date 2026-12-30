"""Real 4K, HDR10, AV1, multi-audio and ASS subtitle playback test via Jellyfin 12.4 and Luma Desktop."""
from pathlib import Path
import json
import os
import secrets
import shutil
import socket
import subprocess as sp
import tempfile
import time
from urllib import error, request

HERE = Path(__file__).resolve().parent
ROOT = next(p for p in HERE.parents if (p / 'src/Luma.csproj').exists())
JF = ROOT / '.tools/j2/jellyfin'
FFMPEG = JF / 'ffmpeg.exe'
FFPROBE = JF / 'ffprobe.exe'


def has_encoder(name: str) -> bool:
    out = sp.check_output([str(FFMPEG), '-hide_banner', '-encoders'], text=True, stderr=sp.DEVNULL)
    return f' {name} ' in out


def run_ffmpeg_try(cmd: list[str], out_file: Path) -> bool:
    if out_file.exists():
        out_file.unlink()
    proc = sp.run(cmd, stdout=sp.PIPE, stderr=sp.PIPE, text=True)
    return proc.returncode == 0 and out_file.exists() and out_file.stat().st_size > 10000


def make_hdr10_multiaudio(out_file: Path):
    hdr_args_common = [
        '-color_primaries', 'bt2020',
        '-color_trc', 'smpte2084',
        '-colorspace', 'bt2020nc',
        '-color_range', 'tv',
    ]
    base_inputs = [
        '-y', '-v', 'error',
        '-f', 'lavfi', '-i', 'testsrc2=size=3840x2160:rate=24:duration=20,format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc:range=tv',
        '-f', 'lavfi', '-i', 'sine=frequency=440:sample_rate=48000:duration=20',
        '-f', 'lavfi', '-i', 'sine=frequency=660:sample_rate=48000:duration=20',
        '-f', 'lavfi', '-i', 'sine=frequency=880:sample_rate=48000:duration=20',
        '-map', '0:v:0', '-map', '1:a:0', '-map', '2:a:0', '-map', '3:a:0',
    ]
    audio_maps = [
        '-c:a:0', 'aac', '-ac:a:0', '2', '-b:a:0', '128k', '-metadata:s:a:0', 'language=zho', '-metadata:s:a:0', 'title=Mandarin AAC 2.0',
        '-c:a:1', 'ac3', '-ac:a:1', '6', '-b:a:1', '384k', '-metadata:s:a:1', 'language=eng', '-metadata:s:a:1', 'title=English AC3 5.1',
        '-c:a:2', 'libopus', '-ac:a:2', '2', '-b:a:2', '96k', '-metadata:s:a:2', 'language=jpn', '-metadata:s:a:2', 'title=Japanese Opus 2.0',
        '-disposition:a:0', 'default',
    ]
    candidates = []
    if has_encoder('hevc_nvenc'):
        candidates.append((
            'hevc_nvenc',
            [str(FFMPEG), *base_inputs, '-c:v', 'hevc_nvenc', '-profile:v', 'main10', '-pix_fmt', 'p010le',
             '-preset', 'p1', '-g', '48', '-rc', 'constqp', '-qp', '28',
             *hdr_args_common, *audio_maps, str(out_file)]
        ))
    if has_encoder('libx265'):
        candidates.append((
            'libx265',
            [str(FFMPEG), *base_inputs, '-c:v', 'libx265', '-pix_fmt', 'yuv420p10le',
             '-preset', 'ultrafast', '-x265-params',
             'hdr10=1:repeat-headers=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):max-cll=1000,400',
             '-g', '48', *hdr_args_common, *audio_maps, str(out_file)]
        ))
    for label, cmd in candidates:
        if run_ffmpeg_try(cmd, out_file):
            print(f'Encoded 4K HDR10 MultiAudio using {label} ({out_file.stat().st_size} bytes)', flush=True)
            return label
    raise RuntimeError('Failed to encode 4K HDR10 MultiAudio sample')


def make_av1_4k(out_file: Path):
    base_inputs = [
        '-y', '-v', 'error',
        '-f', 'lavfi', '-i', 'testsrc2=size=3840x2160:rate=24:duration=16,format=yuv420p',
        '-f', 'lavfi', '-i', 'sine=frequency=520:sample_rate=48000:duration=16',
        '-map', '0:v:0', '-map', '1:a:0',
        '-c:a', 'aac', '-ac', '2', '-b:a', '128k', '-metadata:s:a:0', 'language=eng',
    ]
    candidates = []
    if has_encoder('av1_nvenc'):
        candidates.append((
            'av1_nvenc',
            [str(FFMPEG), *base_inputs, '-c:v', 'av1_nvenc', '-preset', 'p1', '-g', '48',
             '-rc', 'constqp', '-qp', '32', str(out_file)]
        ))
    if has_encoder('libsvtav1'):
        candidates.append((
            'libsvtav1',
            [str(FFMPEG), *base_inputs, '-c:v', 'libsvtav1', '-preset', '10', '-crf', '38',
             '-g', '48', str(out_file)]
        ))
    for label, cmd in candidates:
        if run_ffmpeg_try(cmd, out_file):
            print(f'Encoded 4K AV1 using {label} ({out_file.stat().st_size} bytes)', flush=True)
            return label
    raise RuntimeError('Failed to encode 4K AV1 sample')


def probe(path: Path) -> dict:
    raw = sp.check_output([
        str(FFPROBE), '-v', 'error', '-print_format', 'json',
        '-show_streams', '-show_format', str(path)
    ], text=True)
    return json.loads(raw)


def verify_hdr_tags(info: dict):
    v = next(s for s in info['streams'] if s['codec_type'] == 'video')
    assert v['codec_name'] == 'hevc', v['codec_name']
    assert v['width'] == 3840 and v['height'] == 2160, (v['width'], v['height'])
    assert v.get('color_transfer') == 'smpte2084', f'Missing PQ transfer: {v}'
    assert v.get('color_primaries') == 'bt2020', f'Missing BT.2020 primaries: {v}'
    audios = [s for s in info['streams'] if s['codec_type'] == 'audio']
    assert len(audios) == 3, f'Expected 3 audio tracks, got {len(audios)}'
    assert [a['codec_name'] for a in audios] == ['aac', 'ac3', 'opus'], [a['codec_name'] for a in audios]
    assert audios[1]['channels'] == 6, audios[1]


HOOK = r"""
        Opened+=async(_,_)=>{
            void Log(string s)=>File.AppendAllText("result.log",s+"\n");
            try{
                var account=await Server.Login(Environment.GetCommandLineArgs()[2],"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
                vm.Select(account);
                vm.Db.Put("video-enhancement:"+account.Key,"A");
                var movies=await Api.List(Api.Query("IncludeItemTypes=Movie&SortBy=SortName"));
                foreach(var m in movies){
                    var vc=m.MediaStreams?.FirstOrDefault(s=>s.Type=="Video")?.Codec??"none";
                    Log($"MOVIE: name={m.Name} videoCodec={vc}");
                }
                var hdrItem=movies.Single(m=>m.MediaStreams?.Any(s=>s.Type=="Video"&&string.Equals(s.Codec,"hevc",StringComparison.OrdinalIgnoreCase))==true);
                var av1Item=movies.Single(m=>m.MediaStreams?.Any(s=>s.Type=="Video"&&string.Equals(s.Codec,"av1",StringComparison.OrdinalIgnoreCase))==true);
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                async Task Wait(Func<bool> condition,string step,int loops=250){
                    for(int i=0;i<loops;i++){
                        if(condition())return;
                        await Task.Delay(100);
                    }
                    throw new Exception(step);
                }
                Window Dialog()=>windows.Single(w=>w!=this&&w.Title!="Luma controls");
                Window Hud()=>windows.Single(w=>w.Title=="Luma controls");
                var hdrMeta=PosterInfo.From(hdrItem.MediaStreams);
                var av1Meta=PosterInfo.From(av1Item.MediaStreams);
                Log($"META HDR10: quality={hdrMeta.Quality} range={hdrMeta.Range} codec={hdrMeta.Codec} langs={hdrMeta.Languages}");
                Log($"META AV1:   quality={av1Meta.Quality} codec={av1Meta.Codec}");
                if(hdrMeta.Quality!="4K"||hdrMeta.Codec!="HEVC")throw new Exception("HDR PosterInfo mismatch");
                if(av1Meta.Quality!="4K"||av1Meta.Codec!="AV1")throw new Exception("AV1 PosterInfo mismatch");
                Log("PASS  PosterInfo metadata for 4K HDR10 and 4K AV1");

                // 1) Play 4K HDR10 + MultiAudio + External ASS
                probe=null;
                var run1=Play(hdrItem);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>.5&&probe.Num("height")==2160,"4K HDR10 startup",300);
                var p1=probe!;
                var w=(int)p1.Num("width");
                var h=(int)p1.Num("height");
                var vfmt=p1.Get("video-format");
                var gamma=p1.Get("video-params/gamma");
                var primaries=p1.Get("video-params/primaries");
                var hw1=p1.Get("hwdec-current");
                var drop1=p1.Get("frame-drop-count");
                if(w!=3840||h!=2160)throw new Exception($"unexpected resolution {w}x{h}");
                if(!vfmt.Contains("hevc",StringComparison.OrdinalIgnoreCase))throw new Exception("unexpected vfmt "+vfmt);
                if(gamma!="pq")throw new Exception("expected pq gamma, got "+gamma);
                if(p1.Get("glsl-shaders")!="")throw new Exception("unexpected HDR shader");
                Log("PASS  HDR bypass with Anime4K A selected");
                if(primaries!="bt.2020")throw new Exception("expected bt.2020 primaries, got "+primaries);
                Hud().RaiseEvent(new KeyEventArgs{RoutedEvent=KeyDownEvent,Key=Key.I});
                await Task.Delay(500);
                var hudTexts1=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud()).OfType<TextBlock>().Select(x=>x.Text??"").ToArray();
                if(!hudTexts1.Any(t=>t.Contains("3840 × 2160")&&t.Contains("HDR10")))
                    throw new Exception("HUD format text missing 4K/HDR10: "+string.Join(" | ",hudTexts1.Where(t=>t.Contains("3840"))));
                Hud().RaiseEvent(new KeyEventArgs{RoutedEvent=KeyDownEvent,Key=Key.Escape});
                Log($"PASS  4K HDR10 playback: {w}x{h} {vfmt} gamma={gamma} primaries={primaries} hwdec={hw1} drops={drop1}");

                // Verify 3 audio tracks and switch through each
                int count=(int)p1.Num("track-list/count");
                var audioIds=new List<string>();
                for(int j=0;j<count;j++){
                    if(p1.Get($"track-list/{j}/type")=="audio")audioIds.Add(p1.Get($"track-list/{j}/id"));
                }
                if(audioIds.Count!=3)throw new Exception("expected 3 audio tracks, got "+audioIds.Count);
                foreach(var (aid,expectCodec,expectLang,expectCh) in new[]{
                    ("1","aac","zho",2),("2","ac3","eng",6),("3","opus","jpn",2),("1","aac","zho",2)}){
                    p1.Cmd("set","aid",aid);
                    await Wait(()=>p1.Get("aid")==aid&&p1.Get("audio-codec-name").Contains(expectCodec,StringComparison.OrdinalIgnoreCase),"switch audio "+aid,120);
                    await Task.Delay(350);
                    var ch=(int)p1.Num("audio-params/channel-count");
                    var lang=p1.Get("current-tracks/audio/lang");
                    if(lang!=expectLang)throw new Exception($"aid={aid} expected lang={expectLang}, got {lang}");
                    if(ch!=expectCh)throw new Exception($"aid={aid} expected ch={expectCh}, got {ch}");
                    Log($"PASS  Audio track {aid}: codec={p1.Get("audio-codec-name")} lang={lang} ch={ch} time={p1.Num("time-pos"):F2}s");
                }

                // Verify external ASS subtitle
                var detail=await Api.Detail(hdrItem.Id);
                var plan=await Api.Resolve(detail,0);
                var assTrack=plan.Source.MediaStreams?.FirstOrDefault(t=>t.IsExternal&&t.Type=="Subtitle");
                if(assTrack==null)throw new Exception("external ASS track missing in Jellyfin");
                var rel=assTrack.DeliveryUrl??$"Videos/{hdrItem.Id}/{plan.Source.Id}/Subtitles/{assTrack.Index}/Stream.ass";
                p1.Cmd("sub-add",Api.LocalUrl(rel),"select","Chinese ASS");
                await Wait(()=>p1.Num("sid")>0,"external ASS load",120);
                Log($"PASS  External ASS subtitle loaded sid={p1.Get("sid")}");

                Dialog().Close();await run1;

                // 2) Play 4K AV1 + verify hardware/software decode fallback
                probe=null;
                var run2=Play(av1Item);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>.5&&probe.Num("height")==2160,"4K AV1 startup",300);
                var p2=probe!;
                var av1W=(int)p2.Num("width");
                var av1H=(int)p2.Num("height");
                var av1Fmt=p2.Get("video-format");
                var hw2=p2.Get("hwdec-current");
                if(av1W!=3840||av1H!=2160||!av1Fmt.Contains("av1",StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"unexpected AV1 {av1W}x{av1H} {av1Fmt}");
                Log($"PASS  4K AV1 playback: {av1W}x{av1H} {av1Fmt} hwdec={hw2} drops={p2.Get("frame-drop-count")}");

                // Force software decode fallback and confirm playback advances
                p2.Cmd("set","hwdec","no");
                p2.Cmd("seek","2","absolute+exact");
                await Wait(()=>p2.Get("hwdec-current") is "" or "no","software decode fallback",120);
                var swStart=p2.Num("time-pos");
                await Task.Delay(2500);
                var swEnd=p2.Num("time-pos");
                if(swEnd<swStart+1.0)throw new Exception($"SW decode stalled {swStart:F2} -> {swEnd:F2}");
                var hudTexts2=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Hud()).OfType<TextBlock>().Select(x=>x.Text??"").ToArray();
                if(!hudTexts2.Any(t=>t=="SW"))throw new Exception("decode label did not switch to SW");
                Log($"PASS  4K AV1 software decode fallback: {swStart:F2}s -> {swEnd:F2}s, HUD=SW");

                Dialog().Close();await run2;
                Environment.Exit(0);
            }catch(Exception e){
                Log("FAIL  "+e.GetType().Name+" "+e.Message+"\n"+e.StackTrace);
                Environment.Exit(1);
            }
        };
"""


def main():
    with tempfile.TemporaryDirectory(prefix='media-', dir=ROOT / '.tools', ignore_cleanup_errors=True) as td:
        tmp = Path(td)
        shutil.copytree(ROOT / 'src/assets',tmp / 'assets')
        for p in (ROOT / 'src').iterdir():
            if p.is_file():
                shutil.copy2(p, tmp / p.name)

        def patch(name, old, new):
            p = tmp / name
            s = p.read_text(encoding='utf-8-sig')
            assert s.count(old) == 1, f'Anchor not unique in {name}: {old}'
            p.write_text(s.replace(old, new), encoding='utf8')

        patch('Luma.csproj', '../.tools/mpv/', '../mpv/')
        patch('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'Environment.CurrentDirectory')
        patch('App.cs', 'public MainWindow(){', 'Mpv? probe;\n    public MainWindow(){')
        patch('App.cs', 'Closed+=(_,_)=>{page.Cancel();', HOOK + '\n        Closed+=(_,_)=>{page.Cancel();')
        patch('Player.cs', 'mpv=new(screen.Handle,local?"":api.Account.Token);', 'mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;')

        sp.run([str(ROOT / '.tools/dotnet.exe'), 'build', str(tmp), '--source', str(ROOT / '.tools/feed')], check=True)
        exe = tmp / 'bin/Debug/net10.0-windows/win-x64/Luma.exe'

        with socket.socket() as s:
            s.bind(('127.0.0.1', 0))
            port = s.getsockname()[1]
        url = f'http://127.0.0.1:{port}/'
        opener = request.build_opener(request.ProxyHandler({}))
        token = ''
        password = secrets.token_urlsafe(18)

        def api(path, data=None, auth=False):
            head = {
                'Content-Type': 'application/json',
                'Authorization': 'MediaBrowser Client="Luma Test", Device="Windows", DeviceId="media-fixture", Version="1"'
                + (', Token="' + token + '"' if auth else '')
            }
            req = request.Request(url + path, None if data is None else json.dumps(data).encode(), head)
            with opener.open(req, timeout=10) as res:
                raw = res.read()
                return json.loads(raw) if raw else None

        with tempfile.TemporaryDirectory(prefix='luma-media-', ignore_cleanup_errors=True) as d:
            work = Path(d)
            movies = work / 'movies'
            movies.mkdir()
            hdr_file = movies / 'Luma 4K HDR10 MultiAudio (2025).mkv'
            av1_file = movies / 'Luma 4K AV1 (2025).mkv'
            make_hdr10_multiaudio(hdr_file)
            hdr_info = probe(hdr_file)
            verify_hdr_tags(hdr_info)
            hdr_file.with_suffix('.zh.ass').write_text(
                "[Script Info]\nTitle: Luma HDR10 Test\nScriptType: v4.00+\nPlayResX: 1920\nPlayResY: 1080\n\n"
                "[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
                "Style: Default,Microsoft YaHei,54,&H00FFFFFF,&H000000FF,&H00000000,&H64000000,0,0,0,0,100,100,0,0,1,2,0,2,20,20,40,1\n\n"
                "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
                "Dialogue: 0,0:00:00.00,0:00:18.00,Default,,0,0,0,,Luma 4K HDR10 多音轨 ASS 字幕测试\n",
                encoding='utf-8'
            )
            make_av1_4k(av1_file)
            av1_info = probe(av1_file)
            av1_v = next(s for s in av1_info['streams'] if s['codec_type'] == 'video')
            assert av1_v['codec_name'] == 'av1' and av1_v['width'] == 3840 and av1_v['height'] == 2160, av1_v

            config = work / 'config'
            config.mkdir()
            (config / 'network.xml').write_text(f'''<NetworkConfiguration>
    <InternalHttpPort>{port}</InternalHttpPort><PublicHttpPort>{port}</PublicHttpPort>
    <EnableIPv4>true</EnableIPv4><EnableIPv6>false</EnableIPv6>
    <EnableRemoteAccess>false</EnableRemoteAccess><AutoDiscovery>false</AutoDiscovery>
    <EnableUPnP>false</EnableUPnP><EnableHttps>false</EnableHttps>
    <LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>
    </NetworkConfiguration>''', encoding='utf8')
            with (work / 'jf.log').open('wb') as log:
                proc = sp.Popen([str(JF / 'jellyfin.exe'), '--datadir', d, '--configdir', str(config),
                                 '--ffmpeg', str(FFMPEG), '--nowebclient', '--nonetchange'],
                                cwd=work, stdout=log, stderr=log, creationflags=sp.CREATE_NO_WINDOW)
                try:
                    for _ in range(80):
                        if proc.poll() is not None:
                            raise RuntimeError('Server stopped')
                        try:
                            info = api('System/Info/Public')
                            if info.get('Version') and not info.get('StartupWizardCompleted', True):
                                break
                        except (error.URLError, ValueError):
                            pass
                        time.sleep(1)
                    else:
                        raise TimeoutError('Startup')
                    print('Jellyfin', info['Version'], flush=True)
                    api('Startup/Configuration', dict(UICulture='en-US', MetadataCountryCode='US', PreferredMetadataLanguage='en'))
                    api('Startup/User')
                    api('Startup/User', dict(Name='LumaSmoke', Password=password))
                    api('Startup/RemoteAccess', dict(EnableRemoteAccess=False, EnableAutomaticPortMapping=False))
                    api('Startup/Complete', {})
                    token = api('Users/AuthenticateByName', dict(Username='LumaSmoke', Pw=password))['AccessToken']
                    opts = dict(EnableInternetProviders=False, EnableRealtimeMonitor=False, EnableChapterImageExtraction=False,
                                DisabledLocalMetadataReaders=[], TypeOptions=[dict(Type='Movie', MetadataFetchers=[], ImageFetchers=[])],
                                PathInfos=[dict(Path=str(movies))])
                    api('Library/VirtualFolders?name=FormatTest&collectionType=movies&refreshLibrary=true', dict(LibraryOptions=opts), True)
                    api('Library/Refresh', {}, True)
                    for n in range(80):
                        rows = api('Items?Recursive=true&IncludeItemTypes=Movie&Fields=MediaStreams', auth=True)['Items']
                        if len(rows) == 2 and all(r.get('RunTimeTicks', 0) > 0 for r in rows):
                            break
                        if n == 10:
                            api('Library/Refresh', {}, True)
                        time.sleep(1)
                    else:
                        raise TimeoutError('Scanning')
                    test = sp.run([str(exe), '--media-formats', url], cwd=work,
                                  env={**os.environ, 'LUMA_TEST_PASSWORD': password, 'DOTNET_ROOT': str(ROOT / '.tools')},
                                  timeout=180)
                    if (work / 'result.log').exists():
                        print((work / 'result.log').read_text(encoding='utf-8'))
                    test.check_returncode()
                finally:
                    if token:
                        try:
                            api('System/Shutdown', {}, True)
                        except Exception:
                            pass
                    try:
                        proc.wait(timeout=4)
                    except sp.TimeoutExpired:
                        proc.kill()
                        proc.wait()


if __name__ == '__main__':
    main()
