"""Loopback plugin, offline replay, and a windowless Avalonia danmaku stress test."""
import gzip
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading

ROOT = Path(__file__).resolve().parents[1]
requests = []
clip = 'a' * 32


class Plugin(BaseHTTPRequestHandler):
    def do_GET(self):
        requests.append((self.path, 'Token="fixture"' in self.headers.get('Authorization', '')))
        status, body, headers = 404, b'', {}
        if self.path == '/proxy/plugin/danmu/raw/' + clip:
            status = 200
            body = gzip.compress((' ' * 300 + '{"Data":{"Comments":[{"p":"3,5,255,user","m":"测试"}]}}').encode('utf-16'))
            headers['Content-Encoding'] = 'gzip'
        elif self.path.startswith('/proxy/api/danmu/'):
            key = self.path.split('/')[4]
            if key.isdecimal():
                status = int(key)
                if status == 302:
                    headers['Location'] = '/redirect'
            elif key == 'html':
                status, headers['Content-Type'] = 200, 'text/html'
            elif key == 'large':
                status, headers['Content-Length'] = 200, str(17 * 1024 * 1024)
            elif key == 'compressed':
                status, headers['Content-Encoding'] = 200, 'gzip'
                body = gzip.compress(b' ' * (17 * 1024 * 1024))
            elif key == 'xml':
                status, body = 200, b'<i><d p="1,1,25,123,0">ok</d></i>'
        self.send_response(status)
        headers.setdefault('Content-Length', str(len(body)))
        for name, value in headers.items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(body)


CHECK = r'''
using System.Diagnostics;
using System.Security.Cryptography;
using System.Xml;
namespace Luma;

sealed partial class DownloadQueue {
    public Task TestExtras(Item item)=>DownloadExtras(item,Stem(item.Id),default);
}

partial class MainWindow {
    public static void Stress(DanmakuCue[] cues){
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
        var owner=new Window();
        var canvas=new Canvas();
        canvas.Measure(new Size(1920,1080));
        canvas.Arrange(new Rect(0,0,1920,1080));
        double now=0;
        var state=new CommentSession(owner,canvas,()=>now,null){cues=cues};
        state.Tick();
        if(canvas.Children.Count==0)throw new Exception("first cue");
        var transform=(TranslateTransform)canvas.Children[0].RenderTransform!;
        var x=transform.X;
        now=.025;state.Tick();
        if(transform.X>=x)throw new Exception("movement");
        x=transform.X;state.Tick();
        if(transform.X!=x)throw new Exception("pause");
        int peak=0;
        var timer=Stopwatch.StartNew();
        for(int frame=0;frame<400;frame++){
            now=frame*.025;
            state.Tick();
            peak=Math.Max(peak,canvas.Children.Count);
        }
        if(peak>120||peak==0)throw new Exception("live limit");
        foreach(double seek in new[]{90d,12d,104d,20d,0d}){
            now=seek;state.Tick();
            if(canvas.Children.Count is <1 or >60)throw new Exception("seek");
        }
        state.Clear();
        if(canvas.Children.Count!=0)throw new Exception("clear");
        Console.WriteLine($"PASS 400 ticks + 5 seeks {timer.ElapsedMilliseconds} ms, peak {peak} labels, pause, motion, clear");
        owner.Close();
    }
}

static class DanmakuCheck {
    static void Assert(bool ok,string name){if(!ok)throw new Exception(name);}
    static DanmakuCue[] Parse(string s)=>DanmakuCue.Read(Encoding.UTF8.GetBytes(s),out _);
    static void Throws<T>(Action f) where T:Exception{
        try{f();}catch(T){return;}
        throw new Exception("expected "+typeof(T).Name);
    }
    static async Task Network(string root){
        var secret=Convert.ToBase64String(ProtectedData.Protect("fixture"u8.ToArray(),null,DataProtectionScope.CurrentUser));
        var account=new Account(root,"test","test",secret,"unit");
        using var api=new Server(account);
        var id=new string('a',32);
        var result=await api.Danmaku(id,default);
        Assert(DanmakuCue.Read(result,out var xml).Single()==new DanmakuCue(3,5,255,"测试")&&!xml,"alternate route");
        Assert(DanmakuCue.Read(await api.Danmaku("xml",default),out xml).Single().Rgb==123&&xml,"xml");
        foreach(int status in new[]{401,403,302,404,500}){
            try{await api.Danmaku(status.ToString(),default);throw new Exception("missing HTTP error");}
            catch(HttpRequestException ex) when((int?)ex.StatusCode==status){}
        }
        foreach(var kind in new[]{"large","compressed","html"}){
            try{await api.Danmaku(kind,default);throw new Exception("expected invalid "+kind);}
            catch(InvalidDataException){}
        }
        try{await api.Danmaku("cancel",new CancellationToken(true));throw new Exception("cancel");}
        catch(OperationCanceledException){}
        using var queue=new DownloadQueue(account,AppContext.BaseDirectory);
        var item=JsonSerializer.Deserialize<Item>("""{"Type":"Movie","MediaStreams":[]}""")! with {Id=id};
        await queue.TestExtras(item);
        var saved=queue.Extras(id);
        Assert(saved.DanmakuPath?.EndsWith(".json")==true&&DanmakuCue.Read(saved.DanmakuPath).Single().Text=="测试","offline");
        Console.WriteLine("PASS proxy, primary, fallback, auth, redirect rejection, cancellation, HTML, compressed and declared size limits, offline replay");
    }
    [STAThread] static void Main(string[] args){
        Network(args[0]).GetAwaiter().GetResult();
        var data=Parse("""[[{"c":"2,123,4,25,a","m":"ac"}], [{"progress":200,"content":"b","mode":6,"color":"#123456"}], [1,1,55,"author","d"], [1,"pair"],{"time":0,"text":"x","mode":7}]""");
        Assert(data.Length==4&&data[0]==new DanmakuCue(.2,6,0x123456,"b")&&data[1]==new DanmakuCue(1,5,55,"d")&&data[2].Text=="pair"&&data[3].Mode==4,"grouped JSON");
        var path=Path.Combine(AppContext.BaseDirectory,"wrong.json");
        File.WriteAllText(path,"<i><d p=\"1,4,18,100,0\"><![CDATA[你好]]></d></i>",Encoding.BigEndianUnicode);
        Assert(DanmakuCue.Read(path).Single()==new DanmakuCue(1,4,100,"你好"),"UTF16BE XML");
        File.WriteAllText(path,"[ [1,\"test\"] ]",new UTF8Encoding(true));
        Assert(DanmakuCue.Read(path).Single().Text=="test","BOM");
        Throws<InvalidDataException>(()=>Parse("[]"));
        Throws<XmlException>(()=>Parse("<!DOCTYPE i><i/>"));
        Throws<JsonException>(()=>Parse("["));
        Throws<OperationCanceledException>(()=>DanmakuCue.Read("[]"u8.ToArray(),out _,new CancellationToken(true)));
        var rows=new DanmakuRows();
        Assert(rows.Find(3,4,0)==2&&rows.Find(3,5,0)==0,"bottom/top");
        rows.Place(0,1,8,1);
        Assert(rows.Find(1,1,.9)<0&&rows.Find(1,1,1)==0&&rows.Find(1,6,1)<0&&rows.Find(1,5,8)==0,"scroll collision");
        rows.Reset();
        Assert(rows.Find(1,6,0)==0,"reset");
        Console.WriteLine("PASS encodings, XML, DPlayer, AcFun, nested JSON, ordering, invalid input, DTD rejection, row collision");
        var sb=new StringBuilder("<i>");
        for(int i=0;i<250000;i++)sb.Append(FormattableString.Invariant($"<d p=\"{i/2000d},1,25,255,0\">x</d>"));
        var bytes=Encoding.UTF8.GetBytes(sb.ToString()+"</i>");
        var sw=Stopwatch.StartNew();
        var dense=DanmakuCue.Read(bytes,out _);
        Assert(dense.Length==250000,"dense");
        Console.WriteLine($"PASS {dense.Length} sorted XML cues in {sw.ElapsedMilliseconds} ms");
        Throws<InvalidDataException>(()=>Parse(sb.ToString()+"<d p=\"126,1,25,1\">limit</d></i>"));
        MainWindow.Stress(dense);
    }
}
'''


