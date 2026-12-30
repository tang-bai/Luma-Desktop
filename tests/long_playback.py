"""Long-running continuous playback, memory/handle stability, and auto-advance test.

Run: py tests/long_playback.py (series) or py tests/long_playback.py --movie
LUMA_LONG_SECONDS defaults to 300 for three episodes or 7200 for a full movie.
The movie uses an uninterrupted timeline, plays at 1x, and must reach EOF without seeking.
Opt in with --public-hls to play a fixed 600-second, video-only Apple test
stream through the disposable Jellyfin server. No personal account is used.
"""
from pathlib import Path
import argparse, json, os, secrets, shutil, socket, subprocess as sp, tempfile, time
from urllib import error, request

HERE = Path(__file__).resolve().parent
ROOT = next(p for p in HERE.parents if (p / 'src/Luma.csproj').exists())
JF = ROOT / '.tools/j2/jellyfin'
parser = argparse.ArgumentParser(description=__doc__)
modes = parser.add_mutually_exclusive_group()
modes.add_argument('--movie', action='store_true', help='Generated H.264 movie with silent AAC')
modes.add_argument('--public-hls', action='store_true', help='Requires internet access and a working Jellyfin transcoder')
args = parser.parse_args()
PUBLIC_HLS = args.public_hls
MOVIE = args.movie or PUBLIC_HLS
LONG_SECONDS = 600 if PUBLIC_HLS else int(os.getenv('LUMA_LONG_SECONDS', '7200' if MOVIE else '300'))
if LONG_SECONDS < (360 if MOVIE else 30):
    parser.error('minimum duration is 360s for the movie or 30s for the series')

