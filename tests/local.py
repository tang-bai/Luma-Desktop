"""Run a disposable Jellyfin 12.4 instance and exercise Luma (Windows x64)."""
from pathlib import Path
import json, os, secrets, socket, subprocess as sp, sys, time, tempfile
from urllib import request, error

ROOT=Path(__file__).resolve().parents[1]
JF=ROOT/'.tools/j2/jellyfin'
CLIENT=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/'src/bin/Debug/net10.0-windows/Luma.exe'
opener=request.build_opener(request.ProxyHandler({}))
token=''
password=secrets.token_urlsafe(18)
def api(path, data=None, auth=False):
    head={'Content-Type':'application/json','Authorization':'MediaBrowser Client="Luma Test", Device="Windows", DeviceId="test-fixture", Version="1"'+ (', Token="'+token+'"' if auth else '')}
    body=None if data is None else json.dumps(data).encode()
    req=request.Request(url+path,body,head)
    try:
        with opener.open(req, timeout=8) as res:
            result=res.read()
            return json.loads(result) if result else None
    except error.HTTPError as ex:
        if ex.code!=503: print('status',path.split('?')[0],ex.code,flush=True)
        raise
def setup(work):
    global token
    for _ in range(80):
        if proc.poll() is not None:
            raise RuntimeError("Server stopped")
        try:
            info=api("System/Info/Public")
            if info.get("Version") and not info.get("StartupWizardCompleted",True):
                break
        except (error.URLError,ValueError):
            pass
        time.sleep(1)
    else: raise TimeoutError("Startup")
    print("Jellyfin",info["Version"],flush=True)
    api("Startup/Configuration",dict(UICulture="en-US",MetadataCountryCode="US",PreferredMetadataLanguage="en"))
    api("Startup/User")
    api("Startup/User",dict(Name="LumaSmoke",Password=password))
    api("Startup/RemoteAccess",dict(EnableRemoteAccess=False,EnableAutomaticPortMapping=False))
    api("Startup/Complete",{})
    login=api('Users/AuthenticateByName',dict(Username='LumaSmoke',Pw=password))
    token=login['AccessToken']
    path=work/'movies'
    path.mkdir()
    file=path/'Luma Test 测试 (2025).mkv'
    sp.run([str(JF/'ffmpeg.exe'),'-v','error','-f','lavfi','-i','testsrc2=size=320x180:rate=8','-f','lavfi','-i','anullsrc=r=16000:cl=mono','-t','380','-c:v','libx264','-preset','ultrafast','-threads','2','-g','16','-c:a','aac',str(file)],check=True)
    file.with_suffix('.en.srt').write_text('1\n00:00:00,100 --> 00:00:03,000\nLuma Test\n', encoding="utf-8")
    opts=dict(EnableInternetProviders=False,EnableRealtimeMonitor=False,EnableChapterImageExtraction=False,DisabledLocalMetadataReaders=[],TypeOptions=[dict(Type='Movie',MetadataFetchers=[],ImageFetchers=[])],PathInfos=[dict(Path=str(path))])
    api('Library/VirtualFolders?name=Luma&collectionType=movies&refreshLibrary=true',dict(LibraryOptions=opts),True)
    shows=work/'shows'
    season=shows/'Luma Demo'/'Season 01'
    season.mkdir(parents=True)
    for number in (1,2):
        os.link(file,season/f'Luma Demo S01E{number:02}.mkv')
    opts.update(TypeOptions=[dict(Type=kind,MetadataFetchers=[],ImageFetchers=[]) for kind in ('Series','Season','Episode')],PathInfos=[dict(Path=str(shows))])
    api('Library/VirtualFolders?name=Shows&collectionType=tvshows&refreshLibrary=true',dict(LibraryOptions=opts),True)
    api('Library/Refresh',{},True)
    for _ in range(80):
        rows=api("Items?Recursive=true&IncludeItemTypes=Movie",auth=True)["Items"]
        if rows and rows[0].get('RunTimeTicks',0)>0 and len(api("Items?Recursive=true&IncludeItemTypes=Episode",auth=True)["Items"])==2: break
        if _==10: api('Library/Refresh',{},True)
        time.sleep(1)
    else: raise TimeoutError("Scanning")
    print("Fixture ready",flush=True)

with socket.socket() as s:
    s.bind(('127.0.0.1',0))
    port=s.getsockname()[1]
url=f"http://127.0.0.1:{port}/"
with tempfile.TemporaryDirectory(prefix='luma-test-', ignore_cleanup_errors=True) as d:
    work=Path(d)
    config=work/'config'
    config.mkdir()
    (config/'network.xml').write_text(f'''<NetworkConfiguration>
    <InternalHttpPort>{port}</InternalHttpPort><PublicHttpPort>{port}</PublicHttpPort>
    <EnableIPv4>true</EnableIPv4><EnableIPv6>false</EnableIPv6>
    <EnableRemoteAccess>false</EnableRemoteAccess><AutoDiscovery>false</AutoDiscovery>
    <EnableUPnP>false</EnableUPnP><EnableHttps>false</EnableHttps>
    <LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>
    </NetworkConfiguration>''',encoding='utf8')
    with (work/'jf.log').open("wb") as log:
        proc=sp.Popen([str(JF/'jellyfin.exe'),'--datadir',d,'--configdir',str(config),'--ffmpeg',str(JF/'ffmpeg.exe'),'--nowebclient','--nonetchange'],cwd=work,stdout=log,stderr=log,creationflags=sp.CREATE_NO_WINDOW)
        try:
            setup(work)
            test=sp.run([str(CLIENT),"--verify-local",url],cwd=work,env={**os.environ,"LUMA_TEST_PASSWORD":password,"DOTNET_ROOT":str(ROOT/'.tools')},timeout=90)
            if (work/'result.log').exists():
                print((work/'result.log').read_text(encoding='utf-8'))
            test.check_returncode()
        finally:
            if token:
                try: api('System/Shutdown',{},True)
                except Exception: pass
            try: proc.wait(timeout=4)
            except sp.TimeoutExpired:
                proc.kill()
                proc.wait()