def run():
    with tempfile.TemporaryDirectory(dir=ROOT / '.tools', ignore_cleanup_errors=True) as tmp, ThreadingHTTPServer(('127.0.0.1', 0), Plugin) as server:
        work = Path(tmp)
        for name in ('*.cs', 'app.manifest', 'logo.png', 'luma.ico', 'packages.lock.json', 'Luma.csproj'):
            for source in (ROOT / 'src').glob(name):
                shutil.copyfile(source, work / source.name)

        def patch(name, old, new):
            file = work / name
            data = file.read_text(encoding='utf-8-sig')
            assert data.count(old) == 1, name
            file.write_text(data.replace(old, new), encoding='utf-8')

        patch('Server.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'Environment.CurrentDirectory')
        patch('Danmaku.cs', 'void Tick(){', 'public void Tick(){')
        patch('Danmaku.cs', 'DanmakuCue[] cues=[];', 'public DanmakuCue[] cues=[];')
        patch('Luma.csproj', '../.tools/mpv/', '../mpv/')
        patch('Luma.csproj', '<OutputType>WinExe</OutputType>', '<OutputType>Exe</OutputType><StartupObject>Luma.DanmakuCheck</StartupObject>')
        (work / 'DanmakuCheck.cs').write_text(CHECK, encoding='utf-8')
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            subprocess.run([ROOT / '.tools/dotnet.exe', 'run', '--project', work / 'Luma.csproj',
                            '-c', 'Release', '-p:NuGetAudit=false', '--self-contained',
                            '--', f'http://127.0.0.1:{server.server_port}/proxy/'], cwd=work, check=True, timeout=120)
        finally:
            server.shutdown()
        assert all(auth for path, auth in requests), requests
        assert [path for path, auth in requests if not path.startswith('/proxy/api/danmu/')] == [
            '/proxy/plugin/danmu/raw/' + clip, '/proxy/plugin/danmu/raw/404', '/proxy/plugin/danmu/raw/' + clip
        ], requests
        assert not any('cancel' in path for path, auth in requests)


if __name__ == '__main__':
    run()