hook = r"""
        ShowInTaskbar=false;
        ShowActivated=false;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Position=new PixelPoint(-20000,-20000);
        Opened+=async(_,_)=>{
            try{
                var account=await Server.Login(Environment.GetCommandLineArgs()[2],"LumaSmoke",Environment.GetEnvironmentVariable("LUMA_TEST_PASSWORD")!);
                vm.Select(account);
                bool movie=Environment.GetEnvironmentVariable("LUMA_MOVIE")=="1";
                bool publicHls=Environment.GetEnvironmentVariable("LUMA_PUBLIC_HLS")=="1";
                var kind=movie?"Movie":"Episode";
                var episodes=(await Api.List(Api.Query($"IncludeItemTypes={kind}&SortBy=IndexNumber"))).OrderBy(i=>i.IndexNumber).ToArray();
                if(episodes.Length!=(movie?1:3))throw new Exception($"unexpected {kind} count {episodes.Length}");
                var windows=((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Windows;
                void Log(string s){
                    File.AppendAllText("result.log",s+"\n");
                    if(Environment.GetEnvironmentVariable("LUMA_LONG_LOG") is string log)File.AppendAllText(log,s+"\n");
                }
                async Task Wait(Func<bool> condition,string step,int ticks=300){
                    for(int i=0;i<ticks;i++){
                        if(condition())return;
                        await Task.Delay(100);
                    }
                    throw new Exception("timeout waiting for "+step);
                }
                async Task WaitPlayed(Item ep,string label){
                    for(int i=0;i<150;i++){
                        var detail=await Api.Detail(ep.Id);
                        if(detail.UserData?.Played==true)return;
                        await Task.Delay(200);
                    }
                    var last=await Api.Detail(ep.Id);
                    throw new Exception($"{label} not marked Played (Start={last.Start}, Played={last.UserData?.Played})");
                }
                Window Dialog()=>windows.Single(w=>w!=this&&w.Title!="Luma controls");

                var longSeconds=int.Parse(Environment.GetEnvironmentVariable("LUMA_LONG_SECONDS")??"300");
                var wall=System.Diagnostics.Stopwatch.StartNew();
                var run=Play(episodes[0]);
                await Wait(()=>probe!=null&&probe.Num("time-pos")>0.5,"initial playback",300);
                var playback=probe!;
                var player=Dialog();
                using var proc=System.Diagnostics.Process.GetCurrentProcess();
                proc.Refresh();
                double baseWs=proc.WorkingSet64/(1024.0*1024.0);
                double basePriv=proc.PrivateMemorySize64/(1024.0*1024.0);
                int baseHandles=proc.HandleCount;
                double baseDrops=playback.Num("frame-drop-count");
                double baseAvsync=playback.Num("avsync");
                double prevPos=playback.Num("time-pos");
                Log($"BASELINE pos={prevPos:F2}s ws={baseWs:F1}MiB priv={basePriv:F1}MiB handles={baseHandles} drops={baseDrops:0} avsync={baseAvsync:F4}");

                double e01Duration=playback.Num("duration");
                // A remote source has to open before its media clock can start.
                // Keep startup in the original local movie's elapsed-time check.
                double startup=publicHls?wall.Elapsed.TotalSeconds-prevPos:0;
                if(movie&&(Math.Abs(e01Duration-longSeconds)>1||prevPos>5||playback.Num("width")!=(publicHls?1280:1920)||
                    playback.Num("height")!=(publicHls?720:1080)||playback.Get("current-vo")!="gpu-next"))
                    throw new Exception("unexpected movie timeline or renderer");
                if(movie&&probeTranscode!=publicHls)throw new Exception("unexpected playback method");
                if(publicHls&&(startup>30||playback.Num("cache-secs")!=60||
                    playback.Num("demuxer-max-bytes")!=40*1048576||playback.Num("demuxer-max-back-bytes")!=12*1048576))
                    throw new Exception("unexpected HLS startup or cache limits");
                if(publicHls)Log($"HLS remote startup={startup:F2}s via Jellyfin transcode");
                Log($"STREAM kind={kind} length={e01Duration:F2}s video={playback.Get("width")}x{playback.Get("height")} vo={playback.Get("current-vo")} hw={playback.Get("hwdec-current")} audio={playback.Get("audio-codec-name")}");
                double minResumePos=e01Duration>0?e01Duration*0.05:18.0;
                double prevServerPos=0;
                int elapsed=0;
                double maxWs=baseWs;
                // Stop sampling just before EOF so the player's normal disposal cannot race the probe.
                double peakSync=Math.Abs(baseAvsync),peakDrops=baseDrops,peakDecodedDrops=playback.Num("decoder-frame-drop-count");
                double peakServer=0,peakPrivate=basePriv,peakBuffer=0,peakLag=0;
                int peakHandles=baseHandles;
                int samples=0;
                while(movie?prevPos<e01Duration-18:elapsed<longSeconds){
                    int step=Math.Min(15,longSeconds-elapsed);
                    if(movie)step=15;
                    await Task.Delay(step*1000);
                    elapsed+=step;
                    proc.Refresh();
                    double nowPos=playback.Num("time-pos");
                    double delta=nowPos-prevPos;
                    double ws=proc.WorkingSet64/(1024.0*1024.0);
                    double priv=proc.PrivateMemorySize64/(1024.0*1024.0);
                    int handles=proc.HandleCount;
                    double drops=playback.Num("frame-drop-count");
                    double avsync=playback.Num("avsync");
                    var detail=await Api.Detail(episodes[0].Id);
                    double serverPos=detail.Start/1e7;
                    peakServer=Math.Max(peakServer,serverPos);
                    peakSync=Math.Max(peakSync,Math.Abs(avsync));
                    peakDrops=Math.Max(peakDrops,drops);
                    peakDecodedDrops=Math.Max(peakDecodedDrops,playback.Num("decoder-frame-drop-count"));
                    peakHandles=Math.Max(peakHandles,handles);
                    peakPrivate=Math.Max(peakPrivate,priv);
                    samples++;
                    if(movie&&(Math.Abs(playback.Num("speed")-1)>.001||Math.Abs(nowPos-(wall.Elapsed.TotalSeconds-startup))>10))
                        throw new Exception("playback clock diverged from real time");
                    if(publicHls){
                        double buffer=playback.Num("demuxer-cache-duration");
                        peakBuffer=Math.Max(peakBuffer,buffer);
                        Log($"BUFFER position={nowPos:F2}s ahead={buffer:F2}s");
                        if(!probeTranscode||buffer>65)throw new Exception("unexpected HLS prefetch");
                    }
                    double wsGrowth=ws-baseWs;
                    if(ws>maxWs)maxWs=ws;
                    Log($"SAMPLE t={elapsed}s pos={nowPos:F2}s (+{delta:F2}s) ws={ws:F1}MiB (d{wsGrowth:+0.0;-0.0;0.0}) priv={priv:F1}MiB handles={handles} drops={drops:0} avsync={avsync:F4} server={serverPos:F1}s");
                    double minDelta=step==15?10.0:step*(10.0/15.0);
                    if(delta<minDelta)
                        throw new Exception($"stall at {elapsed}s: pos={nowPos:F2}s prev={prevPos:F2}s delta={delta:F2}s pause={playback.Get("pause")}");
                    if(wsGrowth>=150.0)
                        throw new Exception($"WorkingSet growth exceeded 150 MiB at {elapsed}s: base={baseWs:F1}MiB now={ws:F1}MiB growth={wsGrowth:F1}MiB");
                    if(movie&&nowPos>=e01Duration*.90){
                        // Jellyfin clears the resume point once its watched threshold is reached.
                        if(serverPos<=0&&detail.UserData?.Played!=true)throw new Exception("lost resume before watched");
                    }else if(prevServerPos<=0){
                        if(nowPos>=minResumePos+15&&serverPos<=0)
                            throw new Exception($"server progress did not start by {elapsed}s: pos={nowPos:F1}s minResume={minResumePos:F1}s server={serverPos:F1}s");
                    }else if(step>=12&&serverPos<=prevServerPos){
                        throw new Exception($"server progress did not advance at {elapsed}s: prev={prevServerPos:F1}s now={serverPos:F1}s");
                    }
                    if(movie&&nowPos<e01Duration*.90&&serverPos>0){
                        double lag=nowPos-serverPos;
                        peakLag=Math.Max(peakLag,lag);
                        if(lag>15||lag< -1)
                            throw new Exception($"server progress out of range at {elapsed}s: lag={lag:F2}s");
                    }
                    prevPos=nowPos;
                    prevServerPos=serverPos;
                }
                if(movie){
                    if(await Task.WhenAny(run,Task.Delay(45000))!=run)throw new Exception("movie did not end naturally");
                    await run;
                    double seconds=wall.Elapsed.TotalSeconds;
                    await WaitPlayed(episodes[0],"movie");
                    var last=await Api.Detail(episodes[0].Id);
                    if(probeEnd!=0||Math.Abs(seconds-startup-longSeconds)>12||peakServer<e01Duration*.85||last.Start!=0||
                        reportErrors!=0||startCount!=1||stopCount!=1||
                        peakDrops+peakDecodedDrops>e01Duration*24*.01||peakSync>0.25)
                        throw new Exception($"movie verification failed end={probeEnd} wall={seconds:F2} progress={peakServer:F1} resume={last.Start} drops={peakDrops}+{peakDecodedDrops} avsync={peakSync:F4} errors={reportErrors} starts={startCount} stops={stopCount}");
                    Log($"PASS  Progress reports acknowledged={reportCount} failed={reportErrors} starts={startCount} stops={stopCount} maxLag={peakLag:F2}s");
                    if(publicHls)Log($"PASS  Public HLS through Jellyfin, maxAhead={peakBuffer:F2}s duration={seconds-startup:F2}s");
                    Log($"PASS  Movie natural EOF wall={seconds:F2}s samples={samples} peakWs={maxWs:F1}MiB peakPrivate={peakPrivate:F1}MiB peakHandles={peakHandles} peakAvsync={peakSync:F4} renderDrops={peakDrops} decoderDrops={peakDecodedDrops} peakServer={peakServer:F1}s played=true resume=0");
                    Environment.Exit(0);
                }
                Log($"PASS  Continuous playback {longSeconds}s (maxWs={maxWs:F1}MiB, growth={maxWs-baseWs:F1}MiB, server={prevServerPos:F1}s)");
                if(e01Duration<=10)throw new Exception($"unexpected E01 duration {e01Duration:F2}s");
                double seekTarget=e01Duration-6;
                playback.Cmd("seek",seekTarget.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture),"absolute+exact");
                await Wait(()=>playback.Num("time-pos")>=seekTarget-1,"seek E01 near end",150);
                await Wait(()=>player.Title==episodes[1].Title&&playback.Num("time-pos") is >0 and <15,"auto transition E01->E02",300);
                await WaitPlayed(episodes[0],"E01");
                Log("PASS  E01 auto-transition to E02 and E01 marked Played");

                await Wait(()=>player.Title==episodes[2].Title&&playback.Num("time-pos") is >0 and <15,"auto transition E02->E03",650);
                await WaitPlayed(episodes[1],"E02");
                Log("PASS  E02 auto-transition to E03 and E02 marked Played");

                var completed=await Task.WhenAny(run,Task.Delay(65000));
                if(completed!=run)throw new Exception("player dialog did not close automatically after E03");
                await run;
                await WaitPlayed(episodes[2],"E03");
                Log("PASS  E03 auto-close and E03 marked Played");

                Environment.Exit(0);
            }catch(Exception e){
                File.AppendAllLines("result.log",recentReports);
                File.AppendAllText("result.log",e.GetType().Name+" "+e.Message+"\n"+e.StackTrace+"\n");
                Environment.Exit(1);
            }
        };
"""

