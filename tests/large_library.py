"""Drive the real Avalonia media wall against a disposable 100k-item HTTP catalogue."""
from pathlib import Path
import io, json, subprocess, shutil, tempfile, threading, time
from http.server import ThreadingHTTPServer, BaseHTTPRequestHandler
from urllib.parse import urlsplit, parse_qs
from PIL import Image

ROOT=Path(__file__).resolve().parents[1]
jpeg=io.BytesIO()
Image.new('RGB',(320,480),'#236395').save(jpeg,'JPEG')
class Catalogue(BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def handle(self):
        try:super().handle()
        except (ConnectionResetError,ConnectionAbortedError):pass
    def log_message(self,*args): pass
    def do_GET(self):
        u=urlsplit(self.path)
        q=parse_qs(u.query)
        if '/Images/' in u.path:
            content=jpeg.getvalue()
            kind='image/jpeg'
        elif u.path=='/Items':
            start=int(q.get('StartIndex',['0'])[0])
            limit=int(q['Limit'][0])
            if 'fail' in q and not self.server.failed:
                self.server.failed=True
                self.send_error(503)
                return
            if 'slow' in q: time.sleep(.5)
            total=100003 if 'small' not in q else 7
            rows=[dict(Id=f'{i:032x}',Name=f'影片 {i}',Type='Movie',ProductionYear=2025,
                       ImageTags={'Primary':str(i)},MediaStreams=[dict(Type='Video',Width=3840,Height=2160)],
                       UserData=dict(Played=False),CommunityRating=8.1)
                  for i in ([int(x,16) for x in q['Ids'][0].split(',')] if 'Ids' in q else range(start,min(total,start+min(limit,37))))]
            content=json.dumps(dict(TotalRecordCount=total,Items=rows)).encode()
            if 'Ids' not in q:self.server.offsets.append(start)
            kind='application/json'
        else:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header('Content-Type',kind)
        self.send_header('Content-Length',str(len(content)))
        self.end_headers()
        try:self.wfile.write(content)
        except OSError:pass

HOOK=r"""
        ShowInTaskbar=false;ShowActivated=false;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Position=new PixelPoint(-24000,-24000);
        Opened+=async(_,_)=>{
            void Log(string s)=>File.AppendAllText("wall.log",s+Environment.NewLine);
            async Task Until(Func<bool> check,string name){
                for(int j=0;j<200;j++){if(check())return;await Task.Delay(35);}
                throw new Exception(name);
            }
            try{
                Width=1280;Height=800;
                var secret=Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
                    Encoding.UTF8.GetBytes("fixture"),null,System.Security.Cryptography.DataProtectionScope.CurrentUser));
                var account=new Account(Environment.GetCommandLineArgs()[1],"fixture","Demo",secret,"fixture");
                vm.Select(account);Shell();
                Go(()=>Browse("大库","IncludeItemTypes=Movie"));
                MediaWall? Wall()=>scroll.GetVisualDescendants().OfType<MediaWall>().FirstOrDefault();
                await Until(()=>Wall()?.ActiveCards>0,"no cards");
                var w=Wall()!;
                Button Open(int i)=>w.Children.OfType<StackPanel>().Single(c=>Equals(c.Tag,i)).GetVisualDescendants()
                    .OfType<Button>().Single(b=>b.Name=="PosterOpen");
                void KeyPress(Button b,Key key)=>b.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=key});
                bool Has(int i)=>w.Children.OfType<StackPanel>().Any(c=>Equals(c.Tag,i));
                if(w.Total!=100003||!Open(0).Focus(NavigationMethod.Tab))throw new Exception("total/focus");
                KeyPress(Open(0),Key.End);
                await Until(()=>Has(100002)&&Open(100002).IsFocused,"end navigation");
                KeyPress(Open(100002),Key.Home);
                await Until(()=>Has(0)&&Open(0).IsFocused,"home navigation");
                await Until(()=>w.GetVisualDescendants().OfType<Image>().Any(i=>i.Source!=null),"image");
                Log("PASS End + Home, image decode, server-limited page size");
                for(int n=0;n<100;n++){
                    scroll.Offset=new(0,scroll.Extent.Height*((n*13)%101)/101);
                    await Task.Delay(12);
                }
                scroll.Offset=new(0,scroll.Extent.Height);
                await Until(()=>Has(100002)&&w.Pending==0,"fling final screen");
                Log("PASS 100 rapid scrollbar moves");
                int peak=0;
                var weak=new List<WeakReference>();
                long baseline=0;
                for(int n=1;n<=60;n++){
                    double pos=(scroll.Extent.Height-scroll.Viewport.Height)*((n*73)%101)/101;
                    scroll.Offset=new(0,pos);
                    await Task.Delay(130);
                    await Until(()=>w.Pending==0&&w.ActiveCards>0&&w.Children.OfType<StackPanel>().Any(c=>
                        c.TranslatePoint(default,scroll) is Point pt&&pt.Y>=0&&pt.Y<scroll.Viewport.Height),"jump "+n);
                    peak=Math.Max(peak,w.ActiveCards);
                    if(w.CachedPages>8||peak>65||posterStates.Count>480)throw new Exception("retention");
                    weak.Add(new WeakReference(w.Children.OfType<StackPanel>().Last()));
                    if(n%15==0){
                        long managed=GC.GetTotalMemory(true);
                        if(n==15)baseline=managed;
                        Log($"jump {n} active {w.ActiveCards}, pages {w.CachedPages}, state {posterStates.Count}, managed {managed/1048576} MiB, working set {Environment.WorkingSet/1048576} MiB");
                        if(managed>baseline+48*1048576)throw new Exception("managed growth");
                    }
                }
                // A bounded pool intentionally retains detached cards within a wall.
                // Verify their identity changes, then check collection after navigation.
                foreach(var card in w.Children.OfType<StackPanel>()){
                    var name=Avalonia.Automation.AutomationProperties.GetName(Open((int)card.Tag!));
                    if(name!="影片 "+card.Tag)throw new Exception("stale card "+name);
                }
                double saved=scroll.Offset.Y;
                await w.Downloads("test");
                await Until(()=>scroll.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="DownloadSelectionCount"),"batch picker");
                var counter=scroll.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="DownloadSelectionCount");
                if(int.Parse(counter.Text!.Split('/')[1].Trim().Split(' ')[0])<=480)throw new Exception("lost evicted batch entries");
                Log("PASS evicted pages available for batch selection "+counter.Text);
                Back();
                await Until(()=>Wall()?.ActiveCards>0&&Math.Abs(scroll.Offset.Y-saved)<3,"batch back");
                w=Wall()!;
                Go(()=>Task.CompletedTask);await Task.Delay(250);Back();
                await Until(()=>Wall()?.ActiveCards>0&&Math.Abs(scroll.Offset.Y-saved)<3,"deep back");
                w=Wall()!;
                await Until(()=>w.Children.OfType<StackPanel>().Any(c=>c.TranslatePoint(default,scroll) is Point pt&&pt.Y>=0&&pt.Y<scroll.Viewport.Height),"deep card");
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                if(weak.Take(45).Count(r=>r.IsAlive)>3)throw new Exception("old wall controls retained");
                Log($"PASS deep return, peak {peak} cards, collected old controls");
                var slow=w.Reset("Items?slow=1");
                await Task.Delay(70);
                await w.Reset("Items?small=1");
                await slow;await Task.Delay(600);
                if(w.Total!=7||w.ActiveCards!=7)throw new Exception("stale");
                await w.Reset("Items?fail=1");
                var retry=w.Children.OfType<Button>().Single(b=>b.Name=="BrowseMore");
                if(!retry.IsVisible||!retry.IsEnabled)throw new Exception("retry button");
                retry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Until(()=>w.Total==100003&&w.ActiveCards>0,"retry");
                Log("PASS stale request and retry");
            }catch(Exception e){Log("FAIL "+e);}
            finally{Environment.Exit(0);}
        };
"""

def run(server):
    with tempfile.TemporaryDirectory(dir=ROOT/'.tools',ignore_cleanup_errors=True) as td:
        work=Path(td)
        for p in (ROOT/'src').iterdir():
            if p.is_file():shutil.copyfile(p,work/p.name)
        def patch(file,old,new):
            p=work/file
            s=p.read_text('utf-8-sig')
            assert old in s
            p.write_text(s.replace(old,new,1),'utf8')
        patch('Server.cs','Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.CurrentDirectory')
        patch('Luma.csproj','../.tools/mpv/','../mpv/')
        patch('App.cs','namespace Luma;','using Avalonia.VisualTree;\nnamespace Luma;')
        patch('App.cs','Closed+=(_,_)=>{page.Cancel();',HOOK+'\n        Closed+=(_,_)=>{page.Cancel();')
        subprocess.run([ROOT/'.tools/dotnet.exe','build',work,'--source',ROOT/'.tools/feed','--self-contained'],check=True)
        subprocess.run([work/'bin/Debug/net10.0-windows/win-x64/Luma.exe',f'http://127.0.0.1:{server.server_port}/'],cwd=work,timeout=100,check=True)
        status=(work/'wall.log').read_text('utf8')
        print(status)
        assert 'FAIL' not in status and 'PASS stale' in status
        assert max(server.offsets)>99990 and len(server.offsets)<400,server.offsets

if __name__=='__main__':
    with ThreadingHTTPServer(('127.0.0.1',0),Catalogue) as server:
        server.failed=False
        server.offsets=[]
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:run(server)
        finally:server.shutdown()