opener = request.build_opener(request.ProxyHandler({}))
token = ''
password = secrets.token_urlsafe(18)


def api(path, data=None, auth=False):
    head = {
        'Content-Type': 'application/json',
        'Authorization': 'MediaBrowser Client="Luma Test", Device="Windows", DeviceId="long-playback-fixture", Version="1"'
        + (', Token="' + token + '"' if auth else ''),
    }
    body = None if data is None else json.dumps(data).encode()
    req = request.Request(url + path, body, head)
    try:
        with opener.open(req, timeout=8) as res:
            result = res.read()
            return json.loads(result) if result else None
    except error.HTTPError as ex:
        if ex.code != 503:
            print('status', path.split('?')[0], ex.code, flush=True)
        raise


def make_video(dest: Path, duration: int):
    sp.run([
        str(JF / 'ffmpeg.exe'), '-v', 'error',
        '-f', 'lavfi', '-i', 'testsrc2=size=640x360:rate=15',
        '-f', 'lavfi', '-i', 'anullsrc=r=48000:cl=stereo',
        '-t', str(duration),
        '-c:v', 'libx264', '-preset', 'ultrafast', '-threads', '2', '-g', '30',
        '-c:a', 'aac',
        str(dest),
    ], check=True)


def make_movie(dest: Path):
    # Repeat only the encoded video input. Mux a single continuous, silent AAC track.
    clip = dest.parent.parent / 'source.mp4'
    exe = str(JF / 'ffmpeg.exe')
    sp.run([exe, '-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=1920x1080:rate=24',
            '-t', '60', '-c:v', 'libx264', '-threads', '4', '-preset', 'veryfast',
            '-b:v', '2800k', '-maxrate', '4M', '-bufsize', '6M', '-g', '48', str(clip)], check=True)
    sp.run([exe, '-v', 'error', '-stream_loop', '-1', '-i', str(clip),
            '-f', 'lavfi', '-i', 'anullsrc=r=48000:cl=stereo', '-t', str(LONG_SECONDS),
            '-c:v', 'copy', '-c:a', 'aac', str(dest)], check=True)
    print('Movie fixture: 1080p24 H.264, AAC silence,', LONG_SECONDS, 's,', dest.stat().st_size, 'bytes', flush=True)


def setup(work: Path):
    global token
    for _ in range(80):
        if proc.poll() is not None:
            raise RuntimeError("Server stopped")
        try:
            info = api("System/Info/Public")
            if info.get("Version") and not info.get("StartupWizardCompleted", True):
                break
        except (error.URLError, ValueError):
            pass
        time.sleep(1)
    else:
        raise TimeoutError("Startup")
    print("Jellyfin", info["Version"], flush=True)
    api("Startup/Configuration", dict(UICulture="en-US", MetadataCountryCode="US", PreferredMetadataLanguage="en"))
    api("Startup/User")
    api("Startup/User", dict(Name="LumaSmoke", Password=password))
    api("Startup/RemoteAccess", dict(EnableRemoteAccess=False, EnableAutomaticPortMapping=False))
    api("Startup/Complete", {})
    login = api('Users/AuthenticateByName', dict(Username='LumaSmoke', Pw=password))
    token = login['AccessToken']

    shows = work / ('movies' if MOVIE else 'shows')
    if MOVIE:
        shows.mkdir()
        if PUBLIC_HLS:
            # Jellyfin fetches the public video, Luma only authenticates to the local server.
            (shows / 'Luma HLS Test (2026).strm').write_text(
                'https://devstreaming-cdn.apple.com/videos/streaming/examples/bipbop_adv_example_hevc/v6/prog_index.m3u8',
                encoding='utf8')
        else:
            make_movie(shows / 'Luma 长片验收 (2026).mkv')
    else:
        season = shows / 'Luma LongRun' / 'Season 01'
        season.mkdir(parents=True)
        e01 = season / 'Luma LongRun S01E01.mkv'
        e02 = season / 'Luma LongRun S01E02.mkv'
        e03 = season / 'Luma LongRun S01E03.mkv'
        make_video(e01, max(360, LONG_SECONDS+60))
        make_video(e02, 35)
        os.link(e02, e03)

    opts = dict(
        EnableInternetProviders=False,
        EnableRealtimeMonitor=False,
        EnableChapterImageExtraction=False,
        DisabledLocalMetadataReaders=[],
        TypeOptions=[dict(Type=kind, MetadataFetchers=[], ImageFetchers=[]) for kind in (['Movie'] if MOVIE else ['Series', 'Season', 'Episode'])],
        PathInfos=[dict(Path=str(shows))],
    )
    collection = 'movies' if MOVIE else 'tvshows'
    category = 'Movie' if MOVIE else 'Episode'
    api(f'Library/VirtualFolders?name=Test&collectionType={collection}&refreshLibrary=true', dict(LibraryOptions=opts), True)
    api('Library/Refresh', {}, True)
    for i in range(80):
        rows = api(f"Items?Recursive=true&IncludeItemTypes={category}", auth=True)["Items"]
        # An external .strm may have no runtime until the server opens the stream.
        if len(rows) == (1 if MOVIE else 3) and (PUBLIC_HLS or all(r.get('RunTimeTicks', 0) > 0 for r in rows)):
            break
        if i == 10:
            api('Library/Refresh', {}, True)
        time.sleep(1)
    else:
        raise TimeoutError("Scanning")
    print("Fixture ready", flush=True)


with tempfile.TemporaryDirectory(prefix='long-playback-', dir=ROOT / '.tools', ignore_cleanup_errors=True) as td:
    tmp = Path(td)
    shutil.copytree(ROOT/'src/assets',tmp/'assets')
    for p in (ROOT / 'src').iterdir():
        if p.is_file():
            shutil.copy2(p, tmp / p.name)

    def patch(name, old, new):
        p = tmp / name
        s = p.read_text(encoding='utf-8-sig')
        assert s.count(old) == 1, f"{name}: expected 1 match for {old!r}, got {s.count(old)}"
        p.write_text(s.replace(old, new), encoding='utf8')

    patch('Luma.csproj', '../.tools/mpv/', '../mpv/')
    patch('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'Environment.CurrentDirectory')
    # Only instrument the disposable client. Keep request URLs and credentials out of diagnostics.
    patch('App.cs', 'public MainWindow(){', r'''Mpv? probe;
    bool probeTranscode;
    int? probeEnd;
    int reportCount,reportErrors,startCount,stopCount;
    readonly Queue<string> recentReports=new();
    void TraceReport(string message){
        if(recentReports.Count==8)recentReports.Dequeue();
        recentReports.Enqueue($"REPORT {DateTime.UtcNow:HH:mm:ss.fff} {message}");
    }
    public MainWindow(){''')
    patch('Player.cs', 'await api.Report(media,source,pos,pause,suffix);', r'''
                TraceReport($"send {suffix} {pos/1e7:F2}s");
                try{
                    await api.Report(media,source,pos,pause,suffix);
                    reportCount++;
                    if(suffix=="")startCount++;
                    if(suffix=="/Stopped")stopCount++;
                    TraceReport($"ack {suffix} {pos/1e7:F2}s");
                }catch(Exception ex){
                    reportErrors++;
                    TraceReport($"fail {suffix} {pos/1e7:F2}s {ex.GetType().Name} {(ex as HttpRequestException)?.StatusCode}");
                    throw;
                }''')
    patch('App.cs', 'Closed+=(_,_)=>{page.Cancel();', hook + '\n        Closed+=(_,_)=>{page.Cancel();')
    patch('Player.cs', 'WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark',
          'WindowStartupLocation=WindowStartupLocation.Manual,Position=new PixelPoint(-20000,-20000),ShowActivated=false,ShowInTaskbar=false,RequestedThemeVariant=ThemeVariant.Dark')
    patch('Player.cs', 'mpv=new(screen.Handle,local?"":api.Account.Token);', 'mpv=new(screen.Handle,local?"":api.Account.Token);probe=mpv;')
    patch('Player.cs', 'plan=source;', 'plan=source;probeTranscode=source.Transcode;probeEnd=null;')
    patch('Player.cs', 'var (ready,end,restarted)=mpv.Poll();',
          'var (ready,end,restarted)=mpv.Poll();if(end!=null)probeEnd=end;')

    sp.run([str(ROOT / '.tools/dotnet.exe'), 'build', str(tmp), '-c', 'Release', '--source', str(ROOT / '.tools/feed')], check=True)
    exe = tmp / 'bin/Release/net10.0-windows/win-x64/Luma.exe'

    with socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        port = s.getsockname()[1]
    url = f"http://127.0.0.1:{port}/"

    with tempfile.TemporaryDirectory(prefix='luma-long-', ignore_cleanup_errors=True) as d:
        work = Path(d)
        config = work / 'config'
        config.mkdir()
        (config / 'network.xml').write_text(f'''<NetworkConfiguration>
    <InternalHttpPort>{port}</InternalHttpPort><PublicHttpPort>{port}</PublicHttpPort>
    <EnableIPv4>true</EnableIPv4><EnableIPv6>false</EnableIPv6>
    <EnableRemoteAccess>false</EnableRemoteAccess><AutoDiscovery>false</AutoDiscovery>
    <EnableUPnP>false</EnableUPnP><EnableHttps>false</EnableHttps>
    <LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>
    </NetworkConfiguration>''', encoding='utf8')
        with (work / 'jf.log').open("wb") as log:
            proc = sp.Popen(
                [str(JF / 'jellyfin.exe'), '--datadir', d, '--configdir', str(config), '--ffmpeg', str(JF / 'ffmpeg.exe'), '--nowebclient', '--nonetchange'],
                cwd=work, stdout=log, stderr=log, creationflags=sp.CREATE_NO_WINDOW,
            )
            try:
                setup(work)
                test = sp.run(
                    [str(exe), "--long-playback", url],
                    cwd=work,
                    env={**os.environ, "LUMA_TEST_PASSWORD": password, "LUMA_MOVIE": str(int(MOVIE)),
                         "LUMA_PUBLIC_HLS": str(int(PUBLIC_HLS)), "LUMA_LONG_SECONDS": str(LONG_SECONDS),
                         "DOTNET_ROOT": str(ROOT / '.tools')},
                    timeout=LONG_SECONDS + 240,
                )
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
